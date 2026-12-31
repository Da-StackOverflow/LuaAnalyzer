using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class SignatureDocumentationTests
{
    [Theory]
    [InlineData("function f() end", 1, 0)]
    [InlineData("local function f() end", 0, 0)]
    [InlineData("local function f(x) end", 0, 1)]
    [InlineData("---@param x number\nfunction f(x,y) return x end", 2, 0)]
    [InlineData("---@param x number\nlocal function f(x,_) end", 0, 0)]
    [InlineData("---@param x number\nfunction T:f(x,y) end", 0, 1)]
    [InlineData("---@return number\nlocal function f() return 1,2 end", 0, 1)]
    [InlineData("---@return number,string\nlocal function f() return 1,'x' end", 0, 0)]
    [InlineData("---@param x number\nlocal function f(x) local function g() return 1 end end", 0, 0)]
    [InlineData("---@return number,string\nlocal function g() return 1,'x' end\n---@return number\nlocal function f() return g() end", 0, 1)]
    [InlineData("local f = function(x) end", 0, 1)]
    public void Check(string source, int global, int local)
    {
        var diagnostics = SemanticModel.Analyze(source, analyzerConfig: new AnalyzerConfig()).Diagnostics;
        Assert.Equal(global, diagnostics.Count(d => d.Code == "missing-global-doc"));
        Assert.Equal(local, diagnostics.Count(d => d.Code == "incomplete-signature-doc"));
        var config = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string> { "missing-global-doc", "incomplete-signature-doc" } };
        Assert.DoesNotContain(SemanticModel.Analyze(source, analyzerConfig: config).Diagnostics,
            d => d.Code is "missing-global-doc" or "incomplete-signature-doc");
    }
}
