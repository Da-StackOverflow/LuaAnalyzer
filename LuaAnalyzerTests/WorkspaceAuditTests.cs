using LuaAnalyzer.Analysis;
using System.Text.Json.Nodes;
using YamlDotNet.RepresentationModel;
namespace LuaAnalyzer.Tests;

public partial class RequestPumpTests
{
    [Theory]
    [InlineData("plaintext","random")]
    [InlineData("markdown","random")]
    [InlineData("plaintext","acos")]
    [InlineData("markdown","acos")]
    public async Task LocalizedBuiltinCompletion(string format,string label)
    {
        var init=Init();
        init.Params["locale"]="zh-CN";
        init.Params["capabilities"]["textDocument"]=System.Text.Json.JsonSerializer.SerializeToNode(new {
            completion=new {completionItem=new {documentationFormat=new[]{format}}}});
        var text="math."+label[..2];
        var replies=await Send(init,OpenMain(text),Message("completionItem/resolve",2,new {label,data=new {uri=MainUri,offset=text.Length}}));
        var docs=replies[^1]["result"]["documentation"];
        Assert.Equal(format,(string)docs["kind"]);
        var value=(string)docs["value"];
        if(label=="acos") { Assert.Contains("反余弦",value);return; }
        Assert.Equal(format=="markdown"?5:3,value.Split('\n').Length);
        Assert.Equal(3,value.Split('\n').Count(line=>line.StartsWith("random: ",StringComparison.Ordinal)));
        if(format=="markdown") Assert.EndsWith("\n```",value);
    }

    [Theory]
    [InlineData("codeLens","codeLens")]
    [InlineData("documentColor","documentColor")]
    [InlineData("inlineValues","inlineValue")]
    [InlineData("references","references")]
    [InlineData("hover","hover")]
    [InlineData("semanticTokens","semanticTokens/full")]
    [InlineData("semanticTokens","semanticTokens/full/delta")]
    [InlineData("semanticTokens","semanticTokens/range")]
    public async Task DisabledEditorRequests(string section,string method)
    {
        var settings=new JsonObject { [section+".enable"]=false };
        var r=await Send(Init(),Message("workspace/didChangeConfiguration",null,new {settings}),OpenMain("local a='#ffffff'\nprint(a)"),Message("textDocument/"+method,2,new {textDocument=new {uri=MainUri},position=new {line=0,character=6}}));
        Assert.Null(r[^1]["error"]);var result=r[^1]["result"];
        if(section=="hover") Assert.Null(result);
        else Assert.Empty((section=="semanticTokens"?result["data"]:result).AsArray());
    }

    [Theory]
    [InlineData("Player")]
    [InlineData("Player#score")]
    [InlineData("Player.score")]
    public async Task JavadocMemberLinks(string name)
    {
        var text="---@class Player\n---@field score integer\nlocal p={}\n--- See {@link "+name+"} here\nlocal a=1";
        var r=await Send(Init(),OpenMain(text),Message("textDocument/documentLink",2,new {textDocument=new {uri=MainUri}}));
        var link=Assert.Single(r[^1]["result"].AsArray());Assert.EndsWith(name=="Player"?"#L1":"#L2",(string)link["target"]);
    }
}

