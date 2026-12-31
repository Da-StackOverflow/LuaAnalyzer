using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;

public class DebugPackageTests
{
    [Theory]
    [InlineData(LuaLanguageLevel.Lua51, true, false, true)]
    [InlineData(LuaLanguageLevel.LuaJit, true, true, false)]
    [InlineData(LuaLanguageLevel.LuaJit2, true, true, false)]
    [InlineData(LuaLanguageLevel.LuaJit3, true, true, false)]
    [InlineData(LuaLanguageLevel.Lua52, false, true, false)]
    [InlineData(LuaLanguageLevel.Lua55, false, true, false)]
    public void Completion(LuaLanguageLevel version, bool legacy, bool modern, bool only51)
    {
        var service = new LanguageService(new Workspace(analyzerConfig: new AnalyzerConfig { RuntimeVersion = version }));
        var p = service.CompleteInText("package.", 8).Select(x => x.Label).ToHashSet();
        var d = service.CompleteInText("debug.", 6).Select(x => x.Label).ToHashSet();
        Assert.Equal(legacy, p.Contains("loaders"));
        Assert.Equal(legacy, p.Contains("seeall"));
        Assert.Equal(!legacy, p.Contains("searchers"));
        Assert.Equal(modern, p.Contains("searchpath"));
        Assert.Equal(modern, d.Contains("upvaluejoin"));
        Assert.Equal(only51, d.Contains("getfenv"));
        Assert.Equal(legacy, d.Contains("setfenv"));
    }

    [Theory]
    [InlineData("local r=package.config", "string")]
    [InlineData("local r=package.loadlib('a','b')", "function?")]
    [InlineData("local f,r=package.loadlib('a','b')", "string?")]
    [InlineData("local r=package.searchpath('a')", "string?")]
    [InlineData("local x,r=package.searchpath('a','?')", "string?")]
    [InlineData("local package={config=42}; local r=package.config", "integer")]
    [InlineData("local r=debug.getregistry()", "table")]
    [InlineData("local f,m,r=debug.gethook()", "integer")]
    [InlineData("local r=debug.setlocal(1,2,true)", "string?")]
    [InlineData("local r=debug.getlocal(1,2)", "string?")]
    [InlineData("local r=debug.traceback('msg',2)", "string")]
    [InlineData("local t=coroutine.create(function() end); local r=debug.traceback(t,'msg',2)", "string")]
    [InlineData("local r=debug.setmetatable(42,nil)", "integer")]
    public void Result(string src, string expected)
    {
        var m = SemanticModel.Analyze(src, analyzerConfig: new AnalyzerConfig());
        Assert.Equal(expected, m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics, d => d.Code is "undefined-global" or "redundant-parameter" or "missing-parameter" or "param-type-mismatch");
    }
}
