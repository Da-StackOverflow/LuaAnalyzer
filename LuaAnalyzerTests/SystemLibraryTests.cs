using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class SystemLibraryTests
{
    [Theory]
    [InlineData("io.open('x')", "file", "string")]
    [InlineData("io.write('x')", "file", "string")]
    [InlineData("io.stdout:write('x')", "file", "string")]
    [InlineData("io.stdout:seek()", "integer", "string")]
    [InlineData("io.stdout:flush()", "true", "string")]
    [InlineData("package.searchpath('x','?.lua')", "string", "string")]
    [InlineData("load('')", "function", "string")]
    [InlineData("loadfile('x')", "function", "string")]
    [InlineData("loadstring('')", "function", "string")]
    [InlineData("utf8.len('x')", "integer", "integer")]
    public void ResultRows(string call, string success, string error)
    {
        var config = new AnalyzerConfig { RuntimeVersion = call.StartsWith("loadstring") ? LuaLanguageLevel.Lua51 : LuaLanguageLevel.Lua54 };
        string After(string guard, string slot) => SemanticModel.Analyze(
            $"local v,e={call}\nif {guard} then return end\nlocal result={slot}", analyzerConfig:config).FindSymbol("result").Type.DisplayName;
        Assert.Equal("nil", After("not v", "e"));
        Assert.Equal(error, After("v", "e"));
        Assert.Equal(success, After("e", "v"));
        Assert.Equal("nil", After("not e", "v"));
    }

    [Theory]
    [InlineData("ffi.sizeof('int')", true)]
    [InlineData("ffi.new('int')", true)]
    [InlineData("local size=ffi.sizeof; size('int')", true)]
    [InlineData("ffi.cdef('typedef int num;')", false)]
    [InlineData("local x=ffi.sizeof('int')", false)]
    [InlineData("local ffi={sizeof=function() end}; ffi.sizeof('int')", false)]
    [InlineData("string.sub('abc',1)", true)]
    [InlineData("bit.band(1,2)", true)]
    [InlineData("io.read()", true)]
    [InlineData("io.write('abc')", false)]
    [InlineData("load('')", true)]
    [InlineData("local load=function() end; load('')", false)]
    public void BuiltinDiscard(string body, bool expected)
    {
        var model = SemanticModel.Analyze("local ffi=require('ffi')\n" + body, analyzerConfig:new AnalyzerConfig { RuntimeVersion=LuaLanguageLevel.LuaJit });
        Assert.Equal(expected,model.Diagnostics.Any(d=>d.Code=="discard-returns"));
    }

    [Theory]
    [InlineData("io.input()","file")]
    [InlineData("io.output()","file")]
    [InlineData("io.open('abc')","file?")]
    [InlineData("io.tmpfile()","file")]
    [InlineData("io.stderr","file")]
    [InlineData("os.getenv('abc')","string?")]
    [InlineData("os.tmpname()","string")]
    [InlineData("os.date('%Y',0)","string")]
    [InlineData("os.setlocale('C')","string?")]
    public void Result(string expr,string expected)
    {
        var model=SemanticModel.Analyze("local r="+expr,analyzerConfig:new AnalyzerConfig());
        Assert.Equal(expected,model.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(model.Diagnostics,d=>d.Code=="redundant-parameter");
    }
    [Theory]
    [InlineData(LuaLanguageLevel.Lua51,"local f=io.tmpfile();local ok,r=f:close()","string?")]
    [InlineData(LuaLanguageLevel.LuaJit,"local f=io.tmpfile();local ok,r=f:close()","string?")]
    [InlineData(LuaLanguageLevel.Lua54,"local r=os.date('*t').isdst","boolean")]
    [InlineData(LuaLanguageLevel.Lua54,"local r=os.date('!*t',0).year","integer | string")]
    [InlineData(LuaLanguageLevel.Lua54,"local r=os.date()","string")]
    [InlineData(LuaLanguageLevel.Lua54,"local r=os.execute()","boolean")]
    [InlineData(LuaLanguageLevel.Lua54,"local ok,r=os.remove('a')","string")]
    [InlineData(LuaLanguageLevel.Lua54,"local ok,r=os.rename('a','b')","string")]
    [InlineData(LuaLanguageLevel.Lua51,"local r=os.execute()","integer")]
    [InlineData(LuaLanguageLevel.Lua51,"local r=os.execute('test')","integer")]
    [InlineData(LuaLanguageLevel.LuaJit,"local r=os.execute('test')","integer")]
    [InlineData(LuaLanguageLevel.Lua52,"local ok,why,r=os.execute('test')","integer")]
    [InlineData(LuaLanguageLevel.Lua54,"local f,r=io.open('x')","string?")]
    public void Version(LuaLanguageLevel level,string src,string expected)
        => Assert.Equal(expected,SemanticModel.Analyze(src,analyzerConfig:new AnalyzerConfig{RuntimeVersion=level}).FindSymbol("r").Type.DisplayName);
}
