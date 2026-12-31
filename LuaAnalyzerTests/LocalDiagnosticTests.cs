using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class LocalDiagnosticTests
{
    [Theory]
    [InlineData("local x=function() return x end", "undefined-global", 1)]
    [InlineData("local function x() return x end", "undefined-global", 0)]
    [InlineData("local x=1;local x=function() return x end", "undefined-global", 0)]
    [InlineData("repeat local x=1 until (function() return x end)()", "undefined-global", 0)]
    [InlineData("local a=b;local b=42", "undefined-global", 1)]
    [InlineData("local x=1", "unused", 1)]
    [InlineData("local _x=1; global=1", "unused", 0)]
    [InlineData("local function f(a,b,...) return b end", "unused", 2)]
    [InlineData("local x=1; return function() return x end", "unused", 0)]
    [InlineData("local x=1; do local x=2;print(x) end", "unused", 1)]
    [InlineData("local x=1;local x=x;return x", "unused", 0)]
    [InlineData("local x=1;x=2", "unused", 0)]
    [InlineData("function M:f() end", "unused", 1)]
    [InlineData("function M:f() return self end", "unused", 0)]
    [InlineData("local x=1;local x=2", "redefined-local", 1)]
    [InlineData("do local x=1 end do local x=2 end", "redefined-local", 0)]
    [InlineData("local x=1;do local x=2 end", "redefined-local", 1)]
    [InlineData("local _x=1;local _x=2", "redefined-local", 0)]
    [InlineData("local f=function(f) return f end", "redefined-local", 0)]
    [InlineData("local x <const> = 1; x=2", "local-const-reassign", 1)]
    [InlineData("local x <const> = {}; x.a=2", "local-const-reassign", 0)]
    [InlineData("local x <const> = 1; do local x=2;x=3 end", "local-const-reassign", 0)]
    [InlineData("local x <const> = 1; return function() x=3 end", "local-const-reassign", 1)]
    [InlineData("for i=1,3 do i=3 end", "iter-variable-reassign", 1)]
    [InlineData("for k,v in pairs(t) do v=3 end", "iter-variable-reassign", 1)]
    public void Check(string code, string rule, int count)
    {
        var model = SemanticModel.Analyze(code, analyzerConfig: new AnalyzerConfig());
        Assert.True(model.Diagnostics.Count(d => d.Code == rule) == count, model.SyntaxTree.Root.ToString());
        var muted = SemanticModel.Analyze(code, analyzerConfig: new AnalyzerConfig { DisabledDiagnostics = new HashSet<string> { rule } });
        Assert.DoesNotContain(muted.Diagnostics, d => d.Code == rule);
    }
}
