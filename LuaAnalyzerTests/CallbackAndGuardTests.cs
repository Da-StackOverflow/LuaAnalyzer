using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public sealed class CallbackAndGuardTests
{
    [Theory]
    [InlineData("check(x) == false")]
    [InlineData("false == check(x)")]
    [InlineData("check(x) ~= true")]
    [InlineData("true ~= check(x)")]
    public void BooleanGuardExit(string condition)
    {
        var m=SemanticModel.Analyze("---@param x any\n---@return TypeGuard<string>\nlocal function check(x) end\n---@type string|integer\nlocal x\nif "+condition+" then return end\nlocal y=x");
        Assert.Equal(LuaType.String,m.FindSymbol("y").Type);
    }

    [Theory]
    [InlineData("true","integer")]
    [InlineData("false","string")]
    [InlineData("flag","integer | string")]
    public void ShortCircuitChoice(string condition,string expected)
    {
        var m=SemanticModel.Analyze("---@type boolean\nlocal flag\nlocal y="+condition+" and 7 or 'fallback'");
        Assert.Equal(expected,m.FindSymbol("y").Type.DisplayName);
    }

    [Theory]
    [InlineData("Handler")]
    [InlineData("fun(n:string)")]
    public void ArgumentTableField(string signature)
    {
        var m=SemanticModel.Analyze("---@alias Handler fun(n:string)\n---@class Options\n---@field run "+signature+"\n---@param options Options\nlocal function use(options) end\nuse({run=function(value) Seen=value end})");
        Assert.Equal(LuaType.String,m.FindSymbol("Seen").Type);
    }

    [Fact]
    public void CallbackSuffixProducesTwoResults()
    {
        var m=SemanticModel.Analyze("---@generic P, R\n---@param op fun(...:P..., done:fun(...:R...))\n---@return async fun(...:P...):R...\nlocal function adapt(op) end\n---@param path string\n---@param done fun(size:integer, label:string)\nlocal function loadData(path,done) end\nlocal read=adapt(loadData)\nlocal a,b=read('path')");
        Assert.Equal(LuaType.Integer,m.FindSymbol("a").Type);
        Assert.Equal(LuaType.String,m.FindSymbol("b").Type);
    }
}
