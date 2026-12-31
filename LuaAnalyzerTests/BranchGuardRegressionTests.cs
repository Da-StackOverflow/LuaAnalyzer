using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public sealed class BranchGuardRegressionTests
{
    [Theory]
    [InlineData("tag == key", "string")]
    [InlineData("key == tag", "string")]
    [InlineData("tag ~= key", "integer")]
    [InlineData("key ~= tag", "integer")]
    public void NumericSingletonSelectsReturnRow(string condition,string expected)
    {
        var model=SemanticModel.Analyze("---@return_overload 'ok',integer\n---@return_overload 42,string\nlocal function f() end\n---@type 42\nlocal key\nlocal tag,v=f()\nif not ("+condition+") then return end\nlocal result=v");
        Assert.Equal(expected,model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("#xs > 0",1,"integer")]
    [InlineData("1 <= #xs",1,"integer")]
    [InlineData("#xs >= 3",4,"integer?")]
    [InlineData("#xs == 3",3,"integer")]
    public void GuardDoesNotEscape(string condition,int index,string expected)
    {
        var source=$"---@type integer[]\nlocal xs\nif {condition} then\nlocal inside=xs[{index}]\nend\nlocal outside=xs[1]";
        var model=SemanticModel.Analyze(source,analyzerConfig:ProjectConfig.Parse("{}"));
        Assert.Equal(expected,model.RootScope.InnermostAt(source.IndexOf("inside",StringComparison.Ordinal)).Lookup("inside").Type.DisplayName);
        Assert.Equal("integer?",model.FindSymbol("outside").Type.DisplayName);
    }

    [Theory]
    [InlineData("a == b")]
    [InlineData("b == a")]
    public void SymmetricEquality(string condition)
    {
        var source=$"---@type integer|string\nlocal a\n---@type string\nlocal b\nif {condition} then\nlocal selected=a\nend";
        var model=SemanticModel.Analyze(source);
        Assert.Equal(LuaType.String,model.RootScope.InnermostAt(source.IndexOf("selected",StringComparison.Ordinal)).Lookup("selected").Type);
    }

    [Theory]
    [InlineData("function","unknown")]
    [InlineData("fun(): integer","nil")]
    public void UnknownArityIsNotEmpty(string annotation,string expected)
    {
        var model=SemanticModel.Analyze($"---@type {annotation}\nlocal fn\nfirst,second=fn()");
        Assert.Equal(expected,model.FindSymbol("second").Type.DisplayName);
    }

    [Theory]
    [InlineData("fun(input:integer)","integer")]
    [InlineData("fun(input:string)","string")]
    public void FieldSignatureByPosition(string contract,string expected)
    {
        var model=SemanticModel.Analyze($"---@alias Handler {contract}\nlocal t={{\n---@type Handler\nrun=function(other)\nobserved=other\nend\n}}");
        Assert.Equal(expected,model.FindSymbol("observed").Type.DisplayName);
    }
}
