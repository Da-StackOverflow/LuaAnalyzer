using LuaAnalyzer.Analysis;
using Xunit;

namespace LuaAnalyzer.Tests;

public class StructuralDiagnosticTests
{
    [Fact]
    public void OnlyFinalCallExpandsReturns()
    {
        var model = SemanticModel.Analyze("---@return integer, string\n---@return boolean\nlocal function f() return 1,'x',true end\nlocal a,b,c,d=f(),f()\nlocal e,g=(f())");
        Assert.Equal(new[] { "integer", "integer", "string", "boolean", "integer", "nil" },
            new[] { "a", "b", "c", "d", "e", "g" }.Select(n => model.FindSymbol(n).Type.DisplayName));
    }

    [Theory]
    [InlineData("local a,b,c=1", "unbalanced-assignments", 2)]
    [InlineData("a,b=1", "unbalanced-assignments", 1)]
    [InlineData("local a,b=f()", "unbalanced-assignments", 0)]
    [InlineData("local a,b=...", "unbalanced-assignments", 0)]
    [InlineData("local a,b", "unbalanced-assignments", 0)]
    [InlineData("local a,b=(f())", "unbalanced-assignments", 1)]
    [InlineData("local t={x=1,['x']=2}", "duplicate-index", 2)]
    [InlineData("local t={[1]=1,[1]=2}", "duplicate-index", 2)]
    [InlineData("local t={x=1,y={x=2},[1]=3,['1']=4}", "duplicate-index", 0)]
    [InlineData("local t={x=1,x=2}", "duplicate-index", 2)]
    [InlineData("require('a'); require('a')", "duplicate-require", 1)]
    [InlineData("require('a'); do require('a') end", "duplicate-require", 1)]
    [InlineData("do require('a') end do require('a') end", "duplicate-require", 0)]
    [InlineData("local a=require('a').a;local b=require('a').b", "duplicate-require", 0)]
    [InlineData("local a=1; a()", "call-non-callable", 1)]
    [InlineData("local a=function() end; a(); unknown()", "call-non-callable", 0)]
    [InlineData("---@class P\n---@field x number\n---@field x string", "duplicate-doc-field", 2)]
    [InlineData("---@class P\n---@field x number\n---@field y string", "duplicate-doc-field", 0)]
    [InlineData("---@class P\n---@field x number\nlocal P={}\n---@type P\nlocal a={}", "missing-fields", 1)]
    [InlineData("---@class P\n---@field x number\n---@field y? string\nlocal P={}\n---@type P\nlocal a={x=1}", "missing-fields", 0)]
    public void CheckRule(string source, string code, int count)
    {
        var enabled = SemanticModel.Analyze(source, analyzerConfig: new AnalyzerConfig());
        var hits = enabled.Diagnostics.Where(d => d.Code == code).ToArray();
        Assert.True(hits.Length == count, $"{code}: expected {count}, got {hits.Length}\n{enabled.SyntaxTree.Root}");
        var disabled = SemanticModel.Analyze(source, analyzerConfig: new AnalyzerConfig { DisabledDiagnostics = new HashSet<string> { code } });
        Assert.DoesNotContain(disabled.Diagnostics, d => d.Code == code);
    }
}
