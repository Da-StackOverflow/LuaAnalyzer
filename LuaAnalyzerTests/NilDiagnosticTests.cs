using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class NilDiagnosticTests
{
    [Theory]
    [InlineData("table?", "return x.a", 1)]
    [InlineData("function | nil", "x()", 1)]
    [InlineData("integer?", "return x + x", 2)]
    [InlineData("number | nil", "return 5 % x", 1)]
    [InlineData("number", "return x * 2", 0)]
    [InlineData("table?", "return x and x.a", 0)]
    [InlineData("table?", "return not x or x.a", 0)]
    [InlineData("table?", "if x ~= nil then return x.a end", 0)]
    [InlineData("table?", "if not x then return end return x.a", 0)]
    [InlineData("table?", "if x then x=nil; return x.a end", 1)]
    [InlineData("table?", "x={}; return x.a", 0)]
    [InlineData("table?", "assert(x); return x.a", 0)]
    [InlineData("table?", "x.a=assert(x)", 0)]
    [InlineData("table?", "if x then print(x.a) end return x.b", 1)]
    public void Check(string type, string body, int count)
    {
        var source = $"---@type {type}\nlocal x=get()\n{body}";
        var model = SemanticModel.Analyze(source, analyzerConfig: new AnalyzerConfig());
        var hits = model.Diagnostics.Where(d => d.Code == "need-check-nil").ToArray();
        Assert.Equal(count, hits.Length);
        Assert.All(hits, d => Assert.Equal("x", source[d.Range.Start..d.Range.End].Trim()));
        Assert.DoesNotContain(SemanticModel.Analyze(source).Diagnostics, d => d.Code == "need-check-nil");
    }
}
