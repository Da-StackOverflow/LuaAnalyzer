using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class JitLibraryTests
{
    [Theory]
    [InlineData("local r=jit.version", "string")]
    [InlineData("local r=jit.version_num", "number")]
    [InlineData("jit.on(); jit.off(true); jit.flush(1); jit.opt.start('hotloop=1'); local r=jit.status()", "boolean")]
    [InlineData("local u=require('jit.util'); local r=u.ircalladdr(1)", "integer?")]
    [InlineData("local u=require('jit.util'); local r=u.traceexitstub(1)", "integer")]
    [InlineData("local u=require('jit.util'); local a,r=u.funcbc(function() end,0)", "integer?")]
    [InlineData("local u=require('jit.util'); local r=u.funcuvname(function() end,0)", "string?")]
    [InlineData("local p=require('jit.profile'); p.stop(); local r=p.dumpstack('f',5)", "string")]
    [InlineData("local b=require('bit'); local r=b.tohex(4)", "string")]
    [InlineData("local jit={version=1}; local r=jit.version", "integer")]
    public void Result(string code, string expected)
    {
        var ws = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig { RuntimeVersion = LuaLanguageLevel.LuaJit });
        var file = ws.AddFile("/proj/main.lua", code);
        ws.Analyze();
        Assert.Equal(expected, file.Model.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(file.Model.Diagnostics, d => d.Code is "unresolved-require" or "undefined-global" or "missing-parameter" or "param-type-mismatch" or "redundant-parameter");
    }
    [Theory]
    [InlineData(LuaLanguageLevel.LuaJit2,true)]
    [InlineData(LuaLanguageLevel.LuaJit3,true)]
    [InlineData(LuaLanguageLevel.Lua51,false)]
    [InlineData(LuaLanguageLevel.Lua54,false)]
    public void Completion(LuaLanguageLevel level, bool enabled)
    {
        var service = new LanguageService(new Workspace(analyzerConfig: new AnalyzerConfig { RuntimeVersion = level }));
        const string text = "local u=require('jit.util'); u.";
        Assert.Equal(enabled, service.CompleteInText(text, text.Length).Any(x => x.Label == "funcinfo"));
        Assert.Equal(enabled, service.CompleteInText("jit.", 4).Any(x => x.Label == "status"));
    }
}
