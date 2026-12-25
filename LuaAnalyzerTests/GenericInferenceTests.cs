using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class GenericInferenceTests
{
    const string Id = "---@generic T\n---@param x T\n---@return T\nlocal function id(x) return x end\n";
    [Theory]
    [InlineData("1", "integer")]
    [InlineData("'abc'", "string")]
    [InlineData("id(1.5)", "number")]
    public void IndependentCalls(string arg,string expected)
    {
        var m = SemanticModel.Analyze(Id + $"local a=id('x')\nlocal b=id({arg})", emmyrc:new Emmyrc());
        Assert.Equal("string",m.FindSymbol("a").Type.DisplayName);
        Assert.Equal(expected,m.FindSymbol("b").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "param-type-mismatch" or "return-type-mismatch");
    }
    [Theory]
    [InlineData("1",0)]
    [InlineData("'x'",1)]
    public void Constraint(string arg,int count)
    {
        var src=Id.Replace("generic T","generic T: number")+$"local a=id({arg})";
        var m=SemanticModel.Analyze(src);
        Assert.Equal(count,m.Diagnostics.Count(d=>d.Code=="generic-constraint-mismatch"));
        Assert.DoesNotContain(SemanticModel.Analyze(src,emmyrc:new Emmyrc { DisabledDiagnostics=new HashSet<string>{"generic-constraint-mismatch"} }).Diagnostics,d=>d.Code=="generic-constraint-mismatch");
    }
    [Theory]
    [InlineData("T[]","string[]","T","string")]
    [InlineData("Box<T>","Box<integer>","T","integer")]
    [InlineData("T","string","Box<T[]>","Box<string[]>")]
    [InlineData("T?","integer?","T","integer")]
    public void Nested(string pattern,string actual,string result,string expected)
    {
        var src=$"---@generic T\n---@param x {pattern}\n---@return {result}\nlocal function f(x) error('external') end\n---@type {actual}\nlocal v\nlocal y=f(v)";
        var m=SemanticModel.Analyze(src);
        Assert.Equal(expected,m.FindSymbol("y").Type.DisplayName);
    }
    [Fact]
    public void MultipleResults()
    {
        var m=SemanticModel.Analyze("---@generic T,U\n---@param a T\n---@param b U\n---@return U,T\nlocal function swap(a,b) return b,a end\nlocal x,y=swap(1,'a')");
        Assert.Equal("string",m.FindSymbol("x").Type.DisplayName);
        Assert.Equal("integer",m.FindSymbol("y").Type.DisplayName);
    }
}
