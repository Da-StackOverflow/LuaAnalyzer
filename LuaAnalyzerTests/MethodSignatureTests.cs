using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class MethodSignatureTests
{
    [Theory]
    [InlineData("o:f(",2,0)]
    [InlineData("o:f(1, ",2,1)]
    [InlineData("o.f(o, ",3,1)]
    [InlineData("o.f(o, 1, ",3,2)]
    [InlineData("o:f({1,2}, ",2,1)]
    public void Receiver(string call,int count,int index)
    {
        var src="local o={}\n---@param x integer\n---@param y string\nfunction o:f(x,y) end\n"+call;
        var help=new LanguageService(new Workspace()).SignatureHelpInText(src,src.Length);
        Assert.NotNull(help);
        Assert.Equal(count,help.Parameters.Count);
        Assert.Equal(index,help.ActiveParameter);
        Assert.Equal(count==3,help.Label.Contains("self"));
        Assert.Equal("string",help.Parameters[^1].Documentation);
    }
    [Theory]
    [InlineData("o:f(1)",0,1)]
    [InlineData("o:f('x')",1,1)]
    [InlineData("o.f(o,'x')",1,2)]
    [InlineData("o:f(true)",2,1)]
    public void Overloads(string call,int active,int count)
    {
        var src="local o={}\n---@overload fun(n: integer): integer\n---@overload fun(s: string): string\n---@param flag boolean\nfunction o:f(flag) end\n"+call;
        var help=new LanguageService(new Workspace()).SignatureHelpInText(src,src.Length-1);
        Assert.Equal(3,help.Candidates.Count);
        Assert.Equal(active,help.ActiveSignature);
        Assert.Equal(help.Candidates[active].Label,help.Label);
        Assert.All(help.Candidates,c=>Assert.Equal(count,c.Parameters.Count));
    }
    [Fact]
    public void Generic()
    {
        var src="local o={}\n---@generic T\n---@param x T\n---@return T\nfunction o:id(x) return x end\no:id(123)";
        var help=new LanguageService(new Workspace()).SignatureHelpInText(src,src.Length-1);
        Assert.Equal("integer",Assert.Single(help.Parameters).Documentation);
    }
}
