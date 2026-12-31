using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class DiagnosticDirectiveTests
{
    const string Code = "unnecessary-assert";
    [Theory]
    [InlineData("---@diagnostic disable-next-line: unnecessary-assert\nassert(true)\nassert(false)",1)]
    [InlineData("---@diagnostic disable-next-line: unnecessary-assert\r\nassert(true)\r\nassert(false)",1)]
    [InlineData("---@diagnostic disable-next-line: unnecessary-assert\n\nassert(true)",1)]
    [InlineData("assert(true) ---@diagnostic disable-line: unnecessary-assert\nassert(false)",1)]
    [InlineData("assert(true) ---@diagnostic disable-line",0)]
    [InlineData("---@diagnostic disable-next-line\nassert(true) assert(false)",0)]
    [InlineData("---@diagnostic disable: unnecessary-assert\nassert(true)",0)]
    [InlineData("assert(true)\n---@diagnostic disable: unnecessary-assert\nassert(false)",0)]
    [InlineData("---@diagnostic disable: unknown-code\nassert(true)",1)]
    [InlineData("---@diagnostic disable: unused, unnecessary-assert\nassert(true)",0)]
    [InlineData("---@diagnostic invalid: unnecessary-assert\nassert(true)",1)]
    [InlineData("local s='---@diagnostic disable: unnecessary-assert'\nassert(true)",1)]
    [InlineData("---@diagnostic disable\nassert(true)",0)]
    [InlineData("---@diagnostic disable: unnecessary-assert\n---@diagnostic enable: unnecessary-assert\nassert(true)",1)]
    [InlineData("local function f()\n---@diagnostic disable: unnecessary-assert\nassert(true)\nend\nassert(false)",1)]
    [InlineData("if flag then\n---@diagnostic disable\nassert(true)\nelse\nassert(false)\nend",1)]
    [InlineData("---@diagnostic disable-next-line: unnecessary-assert\n---@type boolean\nlocal x=assert(true)\nassert(false)",1)]
    [InlineData("assert(true)\n---@diagnostic disable-next-line: unnecessary-assert",1)]
    [InlineData("assert(true)\nlocal f=function()\n---@diagnostic disable\nassert(true)\nend\nassert(false)",2)]
    [InlineData("local function f()\nlocal function g()\n---@diagnostic disable: unnecessary-assert\nassert(true)\nend\nassert(false)\nend\nassert(true)",2)]
    [InlineData("---@diagnostic enable: unnecessary-assert\nlocal function f()\n---@diagnostic disable: unnecessary-assert\nassert(true)\nend\nassert(false)",1)]
    [InlineData("local function f()\nassert(true)\n---@diagnostic disable: unnecessary-assert\nend\nassert(false)",1)]
    [InlineData("---@diagnostic disable:\nassert(true)",1)]
    public void Scope(string src,int count) => Assert.Equal(count,SemanticModel.Analyze(src).Diagnostics.Count(d=>d.Code==Code));

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void GroupedDirectiveSuppressesOnlyTheFollowingLine(string newline)
    {
        var source = string.Join(newline, "---@diagnostic disable-next-line: unnecessary-assert",
            "---@type boolean", "local x=assert(true)", "assert(false)");
        var issue = Assert.Single(SemanticModel.Analyze(source).Diagnostics, d => d.Code == Code);
        Assert.InRange(issue.Range.Start, source.LastIndexOf("assert(false)", StringComparison.Ordinal), source.Length - 1);
    }

    [Fact]
    public void FileEnableDoesNotLeak()
    {
        var ws=new Workspace(["/proj"]);
        var source="---@diagnostic enable: unnecessary-if\nif true then end";
        var a=ws.AddFile("/proj/a.lua",source);
        var b=ws.AddFile("/proj/b.lua","if true then end");
        ws.Analyze();
        Assert.Single(a.Model.Diagnostics,d=>d.Code=="unnecessary-if");
        Assert.DoesNotContain(b.Model.Diagnostics,d=>d.Code=="unnecessary-if");
        Assert.Single(ws.Diagnostics,d=>d.Code=="unnecessary-if");
        var service=new LanguageService(ws);
        Assert.Single(service.DiagnosticsInText(source,a.Path),d=>d.Code=="unnecessary-if");
        Assert.DoesNotContain(service.DiagnosticsInText(b.Text,a.Path),d=>d.Code=="unnecessary-if");
        Assert.False(AnalyzerConfig.Default.IsDiagnosticEnabled("unnecessary-if"));
    }

    [Fact]
    public void SelectiveSuppressionAndRanges()
    {
        const string src="---@diagnostic disable-next-line: unnecessary-assert\nlocal x=assert(true)\nassert(false)";
        var m=SemanticModel.Analyze(src,analyzerConfig:new AnalyzerConfig());
        Assert.Contains(m.Diagnostics,d=>d.Code=="unused");
        var range = Assert.Single(m.Diagnostics, d => d.Code == Code).Range;
        Assert.Equal(src.IndexOf("assert(false)", StringComparison.Ordinal), range.Start);
        Assert.Equal("assert(false)".Length, range.Length);
    }

    [Fact]
    public void SyntaxFilterDoesNotChangeParseTree()
    {
        var m=SemanticModel.Analyze("---@diagnostic disable: syntax-error\nlocal = 1");
        Assert.NotEmpty(m.SyntaxTree.Errors);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code=="syntax-error");
    }
}
