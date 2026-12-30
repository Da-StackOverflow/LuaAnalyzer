using System.Text.Json.Nodes;
namespace LuaAnalyzer.Tests;
public partial class RequestPumpTests
{
    [Theory]
    [InlineData("local a={}\na[#]",true)]
    [InlineData("---@type string[]\nlocal a\na[ #  ]",true)]
    [InlineData("---@class A\n---@field [int] string\n---@type A\nlocal a\na[#]",true)]
    [InlineData("local a={}\na[1 + #]",false)]
    [InlineData("local a={}\na[#a]",false)]
    [InlineData("local a=1\na[#]",false)]
    [InlineData("---@type table<string, integer>\nlocal a\na[#]",true)]
    [InlineData("---@class Parent\n---@field [integer] boolean\nlocal p={}\n---@class Child: Parent\nlocal a={}\na[#]",true)]
    [InlineData("---@class Dict\n---@field [string] integer\n---@type Dict\nlocal a\na[#]",false)]
    [InlineData("local a={}\n-- a[#]",false)]
    public async Task AppendIndex(string source,bool offered)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=JsonNode.Parse("""{"completion":{"completionItem":{"snippetSupport":true}}}""");
        var lines=source.Split('\n');
        int character=lines[^1].IndexOf('#')+1;
        var result=await Send(init,OpenMain(source),Message("textDocument/completion",3,new {textDocument=new {uri=MainUri},position=new {line=lines.Length-1,character}}));
        var matches=result[^1]["result"]["items"].AsArray().Where(i=>(string)i["label"]=="#a + 1").ToArray();
        if(!offered) { Assert.Empty(matches);return; }
        var item=Assert.Single(matches);
        Assert.Equal(15,(int)item["kind"]);
        Assert.Equal(2,(int)item["insertTextFormat"]);
        Assert.Equal("a + 1] = $0",(string)item["textEdit"]["newText"]);
        Assert.Equal(character,(int)item["textEdit"]["range"]["start"]["character"]);
        Assert.Equal(lines[^1].Length,(int)item["textEdit"]["range"]["end"]["character"]);
    }

    [Theory,InlineData("%3A"),InlineData("%3a")]
    public async Task VSCodeEncodedWorkspaceUriFindsDiskFiles(string colon)
    {
        string Encode(string uri)=>uri.Replace(":/",colon+"/",StringComparison.Ordinal).Replace("file"+colon+"/","file:/",StringComparison.Ordinal);
        var init=Init();
        init.Params["clientInfo"]=new JsonObject{["name"]="Visual Studio Code"};
        init.Params["capabilities"]["window"]=new JsonObject{["workDoneProgress"]=true};
        init.Params["workDoneToken"]=42;
        var folder=Encode(new Uri(root.FullName).AbsoluteUri);
        init.Params["rootUri"]=folder;
        init.Params["workspaceFolders"]=new JsonArray(new JsonObject{["uri"]=folder,["name"]="root"});
        File.WriteAllText(Path.Combine(root.FullName,"provider.lua"),"SharedUI = {}\n");
        var open=OpenMain("return SharedUI");var uri=Encode(MainUri);open.Params["textDocument"]["uri"]=uri;
        var replies=await Send(init,Ready(),open,Message("textDocument/definition",72,new {textDocument=new {uri},position=new {line=0,character=8}}));
        Assert.Contains(replies,x=>(string)x["method"]=="$/progress" && (int)x["params"]["token"]==42 && ((string)x["params"]["value"]["message"])?.Contains("发现 1 个文件")==true);
        Assert.Contains("provider.lua",replies[^1]["result"].ToJsonString());
    }
    [Fact] public async Task VSCodeInitialLoadUsesClientProgressToken()
    {
        var init=Init();
        init.Params["clientInfo"]=new JsonObject{["name"]="Visual Studio Code"};
        init.Params["capabilities"]["window"]=new JsonObject{["workDoneProgress"]=true};
        init.Params["workDoneToken"]="initial-load";
        File.WriteAllText(Path.Combine(root.FullName,"boot.lua"),"Boot = 1");
        var replies=await Send(init,Ready());
        var events=replies.Where(x=>(string)x["method"]=="$/progress").Select(x=>x["params"]).ToArray();
        Assert.All(events,x=>Assert.Equal("initial-load",(string)x["token"]));
        Assert.Equal("begin",(string)events.First()["value"]["kind"]);
        Assert.Equal("end",(string)events.Last()["value"]["kind"]);
        var counts=events.SkipLast(1).Select(x=>(int)x["value"]["percentage"]).ToArray();
        Assert.Equal(0,counts.First());Assert.Equal(100,counts.Last());
        Assert.Equal(counts.Order().ToArray(),counts);Assert.True(counts.Length>=5);
        Assert.True(Array.IndexOf(replies.ToArray(),events.Last().Parent)<Array.FindIndex(replies.ToArray(),r=>(int?)r["id"]==1));
    }
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public async Task WorkspaceProgressHandshake(bool enabled,bool rejected)
    {
        var init=Init();
        init.Params["capabilities"]["window"]=new JsonObject { ["workDoneProgress"]=enabled };
        var start=await Send(init,Ready());
        var create=start.Where(r=>(string)r["method"]=="window/workDoneProgress/create").ToArray();
        if(!enabled) { Assert.Empty(create); return; }
        var request=Assert.Single(create);
        var ack=Ack(request,rejected);
        var replies=await Send(ack,Configure("luax"));
        var events=replies.Where(r=>(string)r["method"]=="$/progress").Select(r=>r["params"]).ToArray();
        if(rejected) { Assert.Empty(events); return; }
        Assert.Equal(new[]{"begin","report","end"},events.Select(e=>(string)e["value"]["kind"]).ToArray());
        Assert.All(events,e=>Assert.Equal((string)request["params"]["token"],(string)e["token"]));
        Assert.NotEqual((string)request["id"],(string)Assert.Single(replies,r=>(string)r["method"]=="window/workDoneProgress/create")["id"]);
    }
}
