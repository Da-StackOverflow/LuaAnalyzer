using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class StringPatternTests
{
    [Theory]
    [InlineData("local r=string.match('abc','abc')", "string?")]
    [InlineData("local r=string.match('abc','()abc')", "integer?")]
    [InlineData("local a,r=string.match('abc','(%a+)()')", "integer?")]
    [InlineData("local a,r=string.match('abc','((%a+))')", "string?")]
    [InlineData("local r=string.match('abc','%b()()')", "integer?")]
    [InlineData("local r=string.match('abc','%(%)[()]()')", "integer?")]
    [InlineData("local r=string.match('abc','%f[%a]()')", "integer?")]
    [InlineData("local a,r=string.find('abc','abc',1,true)", "integer?")]
    [InlineData("local a,b,r=string.find('abc','(%a+)')", "string?")]
    [InlineData("local a,b,r=string.find('abc','()a',1,false)", "integer?")]
    [InlineData("local it=string.gmatch('abc','()(%a)',1); local r=it()", "integer?")]
    [InlineData("local s,r=string.gsub('abc','a','b',1)", "integer")]
    public void Result(string src, string expected)
    {
        var m = SemanticModel.Analyze(src, analyzerConfig: new AnalyzerConfig { RuntimeVersion = LuaLanguageLevel.Lua54 });
        Assert.Equal(expected, m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics, d => d.Code is "param-type-mismatch" or "redundant-parameter" or "missing-parameter");
    }

    [Theory]
    [InlineData(LuaLanguageLevel.Lua53, true)]
    [InlineData(LuaLanguageLevel.Lua54, false)]
    public void IteratorStart(LuaLanguageLevel level, bool redundant)
    {
        var m = SemanticModel.Analyze("local it=string.gmatch('abc','a',2)", analyzerConfig: new AnalyzerConfig { RuntimeVersion = level });
        Assert.Equal(redundant, m.Diagnostics.Any(d => d.Code == "redundant-parameter"));
    }
}