public sealed class WorkspaceAuditTests : IDisposable
{
    readonly string root=Directory.CreateTempSubdirectory("AuditLua-").FullName;
    public void Dispose()=>Directory.Delete(root,true);
    [Theory]
    [InlineData("a\nb\n","x\na\nb\n","@@ -0,0 +1 @@")]
    [InlineData("a\nb\n","b\n","@@ -1 +0,0 @@")]
    [InlineData("a\nb\n","a\nx\nb\n","@@ -1,0 +2 @@")]
    [InlineData("a\n","a","\\ No newline at end of file")]
    [InlineData("a\n","b\n","@@ -1 +1 @@")]
    public void UnifiedHunks(string before,string after,string expected)
    {
        var patch=UnifiedDiff.Render("lib/test.lua",before,after,0);
        Assert.StartsWith("diff --git a/lib/test.lua b/lib/test.lua\nindex ",patch);Assert.Contains(expected,patch);
        Assert.Contains("--- a/lib/test.lua\n+++ b/lib/test.lua",patch);
    }
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void UpstreamDiffStyle(bool color,bool inline)
    {
        var patch=UnifiedDiff.Render(null,"local x=1\n","local x = 1\n",3,color,inline);
        Assert.DoesNotContain("index ",patch);Assert.DoesNotContain("[-",patch);Assert.DoesNotContain("{+",patch);
        Assert.Equal(color,patch.Contains("\u001b["));Assert.Equal(inline,patch.Contains("1;4;91"));Assert.Equal(inline,patch.Contains("1;4;92"));
        if(!color){Assert.Contains("-local x=1\n",patch);Assert.Contains("+local x = 1\n",patch);}
    }
    [Fact]
    public void UnifiedNormalizesCrLf()=>Assert.Empty(UnifiedDiff.Render(null,"x\r\n","x\n"));
    [Fact]
    public void UnifiedCli()
    {
        var output=new StringWriter();Assert.Equal(1,FormatterCommand.Run(["--format","--check","--unified","--color=never"],new StringReader("a=1\nb = 2\n"),output,TextWriter.Null));
        Assert.StartsWith("---\n+++\n@@",output.ToString());Assert.Contains(" b = 2\n",output.ToString());
    }
    string PathOf(string file)=>Path.Combine(root,file);
    [Theory]
    [InlineData("math.abs","zh-CN","绝对值")]
    [InlineData("math.abs","en","maximum value")]
    [InlineData("math.acos","zh_CN","反余弦")]
    [InlineData("string.byte","zh","内部数值码")]
    [InlineData("assert","zh-CN","为假")]
    [InlineData("assert","en-US","Calls error")]
    public void StandardNotes(string key,string locale,string fragment)=>Assert.Contains(fragment,StandardDocumentation.Builtin.Lookup(key,locale));

