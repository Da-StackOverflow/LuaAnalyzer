using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Tests;

public class LanguageFeatureTests
{
    private static LanguageService Service(string code)
    {
        var emmyrc = new AnalyzerConfig
        {
            DisabledDiagnostics = new HashSet<string>(),
        };
        var ws = new Workspace(["/proj"], analyzerConfig: emmyrc);
        ws.AddFile("/proj/a.lua", code);
        ws.Analyze();
        return new LanguageService(ws);
    }

    [Fact]
    public void FindsLocalReferences()
    {
        const string code = """
            local foo = 1
            print(foo)
            return foo
            """;
        var ls = Service(code);
        var refs = ls.FindReferencesInText(code, code.IndexOf("foo", StringComparison.Ordinal));
        Assert.True(refs.Count >= 2);
        Assert.All(refs, r => Assert.Equal("foo", r.Name));
    }

    [Fact]
    public void RenameRewritesOccurrences()
    {
        const string code = """
            local foo = 1
            print(foo)
            """;
        var ls = Service(code);
        var edit = ls.RenameInText(code, code.IndexOf("foo", StringComparison.Ordinal), "bar");
        Assert.NotNull(edit);
        Assert.Contains(edit!.Changes.Values.SelectMany(v => v), e => e.NewText == "bar");
    }

    [Fact]
    public void SemanticTokensIncludeKeywordAndNumber()
    {
        var ls = Service("local a = 1");
        var tokens = ls.SemanticTokensInText("local a = 1");
        Assert.Contains(tokens, t => t.Type == SemanticTokenType.Keyword);
        Assert.Contains(tokens, t => t.Type == SemanticTokenType.Number);
    }

    [Fact]
    public void IncrementalTextChange()
    {
        const string original = "local a = 1\nlocal b = 2\n";
        var index = LineIndex.Parse(original);
        var start = index.GetOffset(1, 10, original);
        var end = index.GetOffset(1, 11, original);
        var next = TextEditUtil.ApplyIncrementalChange(original, SourceRange.FromStartEnd(start, end), "3");
        Assert.Equal("local a = 1\nlocal b = 3\n", next);
    }

    [Fact]
    public void DiagnosticsIncludeSyntaxErrorWhenEnabled()
    {
        var ls = Service("function foo()\n");
        var diags = ls.DiagnosticsInText("function foo()\n", "/proj/a.lua");
        Assert.Contains(diags, d => d.Code == "syntax-error");
    }
}
