using LuaAnalyzer.Lsp;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace LuaAnalyzer.Tests;

public class EmmyRequestProtocolTests : IDisposable
{
    readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    readonly MemoryStream input = new();
    string UriFor(string name) => new Uri(Path.Combine(root.FullName,name)).AbsoluteUri;
    public EmmyRequestProtocolTests() => Send("initialize",new {rootUri=new Uri(root.FullName).AbsoluteUri},1);
    public void Dispose() { input.Dispose(); root.Delete(true); }
    void Send(string method,object args,int? id=null)
    {
        object message=id.HasValue ? new {jsonrpc="2.0",method,id,@params=args} : new {jsonrpc="2.0",method,@params=args};
        var bytes=JsonSerializer.SerializeToUtf8Bytes(message);
        input.Write(Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n"));
        input.Write(bytes);
    }
    void Open(string text,string name="main.lua") => Send("textDocument/didOpen",new {textDocument=new {uri=UriFor(name),text,languageId="lua",version=1}});
    void Change(string text) => Send("textDocument/didChange",new {textDocument=new {uri=UriFor("main.lua"),version=2},contentChanges=new[]{new {text}}});
    void Query(string method,int id=2,string name="main.lua") => Send("emmy/"+method,new {uri=UriFor(name)},id);
    async Task<Dictionary<int,JsonNode>> Run(bool errors=false)
    {
        using var output=new MemoryStream(); input.Position=0;
        await new LspServer().RunAsync(input,output); output.Position=0;
        var replies=new Dictionary<int,JsonNode>();
        while(await LspIo.ReadMessageAsync(output,default) is string body)
        {
            var msg=JsonNode.Parse(body)!.AsObject();
            if(msg["id"]==null) continue;
            if(!errors) Assert.True(msg.ContainsKey("result"),body);
            replies.Add((int)msg["id"]!,errors?msg:msg["result"]!);
        }
        return replies;
    }
    [Theory]
    [InlineData(true,true)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(false,false)]
    public async Task FieldProtocol(bool declaration,bool includeDeclaration)
    {
        Open("---@class Record\n---@field title string\nlocal R={}");
        Open("---@type Record\nlocal x\nlocal y=x.title\nx['title']='ok'","use.lua");
        var textDocument=new {uri=UriFor(declaration?"main.lua":"use.lua")};
        var position=new {line=declaration?1:2,character=11};
        Send("textDocument/references",new {textDocument,position,context=new {includeDeclaration}},2);
        Send("textDocument/rename",new {textDocument,position,newName="caption"},3);
        var r=await Run(); var refs=r[2].AsArray();
        Assert.Equal(includeDeclaration?3:2,refs.Count);
        Assert.Equal(2,refs.Count(x=>(string)x["uri"]==UriFor("use.lua")));
        var changes=r[3]["changes"];
        Assert.Single(changes[UriFor("main.lua")].AsArray());
        var edits=changes[UriFor("use.lua")].AsArray();
        Assert.Equal(2,edits.Count);
        var key=Assert.Single(edits,e=>(int)e["range"]["start"]["line"]==3);
        Assert.Equal(3,(int)key["range"]["start"]["character"]);
        Assert.Equal(8,(int)key["range"]["end"]["character"]);
        Assert.Equal("caption",(string)key["newText"]);
    }
    [Theory]
    [InlineData(true,3)]
    [InlineData(false,1)]
    public Task UnionFieldProtocol(bool includeDeclaration,int count) => CheckFieldProtocol("Left|Right",includeDeclaration,count);

    [Theory]
    [InlineData(true,3)]
    [InlineData(false,1)]
    public Task IntersectionFieldProtocol(bool includeDeclaration,int count) => CheckFieldProtocol("Left&Right",includeDeclaration,count);

    private async Task CheckFieldProtocol(string type,bool includeDeclaration,int count)
    {
        Open("---@class Left\n---@field title string\nlocal L={}","left.lua");
        Open("---@class Right\n---@field title integer\nlocal R={}","right.lua");
        Open($"---@type {type}\nlocal x\nlocal y=x.title");
        var textDocument=new {uri=UriFor("main.lua")};
        var position=new {line=2,character=11};
        Send("textDocument/references",new {textDocument,position,context=new {includeDeclaration}},2);
        Send("textDocument/rename",new {textDocument,position,newName="caption"},3);
        Send("textDocument/definition",new {textDocument,position},4);
        var replies=await Run();
        var definitions=replies[4].AsArray();
        Assert.Equal(2,definitions.Count);
        foreach(var file in new[]{"left.lua","right.lua"})
        {
            var loc=Assert.Single(definitions,r=>(string)r["uri"]==UriFor(file));
            Assert.Equal(10,(int)loc["range"]["start"]["character"]);
        }
        var refs=replies[2].AsArray();
        Assert.Equal(count,refs.Count);
        Assert.Single(refs,r=>(string)r["uri"]==UriFor("main.lua"));
        Assert.Null(replies[3]);
    }

    [Theory]
    [InlineData("widget",4)]
    [InlineData("Widget",3)]
    [InlineData("WIDGET",1)]
    [InlineData("NotHere",0)]
    [InlineData("",4)]
    public async Task WorkspaceSearch(string query,int count)
    {
        Open("---@class WidgetClass\nlocal WidgetPrivate={}\n---@alias WidgetId integer\n---@enum WIDGET\nlocal E={A=1}");
        Open("---@deprecated\nfunction WidgetRun() end","api.lua");
        Send("workspace/symbol",new {query},2); var r=await Run();
        Assert.True((bool)r[1]["capabilities"]["workspaceSymbolProvider"]); var items=r[2].AsArray();
        Assert.Equal(count,items.Count); Assert.DoesNotContain(items,x=>(string)x["name"]=="WidgetPrivate");
        if(count<3) return;
        var fn=Assert.Single(items,x=>(string)x["name"]=="WidgetRun");
        Assert.Equal(12,(int)fn["kind"]); Assert.Equal(1,(int)fn["tags"][0]);
        Assert.Equal(UriFor("api.lua"),(string)fn["location"]["uri"]);
        Assert.Equal(9,(int)fn["location"]["range"]["start"]["character"]);
        Assert.All(items.Where(x=>(string)x["name"]!="WidgetRun"),x=>Assert.Equal(5,(int)x["kind"]));
    }
    [Fact] public async Task SearchRefresh()
    {
        Open("function OldApi() end"); Send("workspace/symbol",new {query="Api"},2);
        Change("function NewApi() end"); Send("workspace/symbol",new {query="Api"},3); var r=await Run();
        Assert.Equal("OldApi",(string)Assert.Single(r[2].AsArray())["name"]);
        Assert.Equal("NewApi",(string)Assert.Single(r[3].AsArray())["name"]);
    }
    [Fact] public async Task PullDiagnostics()
    {
        Open("return require('absent')"); var textDocument=new {uri=UriFor("main.lua")};
        Send("textDocument/diagnostic",new {textDocument},2); Change("return 1");
        Send("textDocument/diagnostic",new {textDocument},3); var r=await Run();
        Assert.True((bool)r[1]["capabilities"]["diagnosticProvider"]["workspaceDiagnostics"]);
        Assert.Equal("full",(string)r[2]["kind"]); Assert.Contains(r[2]["items"].AsArray(),x=>(string)x["code"]=="unresolved-require");
        Assert.Empty(r[3]["items"].AsArray()); Assert.NotEqual((string)r[2]["resultId"],(string)r[3]["resultId"]);
    }
    [Fact] public async Task WorkspaceReports()
    {
        File.WriteAllText(Path.Combine(root.FullName,"disk.lua"),"return 1"); Open("return 1"); Change("return require('absent')");
        Send("workspace/diagnostic",new {previousResultIds=new[]{new {uri=UriFor("deleted.lua"),value="stale"}}},2);
        var reports=(await Run())[2]["items"].AsArray(); Assert.Equal(3,reports.Count);
        JsonNode ReportFor(string name)=>Assert.Single(reports,x=>(string)x["uri"]==UriFor(name));
        Assert.Equal(2,(int)ReportFor("main.lua")["version"]); Assert.NotEmpty(ReportFor("main.lua")["items"].AsArray());
        Assert.Null(ReportFor("disk.lua")["version"]); Assert.Empty(ReportFor("deleted.lua")["items"].AsArray());
    }
    [Theory]
    [InlineData("a=1\nb=2\nc=3",2,"\n",2)]
    [InlineData("a=1\r\nb=2\r\nc=3",2,"\n",2)]
    [InlineData("a=1\n",1,"\n",2)]
    [InlineData("-- fmt: off\na=1\n",2,"\n",0)]
    [InlineData("a=1\n",1,";",0)]
    [InlineData("a=1\n\n",2,"\n",0)]
    public async Task FormatFinishedLine(string text,int line,string ch,int expected)
    {
        Open(text); Send("textDocument/onTypeFormatting",new {textDocument=new {uri=UriFor("main.lua")},position=new {line,character=0},ch,options=new {tabSize=2,insertSpaces=true}},2);
        var r=await Run(); Assert.Equal("\n",(string)r[1]["capabilities"]["documentOnTypeFormattingProvider"]["firstTriggerCharacter"]);
        var edits=r[2].AsArray(); Assert.Equal(expected,edits.Count);
        foreach(var edit in edits)
        {
            Assert.Equal(line-1,(int)edit["range"]["start"]["line"]); Assert.Equal(line-1,(int)edit["range"]["end"]["line"]);
            Assert.Equal(" ",(string)edit["newText"]);
        }
    }
    [Fact] public async Task LiveTree()
    {
        Open("---@class First\nlocal before=1"); Query("syntaxTree"); Change("local after=2"); Query("syntaxTree",3);
        var r=await Run(); var tree=(string)r[2]["content"]!;
        Assert.Contains("DocTagClass",tree); Assert.Contains("before",tree); Assert.Contains("LocalStat",tree);
        Assert.Contains("after",(string)r[3]["content"]!); Assert.DoesNotContain("before",(string)r[3]["content"]!);
    }
    [Theory][InlineData("syntaxTree")][InlineData("gutter")][InlineData("annotator")]
    public async Task MissingFile(string method) { Query(method); Assert.Null((await Run())[2]); }
    [Theory]
    [InlineData("local function f(a,b) local x=a local y=b x=x+1 b=b+1 print(x,y,b) end","2:1 0:2 4:5 3:4 2:2 1:1")]
    [InlineData("local x=1 do local x=2 x=3 end print(x)","2:2 3:2 1:1")]
    [InlineData("local t={} t.value=1 print(t.value)","2:3 1:1")]
    [InlineData("for i=1,3 do print(i) end","0:2 1:1")]
    [InlineData("for k,v in pairs(t) do print(k,v) end","0:2 0:2 1:1 1:1 1:1")]
    [InlineData("local function f() end f=nil","2:2")]
    [InlineData("print(self,_)" ,"1:1")]
    [InlineData("local x,y=1,2 x,y=y,x","3:3 3:3")]
    public async Task Groups(string text,string expected)
    {
        Open(text); Query("annotator"); var groups=(await Run())[2].AsArray();
        Assert.Equal(expected,string.Join(" ",groups.Select(g=>$"{g!["type"]}:{g["ranges"]!.AsArray().Count}")));
        foreach(var group in groups)
        {
            var ranges=group!["ranges"]!.AsArray();
            var names=ranges.Select(r=>text[(int)r!["start"]!["character"]!..(int)r["end"]!["character"]!]);
            Assert.Single(names.Distinct()); Assert.Equal(ranges.Count,ranges.Select(r=>r!.ToJsonString()).Distinct().Count());
        }
    }
    [Theory]
    [InlineData("***both***","***both***","***both***")]
    [InlineData("___both___","___both___","___both___")]
    [InlineData("both***in***text","***in***","***in***")]
    [InlineData("a_b_c a__b__c","","")]
    [InlineData("*outer **inside** end*","*outer **inside** end*","**inside**")]
    [InlineData("**outer *inside* end**","*inside*","**outer *inside* end**")]
    [InlineData("***both end* separately**","***both end*","***both end*| separately**")]
    [InlineData("***both end** separately*","***both end**| separately*","***both end**")]
    [InlineData("*both **start separately***","*both **start separately***","**start separately***")]
    [InlineData("**both *start separately***","*start separately***","**both *start separately***")]
    [InlineData("`broken *yes*","*yes*","")]
    [InlineData("`` ` *no* ` `` **yes**","","**yes**")]
    [InlineData("a*?*b","","")]
    [InlineData("--- .. code-block:: lua\n---\n---   **hidden**\n--- *visible*","*visible*","")]
    [InlineData("--- .. sourcecode:: python\n---   *hidden*\n--- **visible**","","**visible**")]
    [InlineData("--- Example::\n---   *hidden*\n--- **visible**","","**visible**")]
    [InlineData("--- ```{code-block} lua\n--- *hidden*\n--- ```\n--- **visible**","","**visible**")]
    [InlineData("[api](path/**hidden**/readme) *ok*","*ok*","")]
    [InlineData("[api](foo(bar)/**hidden**) **ok**","","**ok**")]
    [InlineData("[api](<foo)/*hidden*>) **ok**","","**ok**")]
    [InlineData("[api `]`](foo/*hidden*) **ok**","","**ok**")]
    [InlineData("[a [b]](foo/*hidden*) *ok*","*ok*","")]
    [InlineData("[broken](foo **visible**","","**visible**")]
    [InlineData("---     *code*\r\n--- **yes**","","**yes**")]
    [InlineData("--- ```\r\n--- *code*\r\n--- ```\r\n--- *yes*","*yes*","")]
    [InlineData("--- ```lua\n--- *skip*\n--- ```\n--- **yes**","","**yes**")]
    [InlineData("--- ~~~~\n--- **skip**\n--- ~~~\n--- *skip*","","")]
    [InlineData("--- > ```lua\n--- > **hidden**\n--- > ```\n--- *after*","*after*","")]
    [InlineData("--- > > ~~~\n--- > > *hidden*\n--- > **visible**","","**visible**")]
    [InlineData("--- - ```lua\n---   *hidden*\n---   ```\n--- - **next**","","**next**")]
    [InlineData("--- 1. ~~~\n---    **hidden**\n--- 2. *next*","*next*","")]
    [InlineData("--- - parent\n---   - child\n---     **visible**","","**visible**")]
    [InlineData("--- - parent\n---       **code**\n--- *after*","*after*","")]
    [InlineData("--- >     **code**\n--- > *after*","*after*","")]
    [InlineData("--- -测试\n---     **code**","","")]
    [InlineData("--- 中文𐐀 **前半\r\n--- 后半**","","**前半|后半**")]
    [InlineData("--- *first\n--- middle\n--- last*","*first|middle|last*","")]
    [InlineData("--- > *first\n--- > last*","*first|last*","")]
    [InlineData("--- - *first\n---   last*","*first|last*","")]
    [InlineData("--- - *first\n--- - last*","","")]
    [InlineData("--- *first\n---\n--- last*","","")]
    [InlineData("--- # *first\n--- last*","","")]
    [InlineData("--- *first\n--- ```\n--- last*\n--- ```","","")]
    [InlineData("--- *first\n--- > last*","","")]
    [InlineData("--- :::{code-block} lua\n--- **hidden**\n--- :::\n--- *after*","*after*","")]
    [InlineData("--- ::::{code} sql\n--- :::\n--- **hidden**\n--- ::::\n--- *after*","*after*","")]
    [InlineData("--- :::{note}\n--- **visible**\n--- :::","","**visible**")]
    [InlineData("--- :::\n--- *visible*","*visible*","")]
    public async Task DescriptionRanges(string body,string em,string strong)
    {
        var text=(body.StartsWith("---")?body:"--- "+body)+"\nlocal a=1";
        Open(text); Query("annotator"); var groups=(await Run())[2].AsArray();
        var lines=text.Split('\n');
        foreach(var (type,expected) in new[]{(5,em),(6,strong)})
        {
            var ranges=groups.Where(g=>(int)g["type"]==type).SelectMany(g=>g["ranges"].AsArray());
            var words=ranges.Select(r=>lines[(int)r["start"]["line"]][(int)r["start"]["character"]..(int)r["end"]["character"]]);
            Assert.Equal(expected,string.Join('|',words));
        }
    }

    [Fact] public async Task Markup()
    {
        const string text="--- 中文𐐀 *em* **strong** `*code*` \\*escape\\*";
        Open(text+"\nlocal a=1"); Query("annotator"); var groups=(await Run())[2].AsArray();
        foreach(var (type,word) in new[]{(5,"*em*"),(6,"**strong**")})
        {
            var range=Assert.Single(Assert.Single(groups,g=>(int)g!["type"]! == type)!["ranges"]!.AsArray());
            Assert.Equal(word,text[(int)range!["start"]!["character"]!..(int)range["end"]!["character"]!]);
        }
    }
    [Theory][InlineData("class","Thing",0)][InlineData("alias","Id integer",2)][InlineData("enum","Color",1)]
    public async Task Tags(string tag,string declaration,int kind)
    {
        var prefix="---@"+tag+" "; Open(prefix+declaration+"\nlocal T={}"); Query("gutter");
        var item=Assert.Single((await Run())[2].AsArray())!; var name=declaration.Split(' ')[0];
        Assert.Equal(kind,(int)item["kind"]!); Assert.Equal(kind==1?null:name,(string)item["data"]);
        Assert.Equal(prefix.Length,(int)item["range"]!["start"]!["character"]!);
        Assert.Equal(prefix.Length+name.Length,(int)item["range"]!["end"]!["character"]!);
    }
    const string Child="---@class Child: Base\nlocal C={}\nfunction C:run() end";
    void Family() { Open("---@class Base\n---@field run fun()\nlocal B={}","base.lua"); Open(Child); }
    [Fact] public async Task Override()
    {
        Family(); Query("gutter"); var item=Assert.Single((await Run())[2].AsArray(),x=>(int)x!["kind"]! == 5)!;
        Assert.Equal("overrides method",(string)item["detail"]!); Assert.EndsWith("base.lua#1#0",(string)item["data"]!);
        Assert.Equal(2,(int)item["range"]!["start"]!["line"]!); Assert.True(JsonNode.DeepEquals(item["range"]!["start"],item["range"]!["end"]));
    }
    [Fact] public async Task Descendants()
    {
        Family(); Open("\n---@class Sub: Child\nlocal S={}","sub.lua");
        Send("emmy/gutter/detail",new {data="Base"},2); Change(Child.Replace(": Base",": Other")); Send("emmy/gutter/detail",new {data="Base"},3);
        Send("emmy/gutter/detail",new {data="Missing"},4); var r=await Run(); var sites=r[2]["locations"]!.AsArray();
        Assert.Equal(2,sites.Count); Assert.Contains(sites,s=>(string)s!["uri"]! == UriFor("sub.lua") && (int)s["line"]! == 1);
        Assert.Contains(sites,s=>(string)s!["uri"]! == UriFor("main.lua") && (int)s["line"]! == 0);
        Assert.Empty(r[3]["locations"]!.AsArray()); Assert.Null(r[4]);
    }
    [Fact] public async Task ReloadSettings()
    {
        Family(); Change(Child+"\n--- **strong**\nlocal x=1"); Query("gutter"); Query("annotator",3);
        Send("workspace/didChangeConfiguration",new {settings=new {Lua=new {hint=new {overrideHint=false},semanticTokens=new {renderDocumentationMarkup=false}}}});
        Query("gutter",4); Query("annotator",5); var r=await Run();
        Assert.Equal(2,r[2].AsArray().Count); Assert.Single(r[4].AsArray());
        Assert.Contains(r[3].AsArray(),x=>(int)x!["type"]! == 6 && x["ranges"].AsArray().Count==1);
        Assert.DoesNotContain(r[5].AsArray(),x=>(int)x!["type"]! >= 5);
    }
    [Fact] public async Task Cycle()
    {
        Open("---@class A: B\nlocal A={}\n---@class B: A\nlocal B={}");
        Send("emmy/gutter/detail",new {data="A"},2);
        var site=Assert.Single((await Run())[2]["locations"].AsArray()); Assert.Equal(2,(int)site["line"]);
    }
    [Fact] public async Task Disabled()
    {
        File.WriteAllText(Path.Combine(root.FullName,".emmyrc.json"),"""{"hint":{"overrideHint":false},"semanticTokens.renderDocumentationMarkup":false}""");
        Family(); Change(Child+"\n--- *word*\nlocal x=1"); Query("gutter"); Query("annotator",3); var r=await Run();
        Assert.Single(r[2].AsArray()); Assert.DoesNotContain(r[3].AsArray(),x=>(int)x!["type"]! >= 5);
    }
}
