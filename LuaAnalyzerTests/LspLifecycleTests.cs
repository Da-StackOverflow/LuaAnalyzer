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
    [Theory]
    [InlineData("Ids", "number = 8264")]
    [InlineData("Names", "string = \"ActivityPeakArenaSign\"")]
    [InlineData("Events", "string = \"Net_ActivityPeakArenaSign\"")]
    [InlineData("Flags", "boolean = false")]
    [InlineData("Zero", "number = 0")]
    [InlineData("Ratio", "number = -1.25")]
    public async Task VSCodeHoverShowsScalarByOwner(string owner, string expected)
    {
        File.WriteAllText(Path.Combine(root.FullName,"const.lua"),"local prefix='Net_'\nIds={key=8264}\nNames={key='ActivityPeakArenaSign'}\nEvents={key=prefix..'ActivityPeakArenaSign'}\nFlags={key=false}\nZero={key=0}\nRatio={key=-1.25}");
        var init=Init();init.Params["clientInfo"]=new JsonObject{["name"]="Visual Studio Code"};
        var replies=await Send(init,OpenMain("return "+owner+".key"),Message("textDocument/hover",74,new {textDocument=new {uri=MainUri},position=new {line=0,character=owner.Length+9}}));
        Assert.Contains(expected,(string)replies[^1]["result"]["contents"]["value"]);
    }

    [Theory]
    [InlineData("repeated Shape.Inner items = 1;", "Inner")]
    [InlineData("map<string, .demo.Shape.Inner> items = 1;", "Inner")]
    [InlineData("oneof choice { Color color = 1; }", "Color")]
    public async Task ProtoImportedTypesResolveBothWays(string field,string token)
    {
        var dep=Path.Combine(root.FullName,"dep.proto");
        const string types="package demo; message Shape { message Inner {} } enum Color { RED=0; }";
        File.WriteAllText(dep,types);
        File.WriteAllText(Path.Combine(root.FullName,"export.proto"),"import public \"dep.proto\";");
        var uri=new Uri(Path.Combine(root.FullName,"main.proto")).AbsoluteUri;
        var text="package demo; import \"export.proto\"; message M { "+field+" }";
        var open=Message("textDocument/didOpen",null,new {textDocument=new {uri,version=1,languageId="proto",text}});
        var definition=Message("textDocument/definition",201,new {textDocument=new {uri},position=new {line=0,character=text.IndexOf(token,StringComparison.Ordinal)}});
        var references=Message("textDocument/references",202,new {textDocument=new {uri=new Uri(dep).AbsoluteUri},position=new {line=0,character=types.IndexOf(token,StringComparison.Ordinal)},context=new {includeDeclaration=false}});
        var replies=await Send(Init(),open,definition,references);
        Assert.Equal(types.IndexOf(token,StringComparison.Ordinal),(int)replies.Single(x=>(int?)x["id"]==201)["result"]["range"]["start"]["character"]);
        Assert.Contains("main.proto",Assert.Single(replies.Single(x=>(int?)x["id"]==202)["result"].AsArray()).ToJsonString());
    }

    [Fact] public void FixedPaletteCoversLuaAndProto()
    {
        foreach(var name in LspServer.TokenTypes.Append("enumMember"))
            Assert.Matches("^#[A-Fa-f0-9]{6}$",EditorColors.Palette[name]);
    }

    [Theory]
    [InlineData("lua", "function T:f()\nself.x = obj.self\nend", 0)]
    [InlineData("proto", "message T {\nint32 x = 1; int64 y = 2;\n}", 13)]
    public async Task EditorKeywordColors(string languageId, string text, int second)
    {
        var uri = new Uri(Path.Combine(root.FullName, "keywords." + languageId)).AbsoluteUri;
        var open = Message("textDocument/didOpen", null, new { textDocument = new { uri, version = 1, languageId, text } });
        var replies = await Send(Init(), open, Message("textDocument/semanticTokens/full", 210, new { textDocument = new { uri } }));
        var data = replies.Single(x => (int?)x["id"] == 210)["result"]["data"].AsArray().Select(x => (int)x);
        int line = 0, column = 0;
        var kinds = new Dictionary<int, int>();
        foreach (var token in data.Chunk(5))
        {
            line += token[0];
            column = token[0] == 0 ? column + token[1] : token[1];
            if (line == 1) kinds[column] = token[3];
        }
        Assert.Equal(9, kinds[0]);
        Assert.Equal(9, kinds[second]);
        if (languageId == "lua") Assert.NotEqual(9, kinds[13]);
    }

    [Theory]
    [InlineData("\nlocal x = 1", 0, 0)]
    [InlineData("local x = 1\n\nreturn x", 1, 0)]
    [InlineData("local x = 1\nreturn x\n", 1, 8)]
    [InlineData("local x = 1\n", 1, 0)]
    [InlineData("local x = 1\r\n\r\nreturn x", 1, 0)]
    public async Task NavigationAtLineBoundary(string text, int line, int character)
    {
        var uri = new Uri(Path.Combine(root.FullName, "boundary.lua")).AbsoluteUri;
        var open = Message("textDocument/didOpen", null, new { textDocument = new { uri, version = 1, languageId = "lua", text } });
        var args = new { textDocument = new { uri }, position = new { line, character } };
        var replies = await Send(Init(), open, Message("textDocument/hover", 215, args), Message("textDocument/definition", 216, args));
        foreach (var id in new[] { 215, 216 })
        {
            var reply = replies.Single(x => (int?)x["id"] == id);
            Assert.Null(reply["error"]);
            Assert.True(reply.AsObject().ContainsKey("result"));
        }
    }

    [Fact] public async Task DocumentHighlightsStayLocalWhileReferencesCrossFiles()
    {
        var path = Path.Combine(root.FullName, "origin.lua");
        const string text = "GlobalMarker = 1\nprint(GlobalMarker)";
        File.WriteAllText(path, text);
        File.WriteAllText(Path.Combine(root.FullName, "consumer.lua"), "print(GlobalMarker)");
        var uri = new Uri(path).AbsoluteUri;
        var open = Message("textDocument/didOpen", null, new { textDocument = new { uri, version = 1, languageId = "lua", text } });
        var args = new { textDocument = new { uri }, position = new { line = 1, character = 8 }, context = new { includeDeclaration = true } };
        var replies = await Send(Init(), open, Message("textDocument/documentHighlight", 211, args), Message("textDocument/references", 212, args));
        Assert.Equal(2, replies.Single(x => (int?)x["id"] == 211)["result"].AsArray().Count);
        Assert.Contains(replies.Single(x => (int?)x["id"] == 212)["result"].AsArray(), x => x["uri"].ToString().EndsWith("consumer.lua"));
    }

    [Fact] public async Task ProtoColorsSplitMultilineComments()
    {
        var uri=new Uri(Path.Combine(root.FullName,"colors.proto")).AbsoluteUri;
        var open=Message("textDocument/didOpen",null,new {textDocument=new {uri,version=1,languageId="proto",text="/*a\r\nb*/\nmessage Player {}"}});
        var replies=await Send(Init(),open,Message("textDocument/semanticTokens/full",209,new {textDocument=new {uri}}));
        var data=replies.Single(x=>(int?)x["id"]==209)["result"]["data"].AsArray().Select(x=>(int)x).ToArray();
        Assert.Equal(new[]{0,0,3,10,0,1,0,3,10,0,1,0,7,9,0,0,8,6,1,0},data.Take(20));
    }

    [Theory]
    [InlineData("lua", "function T:f()\n  self.x = 1\nend", 4)]
    [InlineData("proto", "message T {\n  int64 x = 1;\n}", 5)]
    public async Task EditorColorRowsAreVersionedAndBounded(string languageId, string text, int length)
    {
        var init = Init();
        init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
        var uri = new Uri(Path.Combine(root.FullName, "colors." + languageId)).AbsoluteUri;
        var open = Message("textDocument/didOpen", null, new { textDocument = new { uri, version = 1, languageId, text } });
        RpcMessage Rows(int id, int version) => Message("luaAnalyzer/colorRows", id, new { uri, version, start = 1, end = 2 });
        var replies = await Send(init, open, Message("luaAnalyzer/colorPalette", 250, new {}), Rows(251, 1), Rows(252, 1), Rows(253, 2));
        JsonNode Result(int id) => replies.Single(x => (int?)x["id"] == id)["result"];
        Assert.Equal(EditorColors.Palette["keyword"], (string)Result(250)["palette"]["keyword"]);
        var palette = Result(250)["palette"];
        Assert.Equal("#C2FDC2", (string)palette["property"]);
        Assert.Equal("#FFFFFF", (string)palette["variable"]);
        Assert.Equal("#2EAAFC", (string)palette["keyword"]);
        Assert.Equal("#E37AFF", (string)palette["macro"]);
        Assert.Equal("#FF0000", (string)palette["operator"]);
        Assert.Equal("#7FFDFD", (string)palette["parameter"]);
        Assert.Equal("#DFDF00", (string)palette["string"]);
        Assert.Equal("#9DC520", (string)palette["enum"]);
        Assert.Equal("#FD7F3F", (string)palette["enumMember"]);
        Assert.Equal("#85C490", (string)palette["interface"]);
        Assert.Equal("#7FFD7F", (string)palette["number"]);
        Assert.Equal("#BEBEBE", (string)palette["comment"]);
        Assert.All(new[] { "class", "namespace", "type" }, key => Assert.Equal("#4DC9B0", (string)palette[key]));
        Assert.All(new[] { "function", "method" }, key => Assert.Equal("#46FF00", (string)palette[key]));
        Assert.Equal("keyword", (string)Result(250)["legend"][9]);
        Assert.Null(replies.Single(x => (int?)x["id"] == 1)["error"]);
        var rows = Result(251)["rows"].AsArray().Select(x => (int)x).Chunk(4).ToArray();
        Assert.Equal(new[] {1, 2, length, 9}, rows.First());
        Assert.All(rows, row => Assert.Equal(1, row[0]));
        Assert.True(JsonNode.DeepEquals(Result(251), Result(252)));
        Assert.Null(Result(253));
        Assert.Null(replies.Single(x => (int?)x["id"] == 253)["error"]);
    }

    [Fact] public async Task EditorOutlineAndHintsSurviveRepeatAndRefreshOnEdit()
    {
        var init = Init();
        init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
        var uri = new Uri(Path.Combine(root.FullName, "outline.lua")).AbsoluteUri;
        var open = Message("textDocument/didOpen", null, new { textDocument = new { uri, version = 1, languageId = "lua", text = "local function first() end\nlocal n = 12" } });
        var edit = Message("textDocument/didChange", null, new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = "local function second() end" } } });
        RpcMessage Query(int id) => Message(id % 2 == 0 ? "textDocument/documentSymbol" : "textDocument/inlayHint", id, new { textDocument = new { uri } });
        var replies = await Send(init, open, Query(240), Query(241), Query(242), Query(243), edit, Query(244), Query(245));
        JsonNode Result(int id) => replies.Single(x => (int?)x["id"] == id)["result"].AsArray();
        Assert.Contains("first", Result(240).ToString());
        Assert.True(JsonNode.DeepEquals(Result(240), Result(242)));
        Assert.True(JsonNode.DeepEquals(Result(241), Result(243)));
        Assert.Contains("second", Result(244).ToString());
        Assert.DoesNotContain("first", Result(244).ToString());
        Assert.Empty(Result(245).AsArray());
    }

    [Fact] public async Task EditorLensKeepsImportedFunctionUses()
    {
        var init = Init();
        init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
        var path = Path.Combine(root.FullName, "provider.lua");
        const string text = "local function apply() end\nreturn apply";
        File.WriteAllText(path, text);
        var uri = new Uri(path).AbsoluteUri;
        var consumer = Path.Combine(root.FullName, "client.lua");
        const string use = "local invoke = require('provider')\ninvoke()";
        File.WriteAllText(consumer, use);
        RpcMessage Open(string file, string content) => Message("textDocument/didOpen", null, new { textDocument = new { uri = new Uri(file).AbsoluteUri, languageId = "lua", version = 1, text = content } });
        var replies = await Send(init, Open(path, text), Open(consumer, use), Message("textDocument/codeLens", 235, new { textDocument = new { uri } }));
        Assert.Contains("client.lua", replies.Single(x => (int?)x["id"] == 235)["result"].ToString());
    }

    [Fact] public async Task WorkspaceDiagnosticCacheTracksEditorChanges()
    {
        var init = Init();
        init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
        var path = Path.Combine(root.FullName, "report.lua");
        File.WriteAllText(path, "local x = 1\nreturn x");
        var uri = new Uri(path).AbsoluteUri;
        var open = Message("textDocument/didOpen", null, new { textDocument = new { uri, version = 1, languageId = "lua", text = File.ReadAllText(path) } });
        var edit = Message("textDocument/didChange", null, new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = "local =" } } });
        RpcMessage Pull(int id) => Message("workspace/diagnostic", id, new { previousResultIds = Array.Empty<object>() });
        var replies = await Send(init, open, Pull(230), Pull(231), edit, Message("textDocument/diagnostic", 232, new { textDocument = new { uri } }), Pull(233));
        JsonNode Report(int id) => replies.Single(x => (int?)x["id"] == id)["result"]["items"].AsArray().Single(x => x["uri"].ToString().EndsWith("report.lua"));
        Assert.True(JsonNode.DeepEquals(Report(230), Report(231)));
        Assert.NotEmpty(Report(233)["items"].AsArray());
        Assert.NotEqual((string)Report(230)["resultId"], (string)Report(233)["resultId"]);
    }

    [Fact] public async Task NavigationAndColorsFollowBufferVersion()
    {
        var init = Init();
        init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
        var uri = new Uri(Path.Combine(root.FullName, "query.lua")).AbsoluteUri;
        var open = Message("textDocument/didOpen", null, new { textDocument = new { uri, version = 1, languageId = "lua", text = "local count = 12\nreturn count" } });
        var edit = Message("textDocument/didChange", null, new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = "local count = false\nreturn count" } } });
        var args = new { textDocument = new { uri } };
        RpcMessage Hover(int id, int character) => Message("textDocument/hover", id, new { textDocument = new { uri }, position = new { line = 1, character } });
        var replies = await Send(init, open, Hover(220, 8), Hover(221, 10), Message("textDocument/semanticTokens/full", 222, args), edit, Hover(223, 10), Message("textDocument/semanticTokens/full", 224, args));
        JsonNode Result(int id) => replies.Single(x => (int?)x["id"] == id)["result"];
        Assert.Contains("12", Result(220).ToString());
        Assert.True(JsonNode.DeepEquals(Result(220), Result(221)));
        Assert.Contains("false", Result(223).ToString());
        Assert.False(JsonNode.DeepEquals(Result(222)["data"], Result(224)["data"]));
    }

    [Fact] public void EditorDetailsAreLimitedToSourceAndDestination()
    {
        var ws = new LuaAnalyzer.Analysis.Workspace([root.FullName]);
        var source = Path.Combine(root.FullName,"caller.lua");
        var target = Path.Combine(root.FullName,"helper.lua");
        var other = Path.Combine(root.FullName,"other.lua");
        File.WriteAllText(source,"local o=require('other')\nreturn require('helper')");
        File.WriteAllText(target,"return require('other')");
        File.WriteAllText(other,"return 42");
        ws.IndexEditorFolders([root.FullName]);
        ws.Analyze();
        var service = new LanguageService(ws);
        Assert.DoesNotContain(ws.Files,f=>f.HasDetails);
        var file = ws.FindFile(source);
        var tree = file.Model.SyntaxTree;
        service.UpdateDocument(source,file.Text);
        Assert.Same(tree,file.Model.SyntaxTree);
        Assert.Same(tree.Root,tree.Root);
        Assert.Single(ws.Files,f=>f.HasDetails);
        var at = file.Text.IndexOf("helper",StringComparison.Ordinal)+1;
        Assert.Equal(ws.FindFile(target).Path,service.GotoDefinition(source,at).FilePath);
        var model = ws.FindFile(target).Model;
        Assert.True(ws.FindFile(target).HasDetails);
        service.Hover(source,at);
        service.UpdateDocument(source,file.Text);
        Assert.Same(file,ws.FindFile(source));
        service.UpdateDocument(source,file.Text+"\n-- edit");
        Assert.Same(model,ws.FindFile(target).Model);
        Assert.False(ws.FindFile(other).HasDetails);
    }

    [Fact] public void EditorWithdrawsOnlyChangedDeclarations()
    {
        var ws = new LuaAnalyzer.Analysis.Workspace([root.FullName]);
        var a = Path.Combine(root.FullName,"a.lua");
        var b = Path.Combine(root.FullName,"b.lua");
        File.WriteAllText(a,"---@class SharedIndex\n---@field one string\nlocal A={}\n---@alias OldName string\n");
        File.WriteAllText(b,"---@class SharedIndex\n---@field two number\nlocal B={}");
        ws.IndexEditorFolders([root.FullName]);
        ws.Analyze();
        var service = new LanguageService(ws);
        Assert.NotNull(ws.Symbols.FindAlias("OldName"));
        Assert.NotNull(ws.Symbols.FindField("SharedIndex","one"));
        service.UpdateDocument(a,"---@class NewIndex\nlocal A={}");
        Assert.Null(ws.Symbols.FindAlias("OldName"));
        Assert.Null(ws.Symbols.FindField("SharedIndex","one"));
        Assert.NotNull(ws.Symbols.FindField("SharedIndex","two"));
        Assert.NotNull(ws.Symbols.FindClass("NewIndex"));
        Assert.False(ws.FindFile(b).HasDetails);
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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlainGlobalTableMethodNavigation(bool separate)
    {
        var ws = new LuaAnalyzer.Analysis.Workspace([root.FullName]);
        var provider = Path.Combine(root.FullName,"coroutine.lua");
        if (separate) File.WriteAllText(Path.Combine(root.FullName,"table.lua"),"Coroutine_cs={}");
        File.WriteAllText(provider,(separate ? "" : "Coroutine_cs={}\n")+"function Coroutine_cs.stop(cor) end\nreturn Coroutine_cs");
        var caller = Path.Combine(root.FullName,"caller.lua");
        const string text = "Coroutine_cs.stop(co)\nlocal Coroutine_cs={}\nCoroutine_cs.stop(co)";
        File.WriteAllText(caller,text);
        ws.IndexEditorFolders([root.FullName]);
        ws.Analyze();
        var service = new LanguageService(ws);
        var at = text.IndexOf("stop",StringComparison.Ordinal)+1;
        var location = service.GotoDefinition(caller,at);
        Assert.Equal(ws.FindFile(provider).Path,location.FilePath);
        Assert.Equal("stop",ws.FindFile(provider).Text.Substring(location.Range.Start,location.Range.Length));
        Assert.Contains("Coroutine_cs.stop(cor)",service.Hover(caller,at).Contents);
        Assert.NotEqual(location.FilePath,service.GotoDefinition(caller,text.LastIndexOf("stop",StringComparison.Ordinal)+1)?.FilePath);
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
    [Fact]
    public async Task VSCodeUsesCompiledSettingsInsteadOfDiskConfig()
    {
        var config = Path.Combine(root.FullName, ".emmyrc.json");
        File.WriteAllText(config, """{"hover":{"enable":false},"workspace":{"ignoreDir":["GameScripts"]}}""");
        var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "GameScripts"));
        File.WriteAllText(Path.Combine(folder.FullName, "Provider.lua"), "return {}");
        var init = Init();
        init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
        var replies = await Send(init, OpenMain("local x = require 'Provider'\nreturn x"),
            Message("workspace/didChangeWatchedFiles", null, new { changes = new[] { new { uri = new Uri(config).AbsoluteUri, type = 2 } } }),
            Message("textDocument/definition", 72, new { textDocument = new { uri = MainUri }, position = new { line = 0, character = 21 } }),
            Message("textDocument/hover", 73, new { textDocument = new { uri = MainUri }, position = new { line = 1, character = 7 } }));
        Assert.Contains("Provider.lua", replies.Single(r => (int?)r["id"] == 72)["result"].ToJsonString());
        Assert.NotNull(replies.Single(r => (int?)r["id"] == 73)["result"]);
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
