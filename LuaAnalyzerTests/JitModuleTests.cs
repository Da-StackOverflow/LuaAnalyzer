using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class JitModuleTests
{
    [Theory]
    [InlineData("local t=f.typeof('int'); local r=t(42)", "ffi.cdata")]
    [InlineData("local r=f.typeof('int[?]')(4)", "ffi.cdata")]
    [InlineData("local t=f.metatype('struct X',{}); local ctor=t; local r=ctor()", "ffi.cdata")]
    [InlineData("local t=f.typeof('int'); local r=f.sizeof(t(42))", "integer?")]
    [InlineData("local r=f.arch", "string")]
    [InlineData("local r=f.new('int',1)", "ffi.cdata")]
    [InlineData("local r=f.typeof('int')", "ffi.ctype")]
    [InlineData("local r=f.sizeof(f.typeof('int'))", "integer?")]
    [InlineData("local r=f.alignof('int')", "integer")]
    [InlineData("local a,b,r=f.offsetof('struct X','a')", "integer?")]
    [InlineData("local r=f.istype('int',1)", "boolean")]
    [InlineData("local r=f.abi('64bit')", "boolean")]
    [InlineData("local r=f.errno()", "integer")]
    [InlineData("local r=f.string(f.new('char[4]'),4)", "string")]
    [InlineData("local new=require('table.new'); local t=new(1,2); local a=t; t.x=42; local r=a.x", "integer")]
    [InlineData("local clear=require('table.clear'); local t={x=1}; local a=t; clear(t); local r=rawget(a,'x')", "nil")]
    [InlineData("local clear=require('table.clear'); local t={x={v=1}}; local a=t.x; clear(t); local r=a.v", "integer")]
    public void Results(string code, string expected)
    {
        var m = SemanticModel.Analyze("local f=require('ffi'); " + code, analyzerConfig: new AnalyzerConfig { RuntimeVersion = LuaLanguageLevel.LuaJit });
        Assert.Equal(expected, m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics, d => d.Code is "missing-parameter" or "redundant-parameter" or "param-type-mismatch");
    }
    [Fact]
    public void LocalModuleWins()
    {
        var w = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig { RuntimeVersion = LuaLanguageLevel.LuaJit });
        w.AddFile("/proj/ffi.lua", "return {arch=42}");
        var file = w.AddFile("/proj/main.lua", "local f=require('ffi'); local r=f.arch");
        w.Analyze();
        Assert.Equal("integer", file.Model.FindSymbol("r").Type.DisplayName);
    }
}
