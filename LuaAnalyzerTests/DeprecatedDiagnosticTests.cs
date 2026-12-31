using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class DeprecatedDiagnosticTests
{
    [Theory]
    [InlineData("---@deprecated\nlocal function old() end\nold()", "old")]
    [InlineData("---@deprecated\nfunction old() end\nold()", "old")]
    [InlineData("---@deprecated\nlocal old=1\nprint(old)\nlocal old=2\nprint(old)", "old")]
    [InlineData("---@deprecated\nlocal old=1\ndo local old=2;print(old) end\nreturn old", "old")]
    [InlineData("---@deprecated\nlocal old=1\nlocal function f(old) return old end", null)]
    [InlineData("local M={}\n---@deprecated\nfunction M:old() end\nM:old()", "old")]
    [InlineData("local M={}\n---@deprecated\nfunction M.old() end\nlocal N={}\nN.old()", null)]
    [InlineData("---@deprecated\n---@class Old\nlocal T={}\n---@type Old\nlocal a", "Old")]
    [InlineData("---@deprecated\nlocal function old() end", null)]
    [InlineData("local old=1\nreturn old", null)]
    public void OnlyReferences(string code, string expected)
    {
        var model = SemanticModel.Analyze(code, analyzerConfig: new AnalyzerConfig());
        var hits = model.Diagnostics.Where(d => d.Code == "deprecated").ToArray();
        if (expected == null) Assert.Empty(hits);
        else
        {
            var hit = Assert.Single(hits);
            Assert.Equal(expected, code[hit.Range.Start..hit.Range.End]);
            Assert.Equal("deprecated", hit.Message);
        }
        Assert.DoesNotContain(SemanticModel.Analyze(code).Diagnostics, d => d.Code == "deprecated");
    }

    [Fact]
    public void KeepsMessage()
    {
        var model = SemanticModel.Analyze("---@deprecated use newApi instead\nlocal old=1\nreturn old", analyzerConfig: new AnalyzerConfig());
        Assert.Equal("use newApi instead", Assert.Single(model.Diagnostics, d => d.Code == "deprecated").Message);
    }
}
