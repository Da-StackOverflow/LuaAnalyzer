using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using Xunit;

namespace LuaAnalyzer.Tests;

public class DeliveryContracts
{
    private static readonly string Root=Path.GetFullPath("delivery-tests");
    private static readonly string FileA=Path.Combine(Root,"a.lua");

    [Fact] public void ReloadWorkspaceFilesSkipsReindexWhenBootstrappingWorkspace()
    {
        var ws=new Workspace([Root]);
        Assert.Empty(ws.ReloadWorkspaceFiles([(FileA,"return true\n")],[]));
        Assert.Equal(0,ws.ReindexCount);
        var file=ws.FindFile(FileA);
        Assert.NotNull(file);
        Assert.Same(file,ws.FileById(file.FileId));
    }

    [Fact] public void ReloadWorkspaceFilesReindexesExistingWorkspaceFiles()
    {
        var ws=new Workspace([Root]);
        var id=ws.AddFile(FileA,"return true\n").FileId;
        ws.ReloadWorkspaceFiles([(FileA,"return false\n")],[]);
        Assert.Equal(1,ws.ReindexCount);
        Assert.Equal("return false\n",ws.FileById(id).Text);
    }

    [Fact] public void OpenContentWinsAndStaleModuleDisappears()
    {
        var ws=new Workspace([Root]);
        var stale=ws.AddFile(Path.Combine(Root,"old.lua"),"return 1");
        ws.Analyze();
        var removed=ws.ReloadWorkspaceFiles([(FileA,"return 1")],[(new Uri(FileA),"return 2")]);
        Assert.Equal(stale.Uri,Assert.Single(removed));
        Assert.Null(ws.FindModule("old"));
        Assert.Equal("return 2",ws.FindFile(FileA).Text);
    }

    // test_lib/mod.rs: test_basic
    [Fact] public void NamedClassReference()
    {
        var ws=new Workspace([Root]);
        ws.AddFile(FileA,"---@class a\n");
        var use=ws.AddFile(Path.Combine(Root,"use.lua"),"---@type a\nlocal x\n");
        ws.Analyze();
        Assert.Equal("a",ws.Symbols.FindClass("a").Name);
        var reference=use.Model.FindSymbol("x").Type;
        Assert.Equal("a",reference.HumanizeType());
        Assert.Same(ws.Symbols.FindClass("a"),ws.Symbols.FindClass(reference.HumanizeType()));
    }

    [Theory,InlineData("Lua5.1"),InlineData("Lua 5.1")]
    public void EmmyrcRuntime(string version) => Assert.Equal(LuaLanguageLevel.Lua51,
        ProjectConfig.Parse($$"""{"runtime":{"version":"{{version}}"} }""").RuntimeVersion);

    // config/flatten_config/test.rs: test_parse
    [Fact] public void FlattenConfigParse()
    {
        var input=JsonNode.Parse("""{"config":{"runtime":{"version":"Lua 5.1"},"completion":{"enable":true},"diagnostics.enable":true}}""").AsObject();
        var result=ProjectConfig.Expand(input);
        Assert.Equal("""{"config":{"completion":{"enable":true},"diagnostics":{"enable":true},"runtime":{"version":"Lua 5.1"}}}""",result.ToJsonString());
        Assert.True(input["config"]["diagnostics.enable"].GetValue<bool>());
    }

    [Theory,InlineData("+1"),InlineData(" and 1")]
    public void LongOperatorChain(string suffix)
    {
        var text="local x=1"+string.Concat(Enumerable.Repeat(suffix,5000));
        var model=SemanticModel.Analyze(text);
        Assert.Equal(text,model.SyntaxTree.Root.GetText());
        Assert.Equal("integer",model.FindSymbol("x").Type.HumanizeType());
    }

    [Theory,InlineData("local function f() return f end\nlocal x=f","()"),InlineData("local a={}\nlocal x=a",".a")]
    public void LongSuffixChain(string prefix,string suffix)
    {
        var text=prefix+string.Concat(Enumerable.Repeat(suffix,5000));
        var model=SemanticModel.Analyze(text);
        Assert.Equal(text,model.SyntaxTree.Root.GetText());
        Assert.NotNull(model.FindSymbol("x"));
        Assert.DoesNotContain(model.Diagnostics,d=>d.Code=="syntax-error");
    }

    [Fact] public void DeepSyntaxRecoversWithoutLosingText()
    {
        var text="local x="+new string('(',30000)+"1"+new string(')',30000);
        var tree=LuaParser.Parse(text);
        Assert.Contains(tree.Errors,e=>e.Kind==LuaParseErrorKind.SyntaxError);
        Assert.Equal(text,tree.Root.GetText());
    }
}
