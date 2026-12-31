using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class ReturnDiagnosticTests
{
    private const string Pair = "---@return integer, string\nlocal function pair() return 1,'ok' end\n";
    [Theory]
    [InlineData("integer", "return 'x'", "return-type-mismatch")]
    [InlineData("number", "return 1", null)]
    [InlineData("integer, string", "return 1", "missing-return-value")]
    [InlineData("integer", "return", "missing-return-value")]
    [InlineData("integer", "return 1, 2", "redundant-return-value")]
    [InlineData("integer", "return 1,nil", null)]
    [InlineData("integer, string?", "return 1", null)]
    [InlineData("integer?", "", null)]
    [InlineData("integer", "", "missing-return")]
    [InlineData("integer", "if x then return 1 end", "missing-return")]
    [InlineData("integer", "if x then return 1 elseif y then return 2 else return 3 end", null)]
    [InlineData("integer", "if x then return 1 else error('bad') end", null)]
    [InlineData("integer", "while true do end", null)]
    [InlineData("integer", "while true do if x then break end end", "missing-return")]
    [InlineData("integer", "repeat return 1 until x", null)]
    [InlineData("integer", "local function inner() return 'x' end", "missing-return")]
    [InlineData("integer", "local function inner() return 'x' end return 1", null)]
    [InlineData("integer,string", "return pair()", null)]
    [InlineData("integer,string", "return (pair())", "missing-return-value")]
    [InlineData("integer", "return pair()", "redundant-return-value")]
    [InlineData("integer,boolean", "return pair()", "return-type-mismatch")]
    [InlineData("integer,integer,string", "return pair(),pair()", null)]
    [InlineData("integer,string", "return ...", null)]
    public void ReturnContract(string types, string body, string expected)
    {
        var source = Pair + $"---@return {types}\nlocal function f(...) {body} end";
        string[] Check(AnalyzerConfig config) => SemanticModel.Analyze(source, analyzerConfig: config).Diagnostics
            .Where(d => d.Code is "missing-return" or "return-type-mismatch" or "missing-return-value" or "redundant-return-value")
            .Select(d => d.Code).ToArray();
        Assert.Equal(expected == null ? Array.Empty<string>() : new[] { expected }, Check(new AnalyzerConfig()));
        if (expected != null) Assert.Empty(Check(new AnalyzerConfig { DisabledDiagnostics = new HashSet<string> { expected } }));
    }
}
