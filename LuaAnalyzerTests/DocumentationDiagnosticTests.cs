using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class DocumentationDiagnosticTests
{
    [Theory]
    [InlineData("---@param typo number\nlocal function f(x) end", "undefined-doc-param", 1)]
    [InlineData("---@param x number\nlocal function f(x) end", "undefined-doc-param", 0)]
    [InlineData("---@param inner string\nfunction f() local function g(inner) end end", "undefined-doc-param", 1)]
    [InlineData("---@mytag test", "unknown-doc-tag", 1)]
    [InlineData("---@type number\nlocal x", "unknown-doc-tag", 0)]
    [InlineData("---@readonly\nlocal x=1\nx=2", "read-only", 1)]
    [InlineData("---@readonly\nlocal x=1\ndo local x=2; x=3 end", "read-only", 0)]
    [InlineData("---@readonly\nlocal x={}\nx.a=1", "read-only", 1)]
    [InlineData("---@readonly\nlocal x={}\ndo local x={} x.a=1 end", "read-only", 0)]
    [InlineData("local m={}\n---@readonly\nm.v=1\nm.v=2", "read-only", 1)]
    [InlineData("---@class A\n---@class A", "duplicate-type", 2)]
    [InlineData("---@alias A number\n---@alias A string", "duplicate-type", 2)]
    [InlineData("---@class (partial) A\n---@class (partial) A", "duplicate-type", 0)]
    [InlineData("---@class (partial) A\n---@class A", "duplicate-type", 2)]
    [InlineData("local x=1\n---@cast x string", "cast-type-mismatch", 1)]
    [InlineData("local x=1\n---@cast x number", "cast-type-mismatch", 0)]
    [InlineData("local x=1\n---@cast x +string", "cast-type-mismatch", 0)]
    [InlineData("---@type string|number\nlocal x\n---@cast x string", "cast-type-mismatch", 0)]
    public void Check(string code, string rule, int expected)
    {
        var model = SemanticModel.Analyze(code, analyzerConfig: new AnalyzerConfig());
        Assert.True(model.Diagnostics.Count(d => d.Code == rule) == expected, model.SyntaxTree.Root.ToString());
        var muted = SemanticModel.Analyze(code, analyzerConfig: new AnalyzerConfig { DisabledDiagnostics = new HashSet<string> { rule } });
        Assert.DoesNotContain(muted.Diagnostics, d => d.Code == rule);
    }

    [Fact]
    public void CustomTags()
    {
        var model = SemanticModel.Analyze("---@mytag description\n---@typo test", analyzerConfig: new AnalyzerConfig { KnownTags = new HashSet<string> { "mytag" } });
        Assert.Contains("typo", Assert.Single(model.Diagnostics, d => d.Code == "unknown-doc-tag").Message);
    }
}
