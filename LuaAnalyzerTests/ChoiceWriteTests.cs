using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class ChoiceWriteTests
{
    private const string Setup="local t={x=1,y='s',z=false} local k if flag then k='x' else k='y' end ";
    [Theory]
    [InlineData("t[k]=true", "t.x", "integer | true")]
    [InlineData("t[k]=true", "t.y", "string | true")]
    [InlineData("t[k]=true", "t.z", "false")]
    [InlineData("local a=t a[k]=nil", "t.x", "integer | nil")]
    [InlineData("local a={} a[k]=42", "a.x", "nil | integer")]
    [InlineData("rawset(t,k,true)", "t.x", "integer | true")]
    [InlineData("local j=k t[j]=true", "t.y", "string | true")]
    [InlineData("local function put(a,b) a[b]=true end put(t,k)", "t.x", "integer | true")]
    [InlineData("local function get(a,b) return a[b] end", "get(t,k)", "integer | string")]
    public void Write(string action,string expr,string expected)
        => Assert.Equal(expected,SemanticModel.Analyze(Setup+action+" local r="+expr).FindSymbol("r").Type.DisplayName);
}
