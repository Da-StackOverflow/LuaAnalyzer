using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public sealed class CastFlowTests
{
    static SemanticModel Model(string code)=>SemanticModel.Analyze(code,analyzerConfig:new AnalyzerConfig());
    [Theory]
    [InlineData("string|integer","string","string")]
    [InlineData("string|integer","-string","integer")]
    [InlineData("string|integer","-integer","string")]
    [InlineData("string?","-?","string")]
    [InlineData("string|nil","-nil","string")]
    [InlineData("string","+boolean","string | boolean")]
    [InlineData("integer","+?","integer | nil")]
    [InlineData("boolean|string","+number, -boolean","string | number")]
    [InlineData("boolean|string","-boolean, +integer","string | integer")]
    [InlineData("string|integer","-string\n---@cast x +boolean","integer | boolean")]
    public void Operators(string original,string operation,string expected)
    {
        var m=Model("---@type "+original+"\nlocal x\nlocal before=x\n---@cast x "+operation+"\nlocal result=x");
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
        Assert.Equal(m.FindSymbol("x").Type,m.FindSymbol("before").Type);
    }

    [Theory]
    [InlineData("---@cast val +boolean\nlocal marker=1\nval=true",false)]
    [InlineData("---@cast val +boolean\nif flag then local marker=1 end\nval=true",false)]
    [InlineData("if flag then\n---@cast val +boolean\nlocal marker=1 end\nval=true",true)]
    [InlineData("---@cast val +boolean\nif val=='a' then val=true end",false)]
    [InlineData("---@cast val +boolean\nval=42",true)]
    [InlineData("---@cast val +boolean\ndo local val='inner'; val=true end",true)]
    public void WriteContract(string body,bool mismatch)
    {
        var m=Model("---@type boolean\nlocal flag\n---@type string\nlocal val\n"+body);
        Assert.Equal(mismatch,m.Diagnostics.Any(d=>d.Code=="assign-type-mismatch"));
    }

    [Theory]
    [InlineData("obj.value",false)]
    [InlineData("obj.other",true)]
    [InlineData("peer.value",true)]
    public void MemberScope(string target,bool mismatch)
    {
        var m=Model("---@class CastField\n---@field value string\n---@field other string\n---@type CastField\nlocal obj\n---@type CastField\nlocal peer\n---@cast obj.value +boolean\nlocal result=obj.value\n"+target+"=true");
        Assert.Equal("string | boolean",m.FindSymbol("result").Type.DisplayName);
        Assert.Equal(mismatch,m.Diagnostics.Any(d=>d.Code=="assign-type-mismatch"));
    }

    [Theory]
    [InlineData("-?","string")]
    [InlineData("string","string")]
    [InlineData("integer","integer")]
    [InlineData("string[]","string[]")]
    public void Inline(string op,string expected)
    {
        var m=Model("---@type string?\nlocal x\nlocal result=x --[[@cast "+op+"]]\nlocal nextValue=x");
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
        Assert.Equal(m.FindSymbol("x").Type,m.FindSymbol("nextValue").Type);
    }

    [Fact]
    public void CombinedCastFixture()
    {
        var m=Model(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"CastProbe.lua")));
        Assert.Equal("string | integer",m.FindSymbol("before").Type.DisplayName);
        foreach(var name in new[]{"result","z","z2"}) Assert.Equal(LuaType.String,m.FindSymbol(name).Type);
        Assert.Equal("string?",m.FindSymbol("later").Type.DisplayName);
        Assert.Equal("string | boolean",m.FindSymbol("field").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code=="assign-type-mismatch");
    }

    [Theory]
    [InlineData("check(x)","string")]
    [InlineData("not check(x)","integer")]
    public void ReturnOperations(string test,string expected)
    {
        var m=Model("---@return boolean\n---@return_cast v -integer else -string\nlocal function check(v) end\n---@type string|integer\nlocal x\nif not ("+test+") then return end\nlocal result=x");
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
    }
}
