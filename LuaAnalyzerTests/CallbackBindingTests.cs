using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class CallbackBindingTests
{
    [Theory]
    [InlineData("local t={f=function(v) return v end}", "t.f(42)", "integer")]
    [InlineData("local t={function(v) return v end}", "t[1]('s')", "string")]
    [InlineData("local t={} t.f=function() return 42 end local a=t a.f=function() return true end", "t.f()", "true")]
    [InlineData("local t={} t.f=function() return 42 end local g=t.f t.f=nil", "g()", "integer")]
    [InlineData("local function make() return {f=function() return 's' end} end local t=make()", "t.f()", "string")]
    [InlineData("local function id(v) return v end", "id(id(42))", "integer")]
    [InlineData("local function make(v) return function() return v end end", "make('s')()", "string")]
    [InlineData("local function run(f) return f() end local function make() return function() return true end end", "run(make())", "true")]
    [InlineData("local t={} local function set(v) t.x=v end print(set(42),set('s'))", "t.x", "string")]
    public void Member(string setup, string expr, string expected)
        => Assert.Equal(expected, SemanticModel.Analyze(setup+"\nlocal result="+expr).FindSymbol("result").Type.DisplayName);

    [Theory]
    [InlineData("42", "v", "integer")]
    [InlineData("'abc'", "v", "string")]
    [InlineData("42", "'abc'", "string")]
    [InlineData("{name=42}", "v.name", "integer")]
    public void Generic(string input, string expression, string expected)
    {
        var src = "---@generic T, R\n---@param x T\n---@param cb fun(v:T):R\n---@return R\nlocal function apply(x,cb) return cb(x) end\nlocal result=apply(" + input + ",function(v) return " + expression + " end)";
        Assert.Equal(expected, SemanticModel.Analyze(src).FindSymbol("result").Type.DisplayName);
    }
}
