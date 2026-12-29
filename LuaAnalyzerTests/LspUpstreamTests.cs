using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Lsp;
namespace LuaAnalyzer.Tests;

public class LspUpstreamTests
{
    static JsonArray Data(string name)=>JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,name+".json"))).AsArray();
    public static IEnumerable<object[]> Words()=>Data("LspWords").Select(a=>new object[]{(string)a[0],(string)a[1],(bool)a[2]});
    [Theory,MemberData(nameof(Words))]
    public void Word(string key,string candidate,bool expected)=>Assert.Equal(expected,LanguageService.MatchesCompletionWord(key,candidate));
    public static IEnumerable<object[]> Cases()=>Data("LspSequences").Select(row=>new object[]{(string)row["id"],row.ToJsonString()});
    [Theory,MemberData(nameof(Cases))]
    public async Task Protocol(string id,string json)
    {
        var row=JsonNode.Parse(json);var rootUri=new Uri(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString())).AbsoluteUri;
        using var input=new MemoryStream();using var output=new MemoryStream();
        void Send(string method,object args,int? request=null)
        {
            var message=new JsonObject{["jsonrpc"]="2.0",["method"]=method,["params"]=JsonSerializer.SerializeToNode(args)};
            if(request.HasValue) message["id"]=request.Value;
            var body=JsonSerializer.SerializeToUtf8Bytes(message);input.Write(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));input.Write(body);
        }
        Send("initialize",new {rootUri,clientInfo=new {name="Visual Studio Code"},capabilities=new {textDocument=new {completion=new {completionItem=new {snippetSupport=true,labelDetailsSupport=true}}}}},1);Send("initialized",new {});
        if(row["settings"] is JsonObject {Count:>0} settings)Send("workspace/didChangeConfiguration",new {settings});
        var server=new LspServer {LoadStandardLibrary=(bool)row["std"]};
        async Task<JsonNode> Intermediate(string method,object parameters,int request)
        {
            Send(method,parameters,request);input.Position=0;await server.RunAsync(input,output);output.Position=0;
            JsonNode answer=null;
            while(await LspIo.ReadMessageAsync(output,default) is {} frame)
            {
                var message=JsonNode.Parse(frame);
                if(message["id"] is not JsonValue key || !key.TryGetValue<int>(out var n) || n!=request)continue;
                Assert.Null(message["error"]);answer=message["result"];
            }
            input.SetLength(0);output.SetLength(0);Assert.NotNull(answer);return answer;
        }
        var queries=new Dictionary<int,JsonNode>();int sequence=1;
        var opened=new HashSet<string>();
        foreach(var a in row["actions"].AsArray())
        {
            if((bool?)a["reset"]==true)
            {
                foreach(var previous in opened)Send("textDocument/didClose",new {textDocument=new {uri=previous}});
                opened.Clear();
            }
            opened.Add(rootUri+"/"+(string)a["file"]);
            var src=(string)a["src"];var text=src.Replace("<??>","");var uri=rootUri+"/"+(string)a["file"];
            Send("textDocument/didOpen",new {textDocument=new {uri,languageId="lua",version=++sequence,text}});
            if((string)a["op"]=="open")continue;
            if((string)a["op"]=="codeAction")
            {
                var report=await Intermediate("textDocument/diagnostic",new {textDocument=new {uri}},sequence+500);
                Send("textDocument/codeAction",new {textDocument=new {uri},range=new {start=new {line=0,character=0},end=new {line=text.Count(c=>c=='\n'),character=text.Length-text.LastIndexOf('\n')-1}},context=new {diagnostics=report["items"]}},sequence);
                queries.Add(sequence,a);continue;
            }
            int at=src.IndexOf("<??>",StringComparison.Ordinal);if((string)a["op"] is "inlayHint" or "semanticTokens/full")at=0;Assert.True(at>=0,id);
            var position=new {line=src[..at].Count(c=>c=='\n'),character=at-src[..at].LastIndexOf('\n')-1};
            if((string)a["op"]=="resolve")
            {
                var list=await Intermediate("textDocument/completion",new {textDocument=new {uri},position,context=new {triggerKind=1}},sequence+500);
                Assert.NotEmpty(list["items"].AsArray());Send("completionItem/resolve",list["items"][0],sequence);queries.Add(sequence,a);continue;
            }
            var method=((string)a["op"]) switch {"completionCheck"=>"completion","hoverCheck"=>"hover","referenceCheck"=>"references",var op=>op};
            Send("textDocument/"+method,new {textDocument=new {uri},position,range=new {start=new {line=0,character=0},end=new {line=text.Count(c=>c=='\n'),character=text.Length-text.LastIndexOf('\n')-1}},newName=(string)a["name"],context=new {includeDeclaration=(bool?)a["include"]??true,triggerKind=(int?)a["trigger"]??1}},sequence);queries.Add(sequence,a);
        }
        input.Position=0;await server.RunAsync(input,output);output.Position=0;
        while(await LspIo.ReadMessageAsync(output,default) is {} frame)
        {
            var msg=JsonNode.Parse(frame);if(msg["id"] is not JsonValue key || !key.TryGetValue<int>(out var n) || !queries.Remove(n,out var a))continue;
            Assert.Null(msg["error"]);var res=msg["result"];Assert.NotNull(res);
            if((string)a["op"]=="hover")
            {
                Assert.Equal("markdown",(string)res["contents"]["kind"]);
                Assert.Equal((string)a["expected"],(string)res["contents"]["value"]);continue;
            }
            if((string)a["op"]=="completionCheck")
            {
                var spec=a["expected"];var matches=res["items"].AsArray().Where(t=>(string)t["label"]==(string)spec["label"]).ToArray();
                if((bool)spec["absent"]){Assert.Empty(matches);continue;}
                Assert.NotEmpty(matches);
                if(spec["details"] is JsonArray {Count:>0} details)Assert.Equal(details.Select(v=>(string)v).ToArray(),matches.Select(t=>(string)t["labelDetails"]["detail"]).Order(StringComparer.Ordinal).ToArray());
                else if(spec["edit"]!=null){Assert.Equal(15,(int)matches[0]["kind"]);Assert.Equal((string)spec["edit"],(string)(matches[0]["textEdit"]?["newText"]??matches[0]["insertText"]));}
                else Assert.Equal(3,(int)matches[0]["kind"]);
                continue;
            }
            var e=a["expected"].AsArray();
            if((string)a["op"]=="hoverCheck")
            {
                var markdown=(string)res["contents"]["value"];Assert.NotEmpty(e);
                foreach(var pair in e)Assert.Equal((bool)pair[1],markdown.Contains((string)pair[0],StringComparison.Ordinal));continue;
            }
            if((string)a["op"]=="referenceCheck")
            {
                var lines=res.AsArray().Select(t=>(int)t["range"]["start"]["line"]).Order().ToArray();
                if((bool)a["include"])Assert.All(e,line=>Assert.Contains((int)line,lines));else Assert.Equal(e.Select(t=>(int)t).ToArray(),lines);continue;
            }
            if((string)a["op"]=="semanticTokens/full")
            {
                var data=res["data"].AsArray();Assert.NotEmpty(data);Assert.Equal(0,data.Count%5);
                var decoded=new HashSet<(int,int,int,string,int)>();int line=0,col=0;
                for(int i=0;i<data.Count;i+=5)
                {
                    int delta=(int)data[i];line+=delta;col=(delta>0?0:col)+(int)data[i+1];
                    decoded.Add((line,col,(int)data[i+2],((SemanticTokenType)(int)data[i+3]).ToString(),(int)data[i+4]));
                }
                foreach(var t in e)Assert.Equal((bool)t[5],decoded.Contains(((int)t[0],(int)t[1],(int)t[2],(string)t[3],(int)t[4])));continue;
            }
            if((string)a["op"]=="resolve")
            {
                Assert.Equal((string)e[0],(string)res["detail"]);Assert.Equal((string)e[1],(string)res["documentation"]?["value"]);continue;
            }
            if((string)a["op"]=="codeAction")
            {
                Assert.Equal(e.Select(t=>(string)t).ToArray(),res.AsArray().Select(t=>(string)t["title"]).ToArray());
                Assert.All(res.AsArray(),t=>Assert.True(t["edit"]!=null || t["command"]!=null));continue;
            }
            if((string)a["op"]=="completion")
            {
                var kinds="NONE TEXT METHOD FUNCTION CONSTRUCTOR FIELD VARIABLE CLASS INTERFACE MODULE PROPERTY UNIT VALUE ENUM KEYWORD SNIPPET COLOR FILE REFERENCE FOLDER ENUM_MEMBER CONSTANT STRUCT EVENT OPERATOR TYPE_PARAMETER".Split(' ');
                var items=(res as JsonArray ?? res["items"].AsArray()).OrderBy(t=>(string)t["label"],StringComparer.Ordinal).ToArray();
                Assert.Equal(e.Count,items.Length);
                foreach(var (want,item) in e.OrderBy(t=>(string)t[0],StringComparer.Ordinal).Zip(items))
                {
                    Assert.Equal((string)want[0],(string)item["label"]);Assert.Equal((string)want[1],kinds[(int)item["kind"]]);Assert.Equal((string)want[2],(string)item["labelDetails"]?["detail"]);
                }
                continue;
            }
            if((string)a["op"]=="inlayHint")
            {
                Assert.Equal(e.Count,res.AsArray().Count);
                foreach(var (want,hint) in e.Zip(res.AsArray()))
                {
                    var parts=hint["label"] as JsonArray;
                    Assert.Equal((string)want[0],parts==null?(string)hint["label"]:string.Concat(parts.Select(p=>(string)p["value"])));
                    Assert.Equal((int)want[1],(int)hint["position"]["line"]);Assert.Equal((int)want[2],(int)hint["position"]["character"]);
                    var target=(string)parts?[0]?["location"]?["uri"];
                    var name=target==null?null:Path.GetFileName(new Uri(target).LocalPath);
                    if((string)want[3]=="")Assert.StartsWith("virtual_",name);else Assert.Equal((string)want[3],name);
                }
                continue;
            }
            if((string)a["op"]=="signatureHelp")
            {
                Assert.Equal((int)e[1],(int)res["activeSignature"]);var active=res["signatures"][(int)e[1]];
                Assert.Equal((string)e[0],(string)active["label"]);Assert.Equal((int)e[2],(int)active["activeParameter"]);
            }
            else if((string)a["op"]=="rename")
            {
                var edits=res["changes"].AsObject().SelectMany(pair=>pair.Value.AsArray().Select(t=>new JsonArray(Path.GetFileName(new Uri(pair.Key).LocalPath),(int)t["range"]["start"]["line"],(int)t["range"]["start"]["character"],(int)t["range"]["end"]["line"],(int)t["range"]["end"]["character"],(string)t["newText"]).ToJsonString()));
                Assert.Equal(e.Select(x=>x.ToJsonString()).Order().ToArray(),edits.Order().ToArray());
            }
            else
            {
                var locations=(res as JsonArray ?? new JsonArray(res.DeepClone())).OrderBy(x=>(int)x["range"]["start"]["line"]).ToArray();Assert.Equal(e.Count,locations.Length);
                foreach(var (want,loc) in e.OrderBy(x=>(int)x[1]).Zip(locations))
                {
                    Assert.Equal((int)want[1],(int)loc["range"]["start"]["line"]);var file=Path.GetFileName(new Uri((string)loc["uri"]).LocalPath);
                    if((string)want[0]=="")Assert.StartsWith("virtual_",file);else Assert.EndsWith((string)want[0],file);
                }
            }
        }
        Assert.Empty(queries);
    }
}
