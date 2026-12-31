using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class UndefinedGlobalParityTests
{
    [Theory]
    [InlineData("return self", true)]
    [InlineData("local function f() return self end", true)]
    [InlineData("local t={}; function t.f() return self end", true)]
    [InlineData("local t={}; function t:f() return self end", false)]
    [InlineData("local t={}; function t:f() return function() return self end end", false)]
    [InlineData("local function f(self) return self end", false)]
    public void Self(string src, bool missing)
    {
        var errors = SemanticModel.Analyze(src, analyzerConfig: new AnalyzerConfig()).Diagnostics.Where(d => d.Code == "undefined-global").ToArray();
        Assert.Equal(missing ? 1 : 0, errors.Length);
        if (missing) Assert.Equal(src.LastIndexOf("self", StringComparison.Ordinal), errors[0].Range.Start);
    }
    [Theory]
    [InlineData("{\"diagnostics.globalsRegex\":[\"^HOST_[A-Z]+$\",\"[\",\"_SDK$\"]}")]
    [InlineData("{\"diagnostics\":{\"globalsRegex\":[\"^HOST_[A-Z]+$\",\"_SDK$\"]}}")]
    public void Regex(string json)
    {
        var cfg = ProjectConfig.Parse(json);
        const string src = "return HOST_API, game_SDK, HOST_bad";
        var error = Assert.Single(SemanticModel.Analyze(src, analyzerConfig: cfg).Diagnostics, d => d.Code == "undefined-global");
        Assert.Equal(src.IndexOf("HOST_bad", StringComparison.Ordinal), error.Range.Start);
        Assert.Equal(8, error.Range.Length);
    }
}
