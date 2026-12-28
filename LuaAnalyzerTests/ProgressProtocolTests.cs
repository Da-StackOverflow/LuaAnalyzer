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
