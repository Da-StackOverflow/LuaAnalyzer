using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public sealed class ExportGuardTests
{
    static LuaType Export(string source)
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var ws=new Workspace([root],analyzerConfig:ProjectConfig.Parse("{}"));
        ws.AddFile(Path.Combine(root,"provider.lua"),source);
        var use=ws.AddFile(Path.Combine(root,"use.lua"),"local result=Published");
        ws.Analyze();
        return use.Model.FindSymbol("result").Type;
    }

    [Theory]
    [InlineData("==","Red")]
    [InlineData("~=","Blue")]
    public void AliasDiscriminant(string op,string expected)
    {
        var value=Export("---@alias Red {tag:'r'}\n---@alias Blue {tag:'b'}\n---@type Red|Blue\nlocal x\nif x.tag "+op+" 'r' then Published=x end");
        Assert.Equal(expected,Assert.IsType<NamedType>(value).Name);
    }

    [Theory]
    [InlineData("string","string")]
    [InlineData("table","integer[]")]
    public void AliasParameter(string test,string expected) => Assert.Equal(expected,Export("---@alias Input string|integer[]\n---@param x Input\nfunction process(x) if type(x)=='"+test+"' then Published=x end end").DisplayName);

    [Theory]
    [InlineData("U")]
    [InlineData("Value")]
    public void NoEscapingSlot(string slot) => Assert.Equal(LuaType.Unknown,Export("---@generic "+slot+"\n---@param x "+slot+"\nfunction publish(x) Published=x end"));

    [Fact]
    public void BooleanAliasRetainsPredicate() => Assert.Equal("Leaf",Export("---@alias TypeGuard<T> boolean\n---@class Base\n---@class Leaf:Base\n---@return TypeGuard<Leaf>\nlocal function test(v) end\n---@type Base\nlocal v\nif test(v) then Published=v end").DisplayName);

    [Fact]
    public void DirectCallbackResults() => Assert.Equal(LuaType.Integer,Export("---@generic P,R\n---@param fn fun(...:P...,cb:fun(...:R...))\n---@param ... P...\n---@return R...\nlocal function awaitResult(fn,...) end\n---@param x string\n---@param cb fun(n:integer)\nlocal function fetch(x,cb) end\nPublished=awaitResult(fetch,'key')"));
}
