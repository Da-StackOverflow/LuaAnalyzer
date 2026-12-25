using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class FlowAnalysisTests
{
    [Theory]
    [InlineData("if type(x)=='number' then return end", "string")]
    [InlineData("if type(x)~='number' then return end", "number")]
    [InlineData("if flag then x=1 else x=2 end", "integer")]
    [InlineData("if flag then x=1 else x='abc' end", "integer | string")]
    [InlineData("if flag then return else x='abc' end", "string")]
    [InlineData("if flag then x=1 elseif b then x=2 else x=3 end", "integer")]
    [InlineData("x=1; do local x='s' end", "integer")]
    [InlineData("x=1; local function f() x='abc' end", "integer")]
    [InlineData("x=1; while flag do x='s' end", "integer | string")]
    [InlineData("repeat x=1 until done", "integer")]
    public void AtRead(string body,string expected)
    {
        var m=SemanticModel.Analyze("---@type string | number\nlocal x=get()\n"+body+"\nlocal result=x");
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("if flag then x={} else x={} end",0)]
    [InlineData("if flag then x={} end",1)]
    [InlineData("if x==nil then x={} end",0)]
    [InlineData("if not x then error('missing') end",0)]
    [InlineData("if x then x=nil end",1)]
    public void NilAfterMerge(string body,int count)
    {
        var m=SemanticModel.Analyze("---@type table?\nlocal x=get()\n"+body+"\nreturn x.id",emmyrc:new Emmyrc());
        Assert.Equal(count,m.Diagnostics.Count(d=>d.Code=="need-check-nil"));
    }
}
