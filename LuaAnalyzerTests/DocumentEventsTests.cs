using System.Text.Json.Nodes;
using LuaAnalyzer.Lsp;
namespace LuaAnalyzer.Tests;

public partial class RequestPumpTests
{
    [Theory][InlineData(1,"initial")][InlineData(2,"updated")][InlineData(-1,"initial")]
    public async Task Utf16BatchLength(int rangeLength,string expected)
    {
        var range=new {start=new {line=0,character=2},end=new {line=0,character=4}};
        var replies=await Send(Init(),OpenMain("local initial=1"),ChangeMain(2,new {text="--𐐀\r\nlocal updated=2"},new {text="ok",range,rangeLength}),MainSymbols());
        Assert.Equal(expected,(string)replies[^1]["result"][0]["name"]);
    }

    [Theory][InlineData("textDocument/didOpen")][InlineData("textDocument/didSave")][InlineData("textDocument/didClose")][InlineData("workspace/didRenameFiles")]
    public async Task MalformedEventsKeepBuffer(string method)
    {
        var replies=await Send(Init(),OpenMain("local initial=1"),Message(method,null,new {textDocument=new {uri=MainUri+".missing"},files=new[]{new {oldUri=MainUri}}}),MainSymbols());
        Assert.Equal("initial",(string)replies[^1]["result"][0]["name"]);
    }

    [Theory][InlineData("{}",false,5000)][InlineData("{\"workspace.enableReindex\":true,\"workspace.reindexDuration\":250}",true,250)]
    [InlineData("{\"workspace\":{\"enableReindex\":true,\"reindexDuration\":8000}}",true,8000)]
    public void ReindexSettings(string json,bool enabled,int duration)
    {
        var config=LuaAnalyzer.Analysis.ProjectConfig.Parse(json);
        Assert.Equal(enabled,config.EnableReindex);
        Assert.Equal((ulong)duration,config.ReindexDuration);
    }

    [Fact]
    public async Task EditorCapabilities()
    {
        var c=(await Send(Init()))[0]["result"]["capabilities"];
        Assert.Equal("utf-16",(string)c["positionEncoding"]);
        Assert.False((bool)c["textDocumentSync"]["save"]["includeText"]);
        Assert.True((bool)c["diagnosticProvider"]["interFileDependencies"]);
        Assert.Equal("**/*",(string)c["workspace"]["fileOperations"]["didRename"]["filters"][0]["pattern"]["glob"]);
        Assert.Equal(13,c["completionProvider"]["triggerCharacters"].AsArray().Count);
        Assert.True(JsonNode.DeepEquals(c["signatureHelpProvider"]["triggerCharacters"],c["signatureHelpProvider"]["retriggerCharacters"]));
    }

