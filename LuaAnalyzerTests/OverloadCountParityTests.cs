using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class OverloadCountParityTests
{
    [Theory]
    [InlineData("f()", "first, second")]
    [InlineData("f(1)", "second")]
    [InlineData("f((1)   )", "second")]
    [InlineData("f(math.abs(1))", "second")]
    public void MissingRange(string call, string names)
    {
        var source = "---@param first integer\n---@param second string\n---@param optional? boolean\nlocal function f(first,second,optional) end\n" + call;
        var d = Assert.Single(SemanticModel.Analyze(source, analyzerConfig: new AnalyzerConfig()).Diagnostics, x => x.Code == "missing-parameter");
        Assert.Equal(source.Length - 1, d.Range.Start);
        Assert.Equal(1, d.Range.Length);
        Assert.EndsWith("Missing: " + names + ".", d.Message);
    }

    [Theory]
    [InlineData("1,2", "missing-parameter")]
    [InlineData("1,2,3,4", "redundant-parameter")]
    [InlineData("", "missing-parameter")]
    [InlineData("1", null)]
    [InlineData("1,2,3", null)]
    public void ClosestCount(string args, string expected)
    {
        var source = "---@overload fun(a:integer,b:integer,c:integer):string\n---@param a integer\nlocal function f(a) end\nf(" + args + ")";
        var diagnostics = SemanticModel.Analyze(source, analyzerConfig: new AnalyzerConfig()).Diagnostics
            .Where(d => d.Code is "missing-parameter" or "redundant-parameter").ToArray();
        if (expected == null) Assert.Empty(diagnostics);
        else Assert.Equal(expected, Assert.Single(diagnostics).Code);
    }
}
