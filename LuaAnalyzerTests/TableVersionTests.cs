using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class TableVersionTests
{
    [Theory]
    [InlineData(LuaLanguageLevel.Lua51,"table.getn({1})","integer")]
    [InlineData(LuaLanguageLevel.Lua51,"table.maxn({1})","number")]
    [InlineData(LuaLanguageLevel.Lua55,"table.create(3)","table")]
    [InlineData(LuaLanguageLevel.Lua51,"table.pack(42)","unknown")]
    [InlineData(LuaLanguageLevel.Lua52,"table.move({},1,1,1)","unknown")]
    public void ReturnType(LuaLanguageLevel version,string expr,string expected)
    {
        var m=SemanticModel.Analyze("local r="+expr, analyzerConfig:new AnalyzerConfig{RuntimeVersion=version});
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData(LuaLanguageLevel.Lua51,true,false,false,false)]
    [InlineData(LuaLanguageLevel.LuaJit,true,true,false,false)]
    [InlineData(LuaLanguageLevel.Lua52,false,true,false,false)]
    [InlineData(LuaLanguageLevel.Lua53,false,true,true,false)]
    [InlineData(LuaLanguageLevel.Lua54,false,true,true,false)]
    [InlineData(LuaLanguageLevel.Lua55,false,true,true,true)]
    public void Completion(LuaLanguageLevel version,bool legacy,bool pack,bool move,bool create)
    {
        var service=new LanguageService(new Workspace(analyzerConfig:new AnalyzerConfig{RuntimeVersion=version}));
        var names=service.CompleteInText("table.",6).Select(x=>x.Label).ToHashSet();
        Assert.Contains("sort",names);
        Assert.Equal(legacy,names.Contains("getn"));
        Assert.Equal(legacy,names.Contains("maxn"));
        Assert.Equal(pack,names.Contains("pack"));
        Assert.Equal(pack,names.Contains("unpack"));
        Assert.Equal(move,names.Contains("move"));
        Assert.Equal(create,names.Contains("create"));
    }
}
