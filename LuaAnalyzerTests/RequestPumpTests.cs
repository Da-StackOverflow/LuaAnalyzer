using LuaAnalyzer.Lsp;
using System.Text.Json.Nodes;
namespace LuaAnalyzer.Tests;

public class RequestPumpTests : IDisposable
{
    readonly LspServer server=new();
    readonly DirectoryInfo root=Directory.CreateTempSubdirectory();
    public void Dispose()=>root.Delete(true);
    sealed class Input : MemoryStream
    {
        public TaskCompletionSource Drained=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {
            var n=await base.ReadAsync(buffer,ct);
            if(n==0) Drained.TrySetResult();
            return n;
        }
    }
    sealed class Output(Task ready) : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default)
        {
            await ready.WaitAsync(TimeSpan.FromSeconds(5),ct);
            await base.WriteAsync(buffer,ct);
        }
    }
    async Task<List<JsonNode>> Send(params RpcMessage[] messages)
    {
        using var input=new Input(); using var output=new Output(input.Drained.Task);
        foreach(var msg in messages) await LspIo.WriteMessageAsync(input,msg,default);
        input.Position=0; await server.RunAsync(input,output); output.Position=0;
        var replies=new List<JsonNode>();
        while(await LspIo.ReadMessageAsync(output,default) is string raw) replies.Add(JsonNode.Parse(raw));
        return replies;
    }
    RpcMessage Init()=>new(){Id=1,Method="initialize",Params=new JsonObject {
        ["rootUri"]=new Uri(root.FullName).AbsoluteUri,
        ["capabilities"]=JsonNode.Parse("""{"workspace":{"didChangeWatchedFiles":{"dynamicRegistration":true}}}""")}};
    static RpcMessage Ready()=>new(){Method="initialized"};
    static RpcMessage Configure(string ext)=>new(){Method="workspace/didChangeConfiguration",Params=System.Text.Json.JsonSerializer.SerializeToNode(new {settings=new {runtime=new {extensions=new[]{ext}}}})};
    static RpcMessage Ack(JsonNode request,bool fail=false)=>new(){Id=request["id"].DeepClone(),Error=fail?new RpcError{Code=-32603,Message="denied"}:null};
    static RpcMessage Query(JsonNode id)=>new(){Id=id,Method="emmy/gutter/detail",Params=new JsonObject{["data"]="Missing"}};
    static RpcMessage Cancel(JsonNode id)=>new(){Method="$/cancelRequest",Params=new JsonObject{["id"]=id}};
    [Theory][InlineData(true)][InlineData(false)]
    public async Task CancelOnlyMatchingId(bool numeric)
    {
        JsonNode id=numeric?JsonValue.Create(2):JsonValue.Create("2");
        var r=await Send(Init(),Query(2),Query("2"),Cancel(id),Cancel(id.DeepClone()));
        Assert.Equal(3,r.Count); var cancelled=r[numeric?1:2];
        Assert.True(JsonNode.DeepEquals(id,cancelled["id"])); Assert.Equal(-32800,(int)cancelled["error"]["code"]);
        Assert.True(r[numeric?2:1].AsObject().ContainsKey("result"));
        Assert.True(Assert.Single(await Send(Query(id.DeepClone()))).AsObject().ContainsKey("result"));
    }
    [Fact] public async Task EarlyCancellationDoesNotPoisonFutureRequest()
    {
        var r=await Send(Init(),Cancel(4),Query(4)); Assert.Equal(2,r.Count); Assert.True(r[1].AsObject().ContainsKey("result"));
    }
    [Fact] public async Task ReplaceAfterAck()
    {
        var old=(await Send(Init(),Ready()))[1]; Assert.Empty(await Send(Configure("luau")));
        var next=Assert.Single(await Send(Ack(old)));
        Assert.Contains("**/*.luau",next.ToJsonString()); Assert.Empty(await Send(Ack(old)));
        var remove=Assert.Single(await Send(Ack(next)));
        Assert.Equal("client/unregisterCapability",(string)remove["method"]);
        Assert.Equal((string)old["params"]["registrations"][0]["id"],(string)remove["params"]["unregisterations"][0]["id"]);
        Assert.Empty(await Send(Ack(remove),Configure("luau")));
        var shorter=Assert.Single(await Send(Configure("lua"))); Assert.DoesNotContain("luau",shorter.ToJsonString());
    }
    [Fact] public async Task FailedRegistrationCanRetry()
    {
        var old=(await Send(Init(),Ready()))[1]; Assert.Empty(await Send(Ack(old,true)));
        var retry=Assert.Single(await Send(Ready())); Assert.NotEqual((string)old["id"],(string)retry["id"]);
        Assert.Empty(await Send(Ack(retry),Ready()));
    }
    [Fact] public async Task FailedRetirementRetriesSameRegistration()
    {
        var old=(await Send(Init(),Ready()))[1]; var next=Assert.Single(await Send(Ack(old),Configure("luau")));
        var retire=Assert.Single(await Send(Ack(next))); var retry=Assert.Single(await Send(Ack(retire,true),Ready()));
        Assert.True(JsonNode.DeepEquals(retire["params"],retry["params"])); Assert.NotEqual((string)retire["id"],(string)retry["id"]);
        Assert.Empty(await Send(Ack(retry),Ready()));
    }
    [Theory]
    [InlineData("plaintext","markdown")]
    [InlineData("markdown","plaintext")]
    [InlineData("plaintext","plaintext")]
    [InlineData("markdown","markdown")]
    public async Task IndependentDocumentationPreferences(string hover,string completion)
    {
        var init=Init();
        string[] Formats(string first)=>["other",first,first=="markdown"?"plaintext":"markdown"];
        init.Params["capabilities"]["textDocument"]=System.Text.Json.JsonSerializer.SerializeToNode(new {
            hover=new {contentFormat=Formats(hover)},completion=new {completionItem=new {documentationFormat=Formats(completion)}}});
        var uri=new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
        const string text="local value=1\nmath.ra";
        RpcMessage Msg(string method,JsonNode id,object args)=>new(){Method=method,Id=id,Params=System.Text.Json.JsonSerializer.SerializeToNode(args)};
        var r=await Send(init,Msg("textDocument/didOpen",null,new {textDocument=new {uri,version=1,text,languageId="lua"}}),
            Msg("textDocument/hover",2,new {textDocument=new {uri},position=new {line=0,character=7}}),
            Msg("completionItem/resolve",3,new {label="random",data=new {uri,offset=text.Length}}));
        void Check(JsonNode data,string kind,string name)
        {
            Assert.Equal(kind,(string)data["kind"]); var value=(string)data["value"];
            Assert.Contains(name,value); Assert.Equal(kind=="markdown",value.StartsWith("```lua\n",StringComparison.Ordinal));
            Assert.Equal(kind=="markdown",value.EndsWith("\n```",StringComparison.Ordinal));
        }
        Check(r[^2]["result"]["contents"],hover,"value"); Check(r[^1]["result"]["documentation"],completion,"random");
    }
    static RpcMessage Message(string method,int? id,object args)=>new(){Method=method,Id=id.HasValue?JsonValue.Create(id.Value):null,Params=System.Text.Json.JsonSerializer.SerializeToNode(args)};
    [Theory][InlineData(true,true)][InlineData(true,false)][InlineData(false,true)][InlineData(false,false)]
    public async Task ResolveCurrentNavigation(bool lens,bool renamed)
    {
        File.WriteAllText(Path.Combine(root.FullName,"dep.lua"),"return {}");
        File.WriteAllText(Path.Combine(root.FullName,"alt.lua"),"return {}");
        var uri=new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
        var text=lens?"local function foo() end\nfoo()":"require('dep')";
        var kind=lens?"codeLens":"documentLink"; var field=lens?"command":"target";
        var r=await Send(Init(),Message("textDocument/didOpen",null,new {textDocument=new {uri,text,version=1,languageId="lua"}}),Message("textDocument/"+kind,2,new {textDocument=new {uri}}));
        var item=Assert.Single(r[^1]["result"].AsArray()).AsObject(); Assert.True(item.Remove(field));
        var changed=renamed?text.Replace("foo","bar").Replace("dep","alt"):text+(lens?"\nfoo()":"\n-- note");
        var replies=await Send(Message("textDocument/didChange",null,new {textDocument=new {uri,version=2},contentChanges=new[]{new {text=changed}}}),Message(kind+"/resolve",3,item));
        var result=replies[^1]["result"]; Assert.NotNull(result);
        if(renamed) Assert.Null(result[field]);
        else if(lens) Assert.Equal("2 references",(string)result[field]["title"]);
        else Assert.EndsWith("/dep.lua",(string)result[field]);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task UnchangedDiagnostics(bool workspace)
    {
        var uri=new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
        var r=await Send(Init(),Message("textDocument/didOpen",null,new {textDocument=new {uri,text="return require('missing')",version=1,languageId="lua"}}),Message("textDocument/diagnostic",2,new {textDocument=new {uri}}));
        var id=(string)r[^1]["result"]["resultId"];
        var reply=Assert.Single(await Send(workspace?Message("workspace/diagnostic",3,new {previousResultIds=new[]{new {uri,value=id}}}):Message("textDocument/diagnostic",3,new {textDocument=new {uri},previousResultId=id})));
        var report=workspace?Assert.Single(reply["result"]["items"].AsArray()):reply["result"];
        Assert.Equal("unchanged",(string)report["kind"]); Assert.Equal(id,(string)report["resultId"]); Assert.Null(report["items"]);
    }
    [Theory][InlineData(true,true,2)][InlineData(true,false,1)][InlineData(false,true,1)][InlineData(false,false,0)]
    public async Task ScopedHints(bool localHint,bool paramHint,int count)
    {
        var uri=new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
        const string text="local function f(value) end\ndo\nlocal x=1\nf(2)\nend";
        var range=new {start=new {line=2,character=0},end=new {line=4,character=0}};
        var replies=await Send(Init(),Message("workspace/didChangeConfiguration",null,new {settings=new {hint=new {localHint,paramHint}}}),
            Message("textDocument/didOpen",null,new {textDocument=new {uri,text,version=1,languageId="lua"}}),Message("textDocument/inlayHint",2,new {textDocument=new {uri},range}));
        var hints=replies[^1]["result"].AsArray(); Assert.Equal(count,hints.Count);
        foreach(var hint in hints)
        {
            var resolved=Assert.Single(await Send(Message("inlayHint/resolve",3,hint)))["result"];
            Assert.Contains((int)hint["kind"]==1?"x:":"value:",(string)resolved["tooltip"]);
        }
    }
    [Fact] public async Task DisableHintsAfterRequest()
    {
        var uri=new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
        var replies=await Send(Init(),Message("textDocument/didOpen",null,new {textDocument=new {uri,text="local x=1",version=1,languageId="lua"}}),Message("textDocument/inlayHint",2,new {textDocument=new {uri}}));
        var hint=Assert.Single(replies[^1]["result"].AsArray());
        var changed=await Send(Message("workspace/didChangeConfiguration",null,new {settings=new {hint=new {enable=false}}}),Message("inlayHint/resolve",3,hint),Message("textDocument/inlayHint",4,new {textDocument=new {uri}}));
        Assert.Null(changed[^2]["result"]["tooltip"]); Assert.Empty(changed[^1]["result"].AsArray());
    }
    string MainUri=>new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
    RpcMessage OpenMain(string text)=>Message("textDocument/didOpen",null,new {textDocument=new {uri=MainUri,text,languageId="lua",version=1}});
    static RpcMessage Execute(string command,params object[] arguments)=>Message("workspace/executeCommand",2,new {command,arguments});
    [Theory][InlineData("line",1,"  ---@diagnostic disable-next-line: undefined-global\r\n")][InlineData("file",0,"---@diagnostic disable: undefined-global\r\n")]
    public async Task DisableDirective(string action,int line,string expected)
    {
        var r=await Send(Init(),OpenMain("do\r\n  print(missing)\r\nend"),Execute("emmy.disable.code",action,MainUri,new {start=new {line=1,character=3}},"undefined-global"));
        var edit=Assert.Single(r[^1]["result"]["changes"][MainUri].AsArray());
        Assert.Equal(line,(int)edit["range"]["start"]["line"]); Assert.Equal(expected,(string)edit["newText"]);
    }
    [Theory][InlineData("","local dep = require(\"dep\")\n")][InlineData("run","local run = require(\"dep\").run\n")]
    public async Task AutoRequire(string member,string expected)
    {
        var path=Path.Combine(root.FullName,"dep.lua"); File.WriteAllText(path,"return {run=function() end}");
        var r=await Send(Init(),OpenMain("local old=require('old')\nprint(1)"),Execute("emmy.auto.require",MainUri,new Uri(path).AbsoluteUri,new {line=1,character=2},"dep",member));
        var edit=Assert.Single(r[^1]["result"]["changes"][MainUri].AsArray()); Assert.Equal(expected,(string)edit["newText"]);
        Assert.Equal(1,(int)edit["range"]["start"]["line"]);
    }
    [Theory][InlineData("{}")][InlineData("{\"doc\":{}}")][InlineData("{\"doc.knownTags\":[\"prior\"]}")][InlineData("{/* 中文 */\"doc\":{\"knownTags\":[\"prior\",],},}")]
    public async Task ConfigInsert(string text)
    {
        var path=Path.Combine(root.FullName,".emmyrc.jsonc"); File.WriteAllText(path,text);
        var r=await Send(Init(),Execute("emmy.add.doctag","custom"));
        var edit=Assert.Single(r[^1]["result"]["changes"][new Uri(path).AbsoluteUri].AsArray());
        var updated=text.Insert((int)edit["range"]["start"]["character"],(string)edit["newText"]);
        var config=LuaAnalyzer.Analysis.ProjectConfig.Parse(updated); Assert.Contains("custom",config.KnownTags);
        if(text.Contains("prior")) Assert.Contains("prior",config.KnownTags);
        Assert.Equal(text,File.ReadAllText(path)); File.WriteAllText(path,updated);
        Assert.Empty(Assert.Single(await Send(Execute("emmy.add.doctag","custom")))["result"].AsObject());
    }
    [Fact] public async Task NewProjectConfig()
    {
        var r=await Send(Init(),Execute("emmy.disable.code","project",0,new {},"undefined-global"));
        var ops=r[^1]["result"]["documentChanges"].AsArray(); Assert.Equal("create",(string)ops[0]["kind"]);
        var json=(string)ops[1]["edits"][0]["newText"]; Assert.Contains("undefined-global",LuaAnalyzer.Analysis.ProjectConfig.Parse(json).DisabledDiagnostics);
        Assert.False(File.Exists(Path.Combine(root.FullName,".emmyrc.json")));
    }
    [Theory][InlineData("success")][InlineData("refused")][InlineData("error")][InlineData("malformed")]
    public async Task ApplyFormatting(string outcome)
    {
        var init=Init(); init.Params["capabilities"]["workspace"]["applyEdit"]=true;
        var r=await Send(init,OpenMain("x=1"),Execute("emmy.fix.format",MainUri));
        var apply=r[^1]; Assert.Equal("workspace/applyEdit",(string)apply["method"]);
        Assert.Equal(2,apply["params"]["edit"]["changes"][MainUri].AsArray().Count);
        Assert.DoesNotContain(r,x=>x["id"]?.ToString()=="2");
        var ack=Ack(apply,outcome=="error");
        if(outcome!="malformed") ack.Result=new JsonObject { ["applied"]=outcome=="success",["failureReason"]="declined" };
        var response=Assert.Single(await Send(ack,ack)); Assert.Equal(2,(int)response["id"]);
        if(outcome=="success") { Assert.True(response.AsObject().ContainsKey("result")); Assert.Null(response["result"]); }
        else
        {
            Assert.Equal(-32803,(int)response["error"]["code"]);
            Assert.Equal(outcome switch {"refused"=>"declined","error"=>"denied",_=>"Workspace edit not applied"},(string)response["error"]["message"]);
        }
    }
    [Theory][InlineData("emmy.add.doctag","a\nb")][InlineData("other","bad")][InlineData("emmy.fix.format","file:///outside.lua")]
    public async Task InvalidCommand(string command,string arg)
    {
        var r=await Send(Init(),Execute(command,arg)); Assert.Equal(-32602,(int)r[^1]["error"]["code"]);
    }
    async Task<JsonArray> Advanced(string text,bool enabled=true)
    {
        var settings=new {hint=new {localHint=false,paramHint=false,indexHint=enabled,metaCallHint=enabled,enumParamHint=enabled}};
        var r=await Send(Init(),Message("workspace/didChangeConfiguration",null,new {settings}),OpenMain(text),Message("textDocument/inlayHint",2,new {textDocument=new {uri=MainUri}}));
        return r[^1]["result"].AsArray();
    }
    [Theory][InlineData("1","Level.Info")][InlineData("2","Level.Error")][InlineData("3",null)][InlineData("'warn'","Level.Warn")][InlineData("Level.Info",null)]
    public async Task EnumLiteral(string arg,string expected)
    {
        var hints=await Advanced("---@enum Level\nlocal Level={Info=1,Error=2,Warn='warn'}\n---@param level Level\nlocal function log(level) end\nlog("+arg+")");
        if(expected==null) {Assert.Empty(hints);return;}
        var h=Assert.Single(hints); Assert.Equal(expected,(string)h["label"]); Assert.Equal(4+arg.Length,(int)h["position"]["character"]); Assert.True((bool)h["paddingLeft"]);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public async Task NamedIndex(bool trailing)
    {
        const string tag="---@[index_alias(\"nameX\")]";
        var field=trailing?"[1]=1, "+tag:tag+"\n[1]=1,";
        var text="local a={\n"+field+"\n}\nlocal b={[1]=2}\nlocal c=a\nprint(c[1],b[1],a[2],a['1'])";
        var h=Assert.Single(await Advanced(text)); Assert.Equal(": nameX",(string)h["label"]); Assert.Equal(9,(int)h["position"]["character"]);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public async Task MetaHint(bool enabled)
    {
        var hints=await Advanced("local t=setmetatable({}, {__call=function(self,x) return x end})\nlocal n=t(5)",enabled);
        if(!enabled) {Assert.Empty(hints);return;}
        var h=Assert.Single(hints); Assert.Equal(":call",(string)h["label"]); Assert.Equal(9,(int)h["position"]["character"]);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public async Task AsyncCallHint(bool asyncCall)
    {
        var hints=await Advanced((asyncCall?"---@async\n":"")+"local function fetch() end\nlocal x=fetch()",false);
        if(!asyncCall) { Assert.Empty(hints); return; }
        var hint=Assert.Single(hints); Assert.Equal("await",(string)hint["label"]); Assert.True((bool)hint["paddingRight"]);
        Assert.Equal(8,(int)hint["position"]["character"]);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public async Task OverrideHint(bool enabled)
    {
        var path=Path.Combine(root.FullName,"base.lua"); File.WriteAllText(path,"---@class Base\n---@field run fun()\nlocal B={}");
        var settings=new {hint=new {localHint=false,paramHint=false,overrideHint=enabled}};
        var r=await Send(Init(),Message("workspace/didChangeConfiguration",null,new {settings}),OpenMain("---@class Child: Base\nlocal C={}\nfunction C:run() end"),Message("textDocument/inlayHint",2,new {textDocument=new {uri=MainUri}}));
        var items=r[^1]["result"].AsArray(); if(!enabled) { Assert.Empty(items); return; }
        var hint=Assert.Single(items); var part=hint["label"][0]; Assert.Equal("override",(string)part["value"]);
        Assert.Equal(16,(int)hint["position"]["character"]); Assert.Equal(new Uri(path).AbsoluteUri,(string)part["location"]["uri"]);
        Assert.Equal(1,(int)part["location"]["range"]["start"]["line"]);
        var resolved=Assert.Single(await Send(Message("inlayHint/resolve",3,hint)))["result"];
        Assert.Contains("Child.run",(string)resolved["tooltip"]);
    }
    [Theory]
    [InlineData("local function f(a,b) end\nlocal a=1\nf(a,2)","b:")]
    [InlineData("local function f(a,...) end\nf(1,2,3,4)","a: var0: var1: var2:")]
    [InlineData("local function f(...) end\nf(1,2)","var0: var1:")]
    [InlineData("local t={}\nfunction t:run(value) end\nt:run(3)","value:")]
    public async Task ArgumentLabels(string text,string expected)
    {
        var r=await Send(Init(),OpenMain(text),Message("textDocument/inlayHint",2,new {textDocument=new {uri=MainUri}}));
        var args=r[^1]["result"].AsArray().Where(h=>(int)h["kind"]==2);
        Assert.Equal(expected,string.Join(" ",args.Select(h=>(string)h["label"])));
    }
    [Fact] public async Task LastRootRemoved()
    {
        var old=(await Send(Init(),Ready()))[1];
        var removed=new[]{new {uri=new Uri(root.FullName).AbsoluteUri}};
        var change=new RpcMessage{Method="workspace/didChangeWorkspaceFolders",Params=System.Text.Json.JsonSerializer.SerializeToNode(new {@event=new {removed}})};
        var retire=Assert.Single(await Send(Ack(old),change)); Assert.Equal("client/unregisterCapability",(string)retire["method"]);
        Assert.Empty(await Send(Ack(retire),Ready()));
    }
}
