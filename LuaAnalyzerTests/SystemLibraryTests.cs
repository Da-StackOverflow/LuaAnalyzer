using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class SystemLibraryTests
{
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
        var model=SemanticModel.Analyze("local r="+expr,emmyrc:new Emmyrc());
        Assert.Equal(expected,model.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(model.Diagnostics,d=>d.Code=="redundant-parameter");
    }
    [Theory]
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
        => Assert.Equal(expected,SemanticModel.Analyze(src,emmyrc:new Emmyrc{RuntimeVersion=level}).FindSymbol("r").Type.DisplayName);
}
