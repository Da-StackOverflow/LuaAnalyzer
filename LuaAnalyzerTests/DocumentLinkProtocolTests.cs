using LuaAnalyzer.Lsp;
using System.Text;
using System.Text.Json;
namespace LuaAnalyzer.Tests;
public class DocumentLinkProtocolTests
{
    [Theory]
    [InlineData("require('dep')",8,13)]
    [InlineData("require \"dep\"",8,13)]
    [InlineData("local x='./dep.lua'",8,19)]
    [InlineData("-- require('dep')",-1,0)]
    [InlineData("require('absent')",-1,0)]
    [InlineData("local x='dep'",-1,0)]
    public async Task Links(string text,int start,int end)
    {
        var (replies,rootUri)=await Request(text);
        Assert.True(replies[1].GetProperty("capabilities").TryGetProperty("documentLinkProvider",out _));
        var links=replies[2]; Assert.Equal(start<0?0:1,links.GetArrayLength());
        if(start<0) return;
        Assert.Equal(rootUri+"/dep.lua",links[0].GetProperty("target").GetString());
        var range=links[0].GetProperty("range");
        Assert.Equal(start,range.GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(end,range.GetProperty("end").GetProperty("character").GetInt32());
    }
    [Theory]
    [InlineData("FF0000","0080FF")]
    [InlineData("#ff0000","#0080FF")]
    [InlineData("ff000080","0080FF40")]
    [InlineData("#ff000080","#0080FF40")]
    public async Task Colors(string hex,string expected)
    {
        var prefix="local x=[[中文𐐀 ";
        var (replies,_)=await Request(prefix+hex+" abcde 1234567 z123456 ]] -- #ff0000",prefix.Length,hex.Length);
        Assert.True(replies[1].GetProperty("capabilities").GetProperty("colorProvider").GetBoolean());
        var item=Assert.Single(replies[3].EnumerateArray());
        Assert.Equal(prefix.Length,item.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
        Assert.Equal(1d,item.GetProperty("color").GetProperty("red").GetDouble());
        Assert.Equal(hex.Length>=8?128d/255:1d,item.GetProperty("color").GetProperty("alpha").GetDouble(),6);
        var edit=Assert.Single(replies[4].EnumerateArray()).GetProperty("textEdit");
        Assert.Equal(expected,edit.GetProperty("newText").GetString());
    }
    [Theory]
    [InlineData(11,6)]
    [InlineData(12,3)]
    public async Task FormatEdits(int id,int count)
    {
        var (replies,_)=await Request("if x then\na=1\nb=2\nend");
        var edits=replies[id].EnumerateArray().ToArray();
        Assert.Equal(count,edits.Length);
        Assert.Equal("  ",edits[0].GetProperty("newText").GetString());
        if(id==12) Assert.All(edits,e=>Assert.Equal(1,e.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()));
    }
    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    public async Task ExpressionWidthProtocol(int id)
    {
        var (replies,_)=await Request("if x then\n  Builder:new():a():b()\nend");
        var edits=replies[id].EnumerateArray().ToArray();
        Assert.Equal(2,edits.Length);
        Assert.Equal(new[]{15,19},edits.Select(e=>e.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32()));
        Assert.All(edits,e=>Assert.Equal("\n    ",e.GetProperty("newText").GetString()));
    }
    [Fact]
    public async Task ResolveOverloads()
    {
        var (replies,root)=await Request("math.ra");
        var item=Assert.Single(replies[13].GetProperty("items").EnumerateArray(),x=>x.GetProperty("label").GetString()=="random");
        Assert.Equal(root+"/main.lua",item.GetProperty("data").GetProperty("uri").GetString());
        Assert.Equal(7,item.GetProperty("data").GetProperty("offset").GetInt32());
        var docs=replies[14].GetProperty("documentation").GetProperty("value").GetString();
        Assert.Contains("integer",docs);
        Assert.Contains("number",docs);
        Assert.Equal(3,docs.Split('\n').Length);
    }
    [Fact]
    public async Task DerivedClasses()
    {
        var (replies,_)=await Request("---@class Base\nlocal B={}\n---@class Child: Base\nlocal C={}\n---@class Sub: Child\nlocal S={}\n---@class Other\nlocal O={}");
        var locations=replies[9].EnumerateArray().ToArray();
        Assert.Equal(new[]{2,4},locations.Select(l=>l.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()));
    }
    [Fact]
    public async Task MemberImplementations()
    {
        var (r,_)=await Request("---@class Base\n---@field run fun()\nlocal B={}\n---@class Child: Base\nlocal C={}\nfunction C:run() end\n---@class Sub: Child\nlocal S={}\nS.run=function() end\n---@class Other\nlocal O={}\nfunction O:run() end\nB:run()");
        foreach(int id in new[]{25,26})
            Assert.Equal(new[]{5,8},r[id].EnumerateArray().Select(x=>x.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()));
    }
    [Theory]
    [InlineData("local C={run=function() end}",1,9)]
    [InlineData("local C={}\nfunction C:run() end",2,11)]
    [InlineData("local C={}\nC.run=function() end",2,2)]
    public async Task CrossFileImplementation(string body,int line,int column)
    {
        var (r,root)=await Request("---@class Base\n---@field run fun()\nlocal B={}",implementation:"---@class Child: Base\n"+body);
        var site=Assert.Single(r[25].EnumerateArray());
        Assert.Equal(root+"/dep.lua",site.GetProperty("uri").GetString());
        var start=site.GetProperty("range").GetProperty("start");
        Assert.Equal(line,start.GetProperty("line").GetInt32());
        Assert.Equal(column,start.GetProperty("character").GetInt32());
    }
    [Fact]
    public async Task NestedFrame()
    {
        var (r,_)=await Request("local function show(x)\n local y=x\n local cb=function(hidden) return hidden end\n return y\nend");
        Assert.DoesNotContain(r[10].EnumerateArray(),v=>v.GetProperty("variableName").GetString()=="hidden");
        Assert.Contains(r[10].EnumerateArray(),v=>v.GetProperty("variableName").GetString()=="y");
    }
    [Fact]
    public async Task InlineVariables()
    {
        var (replies,_)=await Request("local function show(x)\n local y=x\n return y\nend\nlocal outside=1");
        var values=replies[10].EnumerateArray().ToArray();
        Assert.Equal(new[]{"x","y","x","y"},values.Select(v=>v.GetProperty("variableName").GetString()));
        Assert.All(values,v=>Assert.True(v.GetProperty("caseSensitiveLookup").GetBoolean()));
    }
    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task Calls(int id)
    {
        var (replies,root)=await Request("local function leaf() end\nlocal function root() leaf(); leaf() end\nroot()\n");
        var result=replies[id];
        if(id==8)
        {
            Assert.Equal(2,result.GetArrayLength());
            Assert.Equal("2 references",result[0].GetProperty("command").GetProperty("title").GetString());
            return;
        }
        var entry=Assert.Single(result.EnumerateArray());
        var fn=id==5?entry:entry.GetProperty(id==6?"from":"to");
        Assert.Equal(id==6?"root":"leaf",fn.GetProperty("name").GetString());
        Assert.Equal(root+"/main.lua",fn.GetProperty("uri").GetString());
        if(id!=5) Assert.Equal(2,entry.GetProperty("fromRanges").GetArrayLength());
    }
    [Theory]
    [InlineData("local function work() end return work","local work=require('dep')","work")]
    [InlineData("local function work() end return {work=work}","local m=require('dep')","m.work")]
    [InlineData("local M={} function M:work() end return M","local m=require('dep')","m:work")]
    [InlineData("local M={} function M.work() end return M","local m=require('dep') local a=m","a.work")]
    [InlineData("local M={} M.work=function() end return M","","require('dep').work")]
    [InlineData("return {work=function() end}","local work=require('dep').work","work")]
    [InlineData("return {work=function() end}","local m=require('relay')","m.work")]
    [InlineData("local x,work=1,function() end return work","local work=require('dep')","work")]
    [InlineData("local M={} M.x,M.work=1,function() end return M","local m=require('dep')","m.work")]
    [InlineData("local function work() end local M={} M.work=work return M","local m=require('dep')","m.work")]
    public async Task CrossFileHierarchy(string dep,string imports,string target)
    {
        var text=imports+"\nlocal function run()\n  "+target+"()\n  "+target+"()\nend";
        int column=2+target.Length-4;
        var (r,root)=await Request(text,column,dep:dep);
        var prepared=Assert.Single(r[20].EnumerateArray());
        Assert.Equal(root+"/dep.lua",prepared.GetProperty("uri").GetString());
        Assert.Equal("work",prepared.GetProperty("name").GetString());
        foreach(int id in new[]{21,22})
        {
            var edge=Assert.Single(r[id].EnumerateArray());
            Assert.Equal(root+(id==21?"/main.lua":"/dep.lua"),edge.GetProperty(id==21?"from":"to").GetProperty("uri").GetString());
            var ranges=edge.GetProperty("fromRanges");
            Assert.Equal(2,ranges.GetArrayLength());
            for(int i=0;i<2;i++)
            {
                Assert.Equal(i+2,ranges[i].GetProperty("start").GetProperty("line").GetInt32());
                Assert.Equal(column,ranges[i].GetProperty("start").GetProperty("character").GetInt32());
                Assert.Equal(column+4,ranges[i].GetProperty("end").GetProperty("character").GetInt32());
            }
        }
        var locations=Assert.Single(r[23].EnumerateArray()).GetProperty("command").GetProperty("arguments")[2];
        Assert.Equal(2,locations.EnumerateArray().Count(x=>x.GetProperty("uri").GetString()==root+"/main.lua" && x.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32()>=2));
        Assert.Empty(r[24].EnumerateArray());
    }
    private static async Task<(Dictionary<int,JsonElement>,string)> Request(string text,int offset=0,int length=0,string dep=null,string implementation=null)
    {
        var rootUri=new Uri(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).AbsoluteUri;
        var uri=rootUri+"/main.lua";
        using var input=new MemoryStream(); using var output=new MemoryStream();
        void Send(object message)
        {
            var body=JsonSerializer.SerializeToUtf8Bytes(message);
            input.Write(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n")); input.Write(body);
        }
        Send(new {jsonrpc="2.0",id=1,method="initialize",@params=new {rootUri}});
        void Open(string uri,string text) => Send(new {jsonrpc="2.0",method="textDocument/didOpen",@params=new {textDocument=new {uri,text,version=1,languageId="lua"}}});
        var dependency=rootUri+"/dep.lua";
        Open(dependency,implementation??dep??"return {}");
        if(dep!=null)
        {
            Open(rootUri+"/relay.lua","return require('dep')");
            Open(rootUri+"/other.lua",dep);
        }
        Open(uri,text);
        if(dep!=null)
        {
            object Item(string uri,int line,int character)=>new {uri,selectionRange=new {start=new {line,character}}};
            void Query(int id,string method,object args)=>Send(new {jsonrpc="2.0",id,method,@params=args});
            Query(20,"textDocument/prepareCallHierarchy",new {textDocument=new {uri},position=new {line=2,character=offset}});
            var incoming=new {item=Item(dependency,0,dep.IndexOf("work",StringComparison.Ordinal))};
            Query(21,"callHierarchy/incomingCalls",incoming);
            Query(22,"callHierarchy/outgoingCalls",new {item=Item(uri,1,15)});
            Query(23,"textDocument/codeLens",new {textDocument=new {uri=dependency}});
            Send(new {jsonrpc="2.0",method="textDocument/didChange",@params=new {textDocument=new {uri,version=2},contentChanges=new[]{new {text=text.Replace("'dep'","'other'").Replace("'relay'","'other'")}}}});
            Query(24,"callHierarchy/incomingCalls",incoming);
        }
        Send(new {jsonrpc="2.0",id=2,method="textDocument/documentLink",@params=new {textDocument=new {uri}}});
        if(length>0)
        {
            var range=new {start=new {line=0,character=offset},end=new {line=0,character=offset+length}};
            var color=new {red=0,green=0.5,blue=1,alpha=0.25};
            Send(new {jsonrpc="2.0",id=3,method="textDocument/documentColor",@params=new {textDocument=new {uri}}});
            Send(new {jsonrpc="2.0",id=4,method="textDocument/colorPresentation",@params=new {textDocument=new {uri},range,color}});
        }
        if(text=="math.ra")
        {
            Send(new {jsonrpc="2.0",id=13,method="textDocument/completion",@params=new {textDocument=new {uri},position=new {line=0,character=text.Length}}});
            Send(new {jsonrpc="2.0",id=14,method="completionItem/resolve",@params=new {label="random",data=new {uri,offset=text.Length}}});
        }
        if(text.StartsWith("if x then"))
        {
            var textDocument=new {uri};
            var range=new {start=new {line=1,character=0},end=new {line=2,character=0}};
            var options=new {tabSize=2,insertSpaces=true,preferChainBreakOnStatementTail=text.Contains("Builder:new()")};
            Send(new {jsonrpc="2.0",id=11,method="textDocument/formatting",@params=new {textDocument,options}});
            Send(new {jsonrpc="2.0",id=12,method="textDocument/rangeFormatting",@params=new {textDocument,range,options}});
        }
        if(text.StartsWith("---@class Base"))
        {
            var textDocument=new {uri};
            if(text.Contains("---@field run"))
            {
                Send(new {jsonrpc="2.0",id=25,method="textDocument/implementation",@params=new {textDocument,position=new {line=1,character=11}}});
                Send(new {jsonrpc="2.0",id=26,method="textDocument/implementation",@params=new {textDocument,position=new {line=12,character=3}}});
            }
            var position=new {line=0,character=11};
            Send(new {jsonrpc="2.0",id=9,method="textDocument/implementation",@params=new {textDocument,position}});
        }
        if(text.StartsWith("local function show"))
        {
            var textDocument=new {uri};
            var range=new {start=new {line=1,character=3},end=new {line=2,character=8}};
            Send(new {jsonrpc="2.0",id=10,method="textDocument/inlineValue",@params=new {textDocument,range,context=new {frameId=1,stoppedLocation=range}}});
        }
        if(text.StartsWith("local function leaf"))
        {
            var textDocument=new {uri};
            var position=new {line=1,character=24};
            object Item(int line) => new {uri,selectionRange=new {start=new {line,character=15}}};
            Send(new {jsonrpc="2.0",id=5,method="textDocument/prepareCallHierarchy",@params=new {textDocument,position}});
            Send(new {jsonrpc="2.0",id=6,method="callHierarchy/incomingCalls",@params=new {item=Item(0)}});
            Send(new {jsonrpc="2.0",id=7,method="callHierarchy/outgoingCalls",@params=new {item=Item(1)}});
            Send(new {jsonrpc="2.0",id=8,method="textDocument/codeLens",@params=new {textDocument}});
        }
        input.Position=0; await new LspServer().RunAsync(input,output); output.Position=0;
        var replies=new Dictionary<int,JsonElement>();
        while(await LspIo.ReadMessageAsync(output,default) is string body)
        {
            using var doc=JsonDocument.Parse(body); var msg=doc.RootElement;
            if(msg.TryGetProperty("id",out var id) && msg.TryGetProperty("result",out var result)) replies[id.GetInt32()]=result.Clone();
        }
        return (replies,rootUri);
    }
}
