using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class FunctionRangeTests
{
    [Theory]
    [InlineData("local f,g=table.unpack(a)","g()","string")]
    [InlineData("local f=table.unpack(a,2,2)","f()","string")]
    [InlineData("local b=table.pack(table.unpack(a))","b[2]()","string")]
    [InlineData("local b={} table.move(a,1,2,3,b)","b[3]()","integer")]
    [InlineData("table.move(a,1,2,2)","a[3]()","string")]
    [InlineData("local function pair() return x,y end local b=table.pack(pair(),pair())","b[2]()","integer")]
    [InlineData("local function pair() return x,y end local b=table.pack(pair(),pair())","b[3]()","string")]
    public void FunctionSlots(string setup,string expr,string expected)
    {
        var src="local function x() return 1 end local function y() return 's' end local a={x,y} "+setup+" local r="+expr;
        Assert.Equal(expected,SemanticModel.Analyze(src).FindSymbol("r").Type.DisplayName);
    }
}