    [Theory]
    [InlineData("std/",".lua",20)]
    [InlineData("std_i18n/","meta.yaml",20)]
    [InlineData("std_i18n/","zh_CN.yaml",20)]
    [InlineData("template/",".tl",8)]
    public void IndependentResources(string prefix,string suffix,int count)
    {
        var resources=typeof(Workspace).Assembly.GetManifestResourceNames().Select(n=>n.Replace('\\','/'));
        Assert.Equal(count,resources.Count(n=>n.StartsWith("Upstream/"+prefix,StringComparison.Ordinal) && n.EndsWith(suffix,StringComparison.Ordinal)));
    }
    [Theory]
    [InlineData("hover","enable")]
    [InlineData("strict","arrayIndex")]
    [InlineData("references","shortStringSearch")]
    [InlineData("runtime","frameworkVersions")]
    [InlineData("workspace","preloadFileSize")]
    [InlineData("resource","paths")]
    [InlineData("format","externalTool")]
    [InlineData("semanticTokens","enable")]
    public void SchemaSections(string section,string field)
    {
        var schema=JsonNode.Parse(MaintenanceCommand.ConfigurationSchema());
        Assert.NotNull(schema["$defs"]);var props=schema["properties"];
        Assert.NotNull(props[section]["properties"][field]);Assert.Equal($"#/properties/{section}/properties/{field}",(string)props[section+"."+field]["$ref"]);
    }
    [Theory]
    [InlineData("@using First","integer")]
    [InlineData("@using Second","string")]
    [InlineData("@namespace First","integer")]
    [InlineData("@namespace Second","string")]
    public void NamespacesAreFileScoped(string directive,string expected)
    {
        var ws=new Workspace([root]);
        ws.AddFile(PathOf("first.lua"),"---@namespace First\n---@class Item\n---@field value integer\nlocal a={}");
        ws.AddFile(PathOf("second.lua"),"---@namespace Second\n---@class Item\n---@field value string\nlocal b={}");
        ws.AddFile(PathOf("use.lua"),"---"+directive+"\n---@type Item\nlocal it\nlocal result=it.value");ws.Analyze();
        Assert.Null(ws.Symbols.FindClass("Item"));Assert.NotNull(ws.Symbols.FindClass("First.Item"));Assert.NotNull(ws.Symbols.FindClass("Second.Item"));
        Assert.Equal(expected,ws.FindFile(PathOf("use.lua")).Model.FindSymbol("result").Type.DisplayName);
    }
    [Fact]
    public void ApiNamespaceMetadata()
    {
        var m=SemanticModel.Analyze("---@namespace Audio\n---@using Core\n---@using More\nreturn {}");
        var module=JsonNode.Parse(ApiDocumentation.Json([("test",m)]))["modules"][0];
        Assert.Equal("Audio",(string)module["namespace"]);Assert.Equal(new[]{"Core","More"},module["using"].AsArray().Select(n=>n.ToString()).ToArray());
    }
    [Theory]
    [InlineData("math.abs")]
    [InlineData("print")]
    public void LibraryIsolation(string expression)
    {
        var config=ProjectConfig.Parse("{}");var code="local result="+expression;
        Assert.IsType<FunctionType>(SemanticModel.Analyze(code,analyzerConfig:config).FindSymbol("result").Type);
        Assert.IsNotType<FunctionType>(SemanticModel.Analyze(code,analyzerConfig:config.WithStandardLibrary(false)).FindSymbol("result").Type);
        Assert.True(config.LoadStandardLibrary);
    }
    [Theory]
    [InlineData("pcall(pcall,f)")]
    [InlineData("pcall(xpcall,f,tostring)")]
    [InlineData("xpcall(pcall,tostring,f)")]
    public void NestedProtectedCalls(string expression)
    {
        var m=SemanticModel.Analyze("---@return integer\nlocal function f() return 1 end\nlocal ok,status,payload="+expression,analyzerConfig:new AnalyzerConfig());
        var status=m.FindSymbol("status").Type.DisplayName;var payload=m.FindSymbol("payload").Type.DisplayName;
        Assert.Contains("true",status);Assert.Contains("false",status);Assert.Contains("string",status);
        Assert.Contains("integer",payload);Assert.Contains("string",payload);Assert.True(payload.Contains('?') || payload.Contains("nil"));
    }
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public void MarkdownTree(bool overlay,bool custom)
    {
        var input=PathOf("api.lua");File.WriteAllText(input,"---@class Example\n---@field id integer\nlocal x={}\nreturn {value=1}");
        var target=PathOf("site");var args=new List<string>{"--docs","--site",input,"-o",target,"--site-name=API: sample"};
        if(overlay){Directory.CreateDirectory(PathOf("mix/docs"));File.WriteAllText(PathOf("mix/docs/index.md"),"intro");args.AddRange(["--mixin",PathOf("mix")]);}
        if(custom){Directory.CreateDirectory(PathOf("tpl"));File.WriteAllText(PathOf("tpl/lua_type_template.tl"),"{{ doc.name }}:{% for field in doc.fields %}{{ field.name }}{% endfor %}");args.AddRange(["--override-template",PathOf("tpl")]);}
        var err=new StringWriter();Assert.True(DocumentationCommand.Run(args.ToArray(),TextWriter.Null,err)==0,err.ToString());
        var yaml=new YamlStream();yaml.Load(new StringReader(File.ReadAllText(PathOf("site/mkdocs.yml"))));Assert.Equal("API: sample",yaml.Documents[0].RootNode["site_name"].ToString());
        var index=File.ReadAllText(PathOf("site/docs/index.md"));if(overlay) Assert.Equal("intro",index);else Assert.Contains("types/Example.md",index);
        Assert.Contains(custom?"Example:id":"# class Example",File.ReadAllText(PathOf("site/docs/types/Example.md")));
        Assert.Equal(2,DocumentationCommand.Run(args.ToArray(),TextWriter.Null,err));
    }
}
