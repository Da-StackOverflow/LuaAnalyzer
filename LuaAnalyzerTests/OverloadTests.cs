using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class OverloadTests
{
    [Theory]
    [InlineData("1", "integer")]
    [InlineData("1.5", "number")]
    [InlineData("'abc'", "boolean")]
    [InlineData("'abc',2", "string")]
    [InlineData("", "table")]
    public void SelectByTypeAndArity(string arguments, string result)
    {
        var code = """
            ---@overload fun(n: number): number
            ---@overload fun(n: integer): integer
            ---@overload fun(s: string): boolean
            ---@overload fun(s: string, count: integer): string
            ---@overload fun(): table
            local function f(...) end
            """ + $"\nlocal answer=f({arguments})";
        var m = SemanticModel.Analyze(code, emmyrc: new Emmyrc());
        Assert.Equal(result, m.FindSymbol("answer").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics, d => d.Code is "missing-parameter" or "param-type-mismatch" or "redundant-parameter");
    }

    [Fact]
    public void GenericAndSpecific()
    {
        var m = SemanticModel.Analyze("---@generic T\n---@overload fun(x:T): T[]\n---@overload fun(x:string): boolean\nlocal function f(...) end\nlocal a=f(1)\nlocal b=f('abc')");
        Assert.Equal("integer[]", m.FindSymbol("a").Type.DisplayName);
        Assert.Equal("boolean", m.FindSymbol("b").Type.DisplayName);
    }

    [Fact]
    public void OptionalAndMultipleReturns()
    {
        var m = SemanticModel.Analyze("---@overload fun(s:string, n?:integer): integer, string\nlocal function f(...) end\nlocal a,b=f('x')");
        Assert.Equal("integer", m.FindSymbol("a").Type.DisplayName);
        Assert.Equal("string", m.FindSymbol("b").Type.DisplayName);
    }
}