    [Theory][InlineData(true)][InlineData(false)]
    public async Task NegotiatedDefinition(bool links)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=JsonNode.Parse("{\"definition\":{\"linkSupport\":"+(links?"true":"false")+"}}");
        var replies=await Send(init,OpenMain("local value=1\nreturn value"),Message("textDocument/definition",2,new {textDocument=new {uri=MainUri},position=new {line=1,character=9}}));
        var result=replies[^1]["result"];
        if(links) result=Assert.Single(result.AsArray());
        Assert.Equal(MainUri,(string)result[links?"targetUri":"uri"]);
        Assert.Equal(6,(int)result[links?"targetSelectionRange":"range"]["start"]["character"]);
    }

    [Theory][InlineData(true)][InlineData(false)]
    public async Task SignatureParameterLabelFormat(bool offsets)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=System.Text.Json.JsonSerializer.SerializeToNode(new {signatureHelp=new {signatureInformation=new {parameterInformation=new {labelOffsetSupport=offsets}}}});
        var r=await Send(init,OpenMain("local function sum(left,right) end\nsum(1,2)"),Message("textDocument/signatureHelp",2,new {textDocument=new {uri=MainUri},position=new {line=1,character=6}}));
        var sig=r[^1]["result"]["signatures"][0];
        var part=sig["parameters"][1]["label"];
        var label=(string)sig["label"];
        Assert.Contains("right",offsets?label[(int)part[0]..(int)part[1]]:(string)part);
    }

    [Theory][InlineData(true)][InlineData(false)]
    public async Task PullSuppressesPush(bool refresh)
    {
        var init=Init();
        init.Params["capabilities"]=System.Text.Json.JsonSerializer.SerializeToNode(new {textDocument=new {diagnostic=new {}},workspace=new {diagnostics=new {refreshSupport=refresh}}});
        var doc=new {textDocument=new {uri=MainUri}};
        var enable=Message("workspace/didChangeConfiguration",null,new {settings=new {diagnostics=new {enables=new[]{"unused"}}}});
        var replies=await Send(init,Ready(),enable,OpenMain("local a=1"),ChangeMain(2,new {text="local unusedVariable=42"}),Message("textDocument/didSave",null,doc),Message("textDocument/diagnostic",2,doc));
        Assert.DoesNotContain(replies,x=>(string)x["method"]=="textDocument/publishDiagnostics");
        Assert.Equal(refresh,replies.Any(x=>(string)x["method"]=="workspace/diagnostic/refresh"));
        var unused=Assert.Single(replies[^1]["result"]["items"].AsArray(),x=>(string)x["code"]=="unused");
        Assert.Equal("EmmyLua",(string)unused["source"]);
        Assert.Equal(1,(int)unused["tags"][0]);
    }

    [Theory][InlineData(0,4)][InlineData(60000,2)]
    public async Task SaveFlushesLatestVersion(int diagnosticInterval,int count)
    {
        var init=Init();
        init.Params["capabilities"]=JsonNode.Parse("""{"textDocument":{"publishDiagnostics":{"versionSupport":true}}}""");
        var settings=new {diagnostics=new {diagnosticInterval}};
        var replies=await Send(init,Ready(),Message("workspace/didChangeConfiguration",null,new {settings}),OpenMain("return 1"),ChangeMain(2,new {text="return 2"}),ChangeMain(3,new {text="return 3"}),Message("textDocument/didSave",null,new {textDocument=new {uri=MainUri}}));
        var pushes=replies.Where(x=>(string)x["method"]=="textDocument/publishDiagnostics").ToArray();
        Assert.Equal(count,pushes.Length);
        Assert.Equal(3,(int)pushes[^1]["params"]["version"]);
    }

    [Theory][InlineData(false)][InlineData(true)]
    public async Task MoveRetainsUnsavedBuffer(bool folder)
    {
        var oldUri=folder?new Uri(Path.Combine(root.FullName,"old")).AbsoluteUri:MainUri;
        var newUri=new Uri(Path.Combine(root.FullName,folder?"new":"new.lua")).AbsoluteUri;
        var uri=folder?oldUri+"/child.lua":oldUri;
        var target=folder?newUri+"/child.lua":newUri;
        var replies=await Send(Init(),Message("textDocument/didOpen",null,new {textDocument=new {uri,text="local retained=1",version=8,languageId="lua"}}),
            Message("workspace/didRenameFiles",null,new {files=new[]{new {oldUri,newUri}}}),
            Message("textDocument/didChange",null,new {textDocument=new {uri=target,version=7},contentChanges=new[]{new {text="local stale=1"}}}),
            Message("textDocument/documentSymbol",3,new {textDocument=new {uri=target}}));
        Assert.Equal("retained",(string)replies[^1]["result"][0]["name"]);
    }

    [Theory][InlineData(true,false)][InlineData(false,false)][InlineData(true,true)]
    public async Task RequireMoveNeedsConsent(bool accept,bool stale)
    {
        var src=Path.Combine(root.FullName,"alpha.lua");
        File.WriteAllText(src,"return {}");
        var init=Init(); init.Params["capabilities"]["workspace"]["applyEdit"]=true;
        await Send(init,OpenMain("local m=require('alpha')\nreturn m"));
        var oldUri=new Uri(src).AbsoluteUri;
        var newUri=new Uri(Path.Combine(root.FullName,"beta.lua")).AbsoluteUri;
        var r=await Send(Message("workspace/didRenameFiles",null,new {files=new[]{new {oldUri,newUri}}}));
        var offer=Assert.Single(r,x=>(string)x["method"]=="window/showMessageRequest");
        if(stale) await Send(ChangeMain(2,new {text="return 0"}));
        var edits=await Send(new RpcMessage { Id=offer["id"].DeepClone(),Result=new JsonObject { ["title"]=accept?"Update imports":"Cancel" } });
        if(!accept || stale) Assert.Empty(edits);
        else Assert.Equal("'beta'",(string)Assert.Single(edits)["params"]["edit"]["changes"][MainUri][0]["newText"]);
    }

    [Theory][InlineData("workspace/diagnostic")][InlineData("textDocument/diagnostic")]
    public async Task InvalidPreviousResults(string method)
    {
        var replies=await Send(Init(),Message(method,2,new {textDocument=new {uri=MainUri},previousResultId=1,previousResultIds=false}),MainSymbols());
        Assert.Equal(-32602,(int)replies[^2]["error"]["code"]);
        Assert.Equal(72,(int)replies[^1]["id"]);
    }
}
