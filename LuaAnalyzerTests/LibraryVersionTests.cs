using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class LibraryVersionTests
{
    [Theory]
    [InlineData(LuaLanguageLevel.Lua53,true)]
    [InlineData(LuaLanguageLevel.Lua54,false)]
    [InlineData(LuaLanguageLevel.Lua55,false)]
    public void Lax(LuaLanguageLevel version,bool extra)
    {
        var model=SemanticModel.Analyze("local r=utf8.codepoint('s',1,1,true)",analyzerConfig:new AnalyzerConfig{RuntimeVersion=version});
        Assert.Equal(extra,model.Diagnostics.Any(d=>d.Code=="redundant-parameter"));
    }
    [Fact]
    public void Running()
    {
        var m=SemanticModel.Analyze("local co,main=coroutine.running()");
        Assert.Equal("thread",m.FindSymbol("co").Type.DisplayName);
        Assert.Equal("boolean",m.FindSymbol("main").Type.DisplayName);
    }
    [Theory]
    [InlineData(LuaLanguageLevel.Lua52,"utf8.char(65)","unknown")]
    [InlineData(LuaLanguageLevel.Lua53,"utf8.char(65)","string")]
    [InlineData(LuaLanguageLevel.Lua53,"utf8.charpattern","string")]
    [InlineData(LuaLanguageLevel.Lua54,"utf8.codepoint('a')","integer")]
    [InlineData(LuaLanguageLevel.Lua54,"utf8.len('a')","integer?")]
    [InlineData(LuaLanguageLevel.Lua51,"coroutine.running()","thread?")]
    [InlineData(LuaLanguageLevel.LuaJit,"coroutine.running()","thread?")]
    [InlineData(LuaLanguageLevel.Lua53,"coroutine.close(co)","unknown")]
    [InlineData(LuaLanguageLevel.Lua54,"coroutine.close(co)","boolean")]
    [InlineData(LuaLanguageLevel.Lua54,"coroutine.isyieldable()","boolean")]
    [InlineData(LuaLanguageLevel.Lua52,"string.packsize('i')","unknown")]
    [InlineData(LuaLanguageLevel.Lua53,"string.packsize('i')","integer")]
    [InlineData(LuaLanguageLevel.Lua54,"string.pack('i',1)","string")]
    [InlineData(LuaLanguageLevel.Lua51,"math.pow(2,3)","number")]
    [InlineData(LuaLanguageLevel.Lua53,"math.pow(2,3)","unknown")]
    [InlineData(LuaLanguageLevel.Lua52,"math.maxinteger","unknown")]
    [InlineData(LuaLanguageLevel.Lua53,"math.maxinteger","integer")]
    [InlineData(LuaLanguageLevel.LuaJit,"math.ult(1,2)","unknown")]
    [InlineData(LuaLanguageLevel.Lua53,"math.ult(1,2)","boolean")]
    public void Result(LuaLanguageLevel version,string expression,string expected)
    {
        var model=SemanticModel.Analyze("local r="+expression,analyzerConfig:new AnalyzerConfig{RuntimeVersion=version});
        Assert.Equal(expected,model.FindSymbol("r").Type.DisplayName);
    }
}
