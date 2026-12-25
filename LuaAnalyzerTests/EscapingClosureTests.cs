using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class EscapingClosureTests
{
    private const string Pair = "local function make() local t={} local function put(v) t.x=v end local function get() return t.x end return put,get end local p,g=make() local q,h=make() p(42) q('s') ";
    [Theory]
    [InlineData("local function make(v) return function() return v end end local function wrap(x) return make(x) end local f=wrap('s')","f()","string")]
    [InlineData("local function make(v) return function() return v end end local function wrap() return 1,make(true) end local n,f=wrap()","f()","true")]
    [InlineData("local function make(v) return function() return v end end local function wrap() return make(1),false end local f,b=wrap()","f()","integer")]
    [InlineData(Pair,"g()","integer")]
    [InlineData(Pair,"h()","string")]
    [InlineData(Pair+"local f=g p(true)","f()","true")]
    [InlineData("local function make(v) return function() return v end end local a=make(1) local b=make('s')","a()","integer")]
    [InlineData("local function make(v) return function(x) v=x end,function() return v end end local set,get=make(1) set('s')","get()","string")]
    [InlineData("local function make() local t={} return t,function() return t.x end end local t,get=make() t.x=2","get()","integer")]
    public void Capture(string setup,string expr,string expected)
        => Assert.Equal(expected,SemanticModel.Analyze(setup+"\nlocal result="+expr).FindSymbol("result").Type.DisplayName);
}
