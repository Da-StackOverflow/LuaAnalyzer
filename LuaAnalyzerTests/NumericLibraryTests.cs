using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class NumericLibraryTests
{
    [Theory]
    [InlineData("r=math.random()", "number")]
    [InlineData("r=math.random(5)", "integer")]
    [InlineData("r=math.random(1,5)", "integer")]
    [InlineData("x,r=math.randomseed()", "integer")]
    [InlineData("x,r=math.randomseed(1,2)", "integer")]
    [InlineData("r=math.tointeger('abc')", "integer?")]
    [InlineData("r=math.atan(1,2)", "number")]
    public void Numeric(string code, string expected)
    {
        var m = SemanticModel.Analyze("local " + code, analyzerConfig: new AnalyzerConfig { RuntimeVersion = LuaLanguageLevel.Lua54 });
        Assert.Equal(expected, m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics, d => d.Code is "missing-parameter" or "redundant-parameter" or "param-type-mismatch");
    }

    [Theory]
    [InlineData(LuaLanguageLevel.Lua52, "atan(1,2)", "redundant-parameter")]
    [InlineData(LuaLanguageLevel.Lua53, "randomseed()", "missing-parameter")]
    [InlineData(LuaLanguageLevel.Lua53, "randomseed(1,2)", "redundant-parameter")]
    [InlineData(LuaLanguageLevel.Lua54, "random(false)", "param-type-mismatch")]
    public void Invalid(LuaLanguageLevel level, string call, string code) => Assert.Contains(
        SemanticModel.Analyze("local r=math." + call, analyzerConfig: new AnalyzerConfig { RuntimeVersion = level }).Diagnostics, d => d.Code == code);
}
