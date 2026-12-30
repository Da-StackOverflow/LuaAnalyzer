using System.Diagnostics;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Lsp;
namespace LuaAnalyzer.Tests;

public partial class RequestPumpTests
{
    [Theory][InlineData(true)][InlineData(false)]
    public async Task DocModulePrecedesSameNamedFile(bool fileFirst)
    {
        RpcMessage Open(string name,string text)=>Message("textDocument/didOpen",null,new {textDocument=new {uri=new Uri(Path.Combine(root.FullName,name)).AbsoluteUri,version=1,languageId="lua",text}});
        var module=Open("types.lua","---@class widgets.Button\n");
        var file=Open("widgets.lua","return {}");
        const string prefix="--- :lua:obj:`";
        var replies=await Send(Init(),Message("workspace/didChangeConfiguration",null,new {settings=new {doc=new {syntax="rst"}}}),fileFirst?file:module,fileFirst?module:file,OpenMain(prefix+"`"),Message("textDocument/completion",2,new {textDocument=new {uri=MainUri},position=new {line=0,character=prefix.Length},context=new {triggerKind=1}}));
        Assert.Equal(new[]{9,17},replies[^1]["result"]["items"].AsArray().Where(t=>(string)t["label"]=="widgets").Select(t=>(int)t["kind"]));
    }
    [Fact] public async Task DocumentSymbolLeafOmitsNullChildren()
    {
        var replies=await Send(Init(),OpenMain("local unsaved=2"),MainSymbols());
        var symbol=Assert.Single(Assert.Single(replies,r=>(int?)r["id"]==72)["result"].AsArray()).AsObject();
        Assert.Equal("unsaved",(string)symbol["name"]);
        Assert.Equal(6,(int)symbol["range"]["start"]["character"]);
        Assert.Equal(13,(int)symbol["selectionRange"]["end"]["character"]);
        Assert.False(symbol.ContainsKey("children"));
    }
    [Theory,InlineData(true),InlineData(false)]
    public async Task VSCodeScanRootsOverrideConfiguredSubdirectories(bool multi)
    {
        var other=Directory.CreateTempSubdirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName,"only"));
            File.WriteAllText(Path.Combine(root.FullName,".emmyrc.json"),"""{"workspace":{"workspaceRoots":["only"],"ignoreDir":["excluded"]}}""");
            var dir=multi?other.FullName:root.FullName;
            var defs=Path.Combine(dir,"defs.lua");
            File.WriteAllText(defs,"SharedUI = {}\n");
            var init=Init();init.Params["clientInfo"]=new JsonObject{["name"]="Visual Studio Code"};
            if(multi) init.Params["workspaceFolders"]=System.Text.Json.JsonSerializer.SerializeToNode(new[]{root.FullName,dir}.Select(d=>new {uri=new Uri(d).AbsoluteUri,name=Path.GetFileName(d)}));
            var result=await Send(init,OpenMain("return SharedUI"),Message("textDocument/definition",72,new {textDocument=new {uri=MainUri},position=new {line=0,character=8}}));
            Assert.Contains("defs.lua",result[^1]["result"].ToJsonString());
        }
        finally {other.Delete(true);}
    }
    [Theory]
    [InlineData("\"Modules/UI/Reward\"", "Reward")]
    [InlineData("\"Modules/UI/Reward\"", "/UI")]
    [InlineData("('Modules.UI.Reward')", ".UI")]
    [InlineData("[[Modules/UI/Reward]]", "[[")]
    public async Task RequireLiteralTargetsModule(string argument, string marker)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root.FullName,"Modules","UI"));
        var target = Path.Combine(folder.FullName,"Reward.lua");
        File.WriteAllText(target,"return {}");
        var code = "local Reward = require " + argument;
        var at = new {textDocument=new {uri=MainUri},position=new {line=0,character=code.LastIndexOf(marker,StringComparison.Ordinal)}};
        var replies = await Send(Init(),OpenMain(code),Message("textDocument/definition",72,at));
        Assert.Equal(Path.GetFullPath(target), new Uri((string)replies[^1]["result"]["uri"]).LocalPath, ignoreCase:true);
    }
    [Fact] public async Task LargeEditorFindsUnopenedClassAfterDuplicateEvents()
    {
        for(int i=0;i<1000;i++) File.WriteAllText(Path.Combine(root.FullName,$"m{i}.lua"),"return 42");
        var provider=Path.Combine(root.FullName,"provider.lua");
        File.WriteAllText(provider,"---@class UnopenedProvider\nlocal P={}\nreturn P");
        var init=Init();init.Params["clientInfo"]=new JsonObject{["name"]="Visual Studio Code"};
        var watch=Message("workspace/didChangeWatchedFiles",null,new {changes=new[]{new {uri=new Uri(provider).AbsoluteUri,type=2}}});
        var replies=await Send(init,OpenMain("---@type UnopenedProvider\nlocal p"),watch,watch,Message("textDocument/definition",73,new {textDocument=new {uri=MainUri},position=new {line=0,character=12}}));
        Assert.Contains("provider.lua",replies[^1]["result"].ToJsonString());
    }
    [Fact] public async Task LargeVSCodeWorkspaceLoadsImportsFromUnsavedBuffers()
    {
        for(int i=0;i<1000;i++) File.WriteAllText(Path.Combine(root.FullName,$"m{i}.lua"),"return 42");
        var init=Init();init.Params["clientInfo"]=new JsonObject{["name"]="Visual Studio Code"};
        var replies=await Send(init,OpenMain("local value=require('m999')\nreturn value"),Message("textDocument/definition",72,new {textDocument=new {uri=MainUri},position=new {line=0,character=22}}));
        Assert.Contains("m999.lua",replies[^1]["result"].ToJsonString());
    }
    [Fact] public void GlobalFactoryMethodResolvesAcrossFilesWithoutCapturingLocal()
    {
        var ws=new LuaAnalyzer.Analysis.Workspace([root.FullName]);
        var helper=ws.AddFile(Path.Combine(root.FullName,"ComponentHelper.lua"),"---@class ComponentHelper\nComponentHelper = Class('ComponentHelper')\nfunction ComponentHelper.UpdateObjList(self, items) end");
        var caller=ws.AddFile(Path.Combine(root.FullName,"CityScreen.lua"),"ComponentHelper.UpdateObjList(self, {})\nlocal ComponentHelper={}\nComponentHelper.UpdateObjList(self, {})");
        ws.Analyze();
        var service=new LuaAnalyzer.Analysis.LanguageService(ws);
        int pos=caller.Text.IndexOf("UpdateObjList",StringComparison.Ordinal)+1;
        var loc=service.GotoDefinition(caller.Path,pos);
        Assert.Equal(helper.Path,loc?.FilePath);
        Assert.Equal(helper.Text.IndexOf("UpdateObjList",StringComparison.Ordinal),loc.Range.Start);
        Assert.Contains("UpdateObjList",service.Hover(caller.Path,pos).Contents);
        Assert.NotEqual(helper.Path,service.GotoDefinition(caller.Path,caller.Text.LastIndexOf("UpdateObjList",StringComparison.Ordinal)+1)?.FilePath);
    }
    [Fact] public async Task SelfFieldLinksToAssignmentOnSameOwner()
    {
        const string code="---@class ListView\nlocal ListView=Class('ListView')\nlocal A=Class('A')\nfunction A:Init() self.rows=ListView() end\nfunction A:Show() return self.rows end";
        var at=new {textDocument=new {uri=MainUri},position=new {line=4,character=31}};
        var replies=await Send(Init(),OpenMain(code),Message("textDocument/hover",71,at),Message("textDocument/definition",72,at));
        var hover=Assert.Single(replies,r=>(int?)r["id"]==71)["result"].AsObject();
        Assert.Contains("ListView",(string)hover["contents"]["value"]);
        Assert.False(hover.ContainsKey("range") && hover["range"]==null);
        Assert.Equal(3,(int)replies[^1]["result"]["range"]["start"]["line"]);
    }
    [Fact] public void EditorFiltersPreserveProjectExclusions()
    {
        File.WriteAllText(Path.Combine(root.FullName,".emmyrc.json"),"""{"workspace":{"ignoreGlobs":["**/generated.lua"]}}""");
        var cfg=ProjectConfig.Load(root.FullName,JsonNode.Parse("""{"workspace":{"ignoreGlobs":["**/.git"]}}""").AsObject(),editorRoots:true);
        Assert.Contains("**/generated.lua",cfg.IgnoreGlobs);
        Assert.Contains("**/.git",cfg.IgnoreGlobs);
    }
    [Fact] public void LspCoverageInventory()
    {
        var map=JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"LspCoverage.json"))).AsObject();
        Assert.Equal(231,map.Count);Assert.Equal(273,map.Sum(p=>(int)p.Value["queries"]));
        var cases=JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"LspSequences.json"))).AsArray();
        Assert.Equal(207,cases.Count);Assert.Equal(207,cases.Select(c=>(string)c["id"]).Distinct().Count());
        foreach(var c in cases) Assert.Equal(c["actions"].AsArray().Count(a=>(string)a["op"]!="open"),(int)map[(string)c["id"]]["queries"]);
        Assert.Single(map,p=>(string)p.Value["test"]=="upstream-ignored");Assert.Single(map,p=>(string)p.Value["test"]=="commented-no-assertions");
    }
    [Theory][InlineData("Neovim","Lua","emmylua")][InlineData("Cursor","emmylua","files")]
    public async Task EditorConfiguration(string name,string first,string second)
    {
        var init=Init();init.Params["clientInfo"]=new JsonObject{["name"]=name};init.Params["capabilities"]["workspace"]["configuration"]=true;
        var startup=await Send(init,Ready());var config=Assert.Single(startup,r=>(string)r["method"]=="workspace/configuration");
        Assert.Equal(new[]{first,second},config["params"]["items"].AsArray().Select(i=>(string)i["section"]));
        var watch=Assert.Single(startup,r=>(string)r["method"]=="client/registerCapability");
        var response=Ack(config);response.Result=JsonNode.Parse(name=="Cursor"?"""[{"runtime":{"version":null}},{"associations":{"*.luau":"Lua"}}]""":"""[{"runtime":{"extensions":["luau"]}},null]""");
        Assert.Contains("**/*.luau",Assert.Single(await Send(Ack(watch),response)).ToJsonString());
    }
    [Fact] public async Task AliasAction()
    {
        var range=new {start=new {line=0,character=0},end=new {line=0,character=5}};
        var diagnostics=new[]{new {range,code="preferred-local-alias",message="alias",data=new {preferredAlias="log"}}};
        var replies=await Send(Init(),OpenMain("print(1)"),Message("textDocument/codeAction",2,new {textDocument=new {uri=MainUri},range,context=new {diagnostics}}));
        var fix=Assert.Single(replies[^1]["result"].AsArray(),r=>(string)r["title"]=="Replace with local alias 'log'");
        Assert.Equal("log",(string)fix["edit"]["changes"][MainUri][0]["newText"]);
    }
    [Theory][InlineData(true)][InlineData(false)] public async Task FormatDiffOption(bool useDiff)
    {
        var replies=await Send(Init(),Message("workspace/didChangeConfiguration",null,new {settings=new {format=new {useDiff}}}),OpenMain("local a=1\nreturn a\n"),Message("textDocument/formatting",2,new {textDocument=new {uri=MainUri},options=new {tabSize=4,insertSpaces=true}}));
        Assert.Equal(useDiff?"local a = 1\n":"local a = 1\nreturn a\n",(string)Assert.Single(replies[^1]["result"].AsArray())["newText"]);
    }
    [Fact] public async Task RepeatedConfiguration()
    {
        await Send(Init(),OpenMain("local x=1"),Configure("lua"));
        Assert.Empty(await Send(Configure("lua")));
        Assert.Single(await Send(Message("workspace/didChangeWatchedFiles",null,new {changes=new[]{new {uri=MainUri,type=2}}})));
    }

    [Theory][InlineData("watch")][InlineData("reindex")][InlineData("load")][InlineData("library")][InlineData("buffer")]
    public async Task ExternalMembership(string scenario)
    {
        var ext=Directory.CreateTempSubdirectory();
        try
        {
            var path=Path.Combine(ext.FullName,"outside.lua");File.WriteAllText(path,"local disk=1");
            var uri=new Uri(path).AbsoluteUri;var textDocument=new {uri};
            RpcMessage Config(object workspace)=>Message("workspace/didChangeConfiguration",null,new {settings=new {workspace}});
            var add=Config(new {workspaceRoots=new[]{ext.FullName}});
            var remove=Config(new {workspaceRoots=Array.Empty<string>()});
            var library=Config(new {library=new[]{ext.FullName}});
            var open=Message("textDocument/didOpen",null,new {textDocument=new {uri,version=1,text="local unsaved=2",languageId="lua"}});
            var symbols=Message("textDocument/documentSymbol",2,new {textDocument});
            if(scenario=="watch")
            {
                var original=(await Send(Init(),Ready()))[1];
                var updated=Assert.Single(await Send(Ack(original),add));
                Assert.Contains(ext.Name,updated.ToJsonString());
                var next=await Send(Ack(updated),remove);
                Assert.Contains(next,r=>(string)r["method"]=="client/unregisterCapability");
                Assert.DoesNotContain(ext.Name,Assert.Single(next,r=>(string)r["method"]=="client/registerCapability").ToJsonString());return;
            }
            await Send(Init(),add);
            if(scenario=="load") {Assert.Equal("disk",(string)(await Send(symbols))[^1]["result"][0]["name"]);return;}
            await Send(open);
            if(scenario=="library")
            {
                var replies=await Send(library,remove);
                Assert.Equal(2,replies.Count);Assert.All(replies,r=>Assert.Empty(r["params"]["diagnostics"].AsArray()));
                Assert.Empty((await Send(symbols))[^1]["result"].AsArray());return;
            }
            if(scenario=="buffer") await Send(library,remove,add);
            else await Send(remove,add,Message("workspace/didChangeWatchedFiles",null,new {changes=new[]{new {uri,type=2}}}));
            Assert.Equal("unsaved",(string)(await Send(symbols))[^1]["result"][0]["name"]);
        }
        finally {ext.Delete(true);}
    }

    [Fact] public async Task ParallelReadsRespectMutationAndCancellation()
    {
        RpcMessage Read(int id)=>Message("textDocument/documentSymbol",id,new {textDocument=new {uri=MainUri}});
        var replies=await Send(Init(),OpenMain("local first=1"),Read(2),Read(3),Message("$/cancelRequest",null,new {id=3}),ChangeMain(5,new {text="local second=2"}),Read(4),Read(5));
        JsonNode ById(int id)=>Assert.Single(replies,x=>x["id"]?.ToString()==id.ToString());
        Assert.Equal("first",(string)ById(2)["result"][0]["name"]);Assert.Equal(-32800,(int)ById(3)["error"]["code"]);
        foreach(int id in new[]{4,5}) Assert.Equal("second",(string)ById(id)["result"][0]["name"]);
    }

    [Theory][InlineData(false)][InlineData(true)]
    public async Task RangeEdit(bool block)
    {
        var source=block?"local function func1()\n    local a = { { a = 1, aa = 2, aaa = 3, aaaa = 4, aaaaa = 5, aaaaaa = 6, aaaaaaa = 7, aaaaaaaaa = 8, aaaaaaaaaa = 9, aaaaaaaaaaa = 10 } }\n    local b\nend\n":"local a=1\nlocal b=2\n";
        var range=new {start=new {line=0,character=0},end=new {line=block?3:0,character=block?3:9}};
        var replies=await Send(Init(),OpenMain(source),Message("textDocument/rangeFormatting",2,new {textDocument=new {uri=MainUri},range,options=new {tabSize=4,insertSpaces=true}}));
        var edit=Assert.Single(replies[^1]["result"].AsArray());Assert.Equal(0,(int)edit["range"]["start"]["line"]);Assert.Equal(block?4:1,(int)edit["range"]["end"]["line"]);
        var text=(string)edit["newText"];
        if(!block) Assert.Equal("local a = 1\n",text);
        else {Assert.Contains("            aaaaaaaaaaa = 10",text);Assert.Contains("    local b",text);Assert.Equal("local function func1()\n    local a = {\n        {\n            a = 1,\n            aa = 2,\n            aaa = 3,\n            aaaa = 4,\n            aaaaa = 5,\n            aaaaaa = 6,\n            aaaaaaa = 7,\n            aaaaaaaaa = 8,\n            aaaaaaaaaa = 9,\n            aaaaaaaaaaa = 10\n        }\n    }\n    local b\nend\n",text);}
    }

    [Fact] public void LineDiff()
    {
        const string a="line1\nline2\nline3\nline4",b="line1\nline2_modified\nline3\nline5";
        var edits=FormatDiff.Compare(a,b);Assert.True(edits.Count>=2);Assert.Equal(b,Apply(a,edits));
    }
    static string Apply(string text,IReadOnlyList<LuaFormatter.Change> edits)
    {
        var result=new System.Text.StringBuilder(text);
        foreach(var e in edits.Reverse()) result.Remove(e.Range.Start,e.Range.Length).Insert(e.Range.Start,e.Text);
        return result.ToString();
    }
    [Theory][InlineData(100,10,10)][InlineData(1000,50,50)][InlineData(5000,100,20)][InlineData(1000,0,10)]
    public void FormatBenchmark(int count,int changed,int limit)
    {
        var lines=Enumerable.Range(0,count).Select(i=>changed==0?"function test()\n    return 42\nend":$"function test_function_{i}()").ToArray();
        var before=string.Join('\n',lines);var after=string.Join('\n',lines.Select((s,i)=>i<changed?s+"\n    -- formatted":s));
        FormatDiff.Compare("a","b");var timer=Stopwatch.StartNew();var edits=FormatDiff.Compare(before,after);timer.Stop();
        Assert.True(timer.ElapsedMilliseconds<limit,$"{timer.ElapsedMilliseconds} ms");Assert.Equal(after,Apply(before,edits));
    }
    [Theory][InlineData("direct")][InlineData("drift")][InlineData("dash")][InlineData("generated")][InlineData("metadata")]
    public void StandardMetadata(string scenario)
    {
        if(scenario=="generated") {Assert.Contains("--- | \"running\" # 正在运行",StandardTranslation.Module("coroutine","zh_CN"));return;}
        if(scenario=="metadata") {Assert.Equal("正在运行",StandardDocumentation.Builtin.Lookup("coroutinelib.status.return.1.running","zh_CN"));Assert.Equal("Is running.",StandardDocumentation.Builtin.Lookup("coroutine.status.return.1.running"));return;}
        string dash=scenario=="dash"?"--":"---";
        string source=(scenario=="direct"?"":"-- moved\n\n")+$"{dash}\n{dash} Returns status.\n{dash} @return\n{dash} | \"running\" # Is running.\n{dash} | \"dead\" # Has finished.\nfunction coroutine.status(co) end\n";
        const string meta="v: 2\nb:\n- a: 'function coroutine.status(co) end'\n  g: 'Returns status.'\n  r: [0, 0, 5, 0]\n  e:\n  - ['status', 'ri:1:running', tail, [3, 17, 3, 29], 'c82a37900965429a', ' ']\n";
        Assert.Equal(source.Replace("Is running.","正在运行。"),StandardTranslation.Apply(source,meta,new Dictionary<string,string>{{"status","正在运行。"}}));
    }
}
