using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class ConstantKeyTests
{
    [Theory]
    [InlineData("'x'","'y'","t[k]","integer | string")]
    [InlineData("'x'","'y'","rawget(t,k)","integer | string")]
    [InlineData("'x'","'z'","rawget(t,k)","integer | nil")]
    [InlineData("true","'y'","t[k]","string | false")]
    public void Choices(string left,string right,string expr,string expected)
    {
        var src="local t={x=1,y='s',[true]=false} local k if flag then k="+left+" else k="+right+" end local r="+expr;
        Assert.Equal(expected,SemanticModel.Analyze(src).FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData("t[true]", "integer")]
    [InlineData("t[false]", "string")]
    [InlineData("t['true']", "false")]
    [InlineData("t[1]", "true")]
    [InlineData("rawget(t,flag)", "string")]
    [InlineData("t[flag]", "string")]
    public void BooleanKeys(string expr,string expected)
    {
        var src="local flag=false local t={[true]=1,['true']=false,[1]=true} rawset(t,flag,'s') local r="+expr;
        Assert.Equal(expected,SemanticModel.Analyze(src).FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData("0x10", "16")]
    [InlineData("-3", "-3.0")]
    [InlineData("2.0", "2")]
    [InlineData("1e2", "100")]
    [InlineData("-0.0", "0")]
    [InlineData("(2+3)*4", "20")]
    [InlineData("10-12", "-2")]
    [InlineData("'na' .. 'me'", "'name'")]
    public void Exact(string key, string lookup)
    {
        var src = $"local t={{[{key}]=42}} local a=t[{lookup}] rawset(t,{lookup},'s') local b=rawget(t,{key})";
        var m = SemanticModel.Analyze(src);
        Assert.Equal("integer",m.FindSymbol("a").Type.DisplayName);
        Assert.Equal("string",m.FindSymbol("b").Type.DisplayName);
    }
}
