using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class ContainerLiteralTests
{
    [Theory]
    [InlineData("integer[]", "number[]", true)]
    [InlineData("string[]", "number[]", false)]
    [InlineData("integer[]", "table<integer,number>", true)]
    [InlineData("integer[]", "table<string,number>", false)]
    [InlineData("table<string,integer>", "table<string,number>", true)]
    [InlineData("table<string,string>", "table<string,number>", false)]
    [InlineData("integer|string", "number|string", true)]
    [InlineData("integer|boolean", "number|string", false)]
    public void TypedSource(string source, string target, bool valid)
    {
        var src = $"---@type {source}\nlocal a\n---@type {target}\nlocal b=a";
        var issues = SemanticModel.Analyze(src, analyzerConfig:new AnalyzerConfig()).Diagnostics.Where(d => d.Code == "assign-type-mismatch").ToArray();
        if (valid) Assert.Empty(issues); else Assert.Single(issues);
    }

    [Theory]
    [InlineData("number[]", "{1,2}", null)]
    [InlineData("integer[]", "{}", null)]
    [InlineData("integer[]", "{1,'bad'}", "'bad'")]
    [InlineData("integer[]", "{name=1}", "name")]
    [InlineData("table<string,integer>", "{x=1,y=2}", null)]
    [InlineData("table<string,integer>", "{[22]=1}", "22")]
    [InlineData("table<integer,string>", "{[2]='x'}", null)]
    [InlineData("table<string,integer[]>", "{x={1,2}}", null)]
    [InlineData("table<string,integer[]>", "{x={1,false}}", "false")]
    public void Check(string type, string literal, string bad)
    {
        foreach (bool returning in new[] { false, true })
        {
            var src = returning ? $"---@return {type}\nlocal function f() return {literal} end" : $"---@type {type}\nlocal t={literal}";
            var code = returning ? "return-type-mismatch" : "assign-type-mismatch";
            var issues = SemanticModel.Analyze(src, analyzerConfig:new AnalyzerConfig()).Diagnostics.Where(d => d.Code == code).ToArray();
            if (bad == null) Assert.Empty(issues);
            else { var range = Assert.Single(issues).Range; Assert.Equal(bad, src.Substring(range.Start, range.Length)); }
        }
    }
}
