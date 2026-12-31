using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class UnpackReturnTests
{
    [Theory]
    [InlineData("integer,string", "table.unpack(t)", null)]
    [InlineData("integer,string", "table.unpack(t,1,1)", "missing-return-value")]
    [InlineData("integer", "table.unpack(t)", "redundant-return-value")]
    [InlineData("integer,boolean", "table.unpack(t)", "return-type-mismatch")]
    [InlineData("integer,string", "(table.unpack(t))", "missing-return-value")]
    [InlineData("boolean,integer,string", "true,table.unpack(t)", null)]
    [InlineData("integer", "table.unpack(t,2,1)", "missing-return-value")]
    public void Tail(string signature, string values, string expected)
    {
        var source = "---@return " + signature + "\nlocal function f()\nlocal t={1,'a'}\nreturn " + values + "\nend";
        var issues = SemanticModel.Analyze(source, analyzerConfig: new AnalyzerConfig()).Diagnostics
            .Where(d => d.Code is "missing-return-value" or "redundant-return-value" or "return-type-mismatch").ToArray();
        if (expected == null) Assert.Empty(issues);
        else Assert.Equal(expected, Assert.Single(issues).Code);
    }
}
