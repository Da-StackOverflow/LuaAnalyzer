using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class ControlGraphTests
{
    [Theory]
    [InlineData("while true do x='s'; break end", "string")]
    [InlineData("while false do x='s' end", "integer")]
    [InlineData("goto done; x='s'; ::done::", "integer")]
    [InlineData("while true do while true do break end x='s';break end", "string")]
    [InlineData("repeat x='s';break until false", "string")]
    [InlineData("::again:: if flag then x='s';goto again end", "integer | string")]
    public void JumpTypes(string body,string expected)
    {
        var m=SemanticModel.Analyze("local x=1; x=1; "+body+"\nlocal result=x");
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
    }
    [Theory]
    [InlineData("goto done; print(1); ::done:: print(2)",1)]
    [InlineData("while true do break; print(1) end print(2)",1)]
    [InlineData("while true do end print(1)",1)]
    [InlineData("while flag do continue; print(1) end",1)]
    [InlineData("if false then print(1) end",1)]
    [InlineData("if flag then return end print(1)",0)]
    [InlineData("::loop:: goto loop; print(1)",1)]
    public void DeadCode(string code,int count)
    {
        var config = new Parser.ParserConfig(extraFeatures: Parser.LuaFeaturesSet.Empty.With(Parser.LuaFeatures.Continue));
        Assert.Equal(count,SemanticModel.Analyze(code,config).Diagnostics.Count(d=>d.Code=="unreachable-code"));
    }
}
