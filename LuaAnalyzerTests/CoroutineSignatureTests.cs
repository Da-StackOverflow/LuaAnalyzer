using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class CoroutineSignatureTests
{
    private const string Source = "---@param x integer\n---@return string, integer\nlocal function f(x) return 'a',x end\nlocal w=coroutine.wrap(f)\n";
    [Theory]
    [InlineData("local r=w(1)", "string")]
    [InlineData("local a,r=w(1)", "integer")]
    [InlineData("local r=coroutine.resume(coroutine.create(f),1)", "boolean")]
    public void Results(string code, string expected)
    {
        var m = SemanticModel.Analyze(Source + code, analyzerConfig: new AnalyzerConfig());
        Assert.Equal(expected, m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics, d => d.Code is "param-type-mismatch" or "missing-parameter" or "redundant-parameter");
    }
    [Theory]
    [InlineData("w()", "missing-parameter")]
    [InlineData("w(false)", "param-type-mismatch")]
    [InlineData("w(1,2)", "redundant-parameter")]
    public void Args(string code, string expected) => Assert.Contains(SemanticModel.Analyze(Source + code, analyzerConfig: new AnalyzerConfig()).Diagnostics, d => d.Code == expected);
}
