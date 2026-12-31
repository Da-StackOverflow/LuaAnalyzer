using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class MemberRuleTests
{
    [Theory]
    [InlineData("private", "obj.x=1", 1)]
    [InlineData("private", "return obj.x", 1)]
    [InlineData("protected", "obj.x=1", 1)]
    [InlineData("public", "return obj.x", 0)]
    [InlineData("private", "function Base:f() return self.x end", 0)]
    [InlineData("private", "function Child:f() return self.x end", 1)]
    [InlineData("protected", "function Child:f() return self.x end", 0)]
    [InlineData("protected", "function Other:f() return obj.x end", 1)]
    public void Access(string visibility,string use,int count)
    {
        var src=$"---@class Base\n---@field {visibility} x integer\n---@class Child: Base\n---@type Child\nlocal obj\n{use}";
        var model=SemanticModel.Analyze(src);
        var hits=model.Diagnostics.Where(d=>d.Code=="access-invisible").ToArray();
        Assert.Equal(count,hits.Length);
        Assert.All(hits,d=>Assert.Equal("x",src[d.Range.Start..d.Range.End]));
        Assert.DoesNotContain(SemanticModel.Analyze(src,analyzerConfig:new AnalyzerConfig { DisabledDiagnostics=new HashSet<string>{"access-invisible"} }).Diagnostics,d=>d.Code=="access-invisible");
    }

    [Theory]
    [InlineData("v+v","Vec")]
    [InlineData("v*2","string")]
    [InlineData("v*2.5","Vec")]
    [InlineData("2*v","string")]
    [InlineData("-v","boolean")]
    [InlineData("#v","number")]
    [InlineData("v..v","Vec")]
    [InlineData("1+2","integer")]
    public void Operators(string expression,string expected)
    {
        var src="---@class Vec\n---@operator add(Vec): Vec\n---@operator mul(number): Vec\n---@operator mul(integer): string\n---@operator unm: boolean\n---@operator len: number\n---@operator concat(Vec): Vec\n---@type Vec\nlocal v\nlocal result="+expression;
        var m=SemanticModel.Analyze(src);
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
    }
}
