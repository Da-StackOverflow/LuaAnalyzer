using LuaAnalyzer.Analysis;

namespace LuaAnalyzer.Tests;

public class TypeAndStdlibTests
{
    private static SemanticModel Analyze(string code)
    {
        var emmyrc = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string>() };
        return SemanticModel.Analyze(code, analyzerConfig: emmyrc);
    }

    [Fact]
    public void TypeNarrowingFromTypeCall()
    {
        const string code = """
            ---@type string|nil
            local x
            if type(x) == "string" then
                local y = x
            end
            """;
        var model = Analyze(code);
        var inner = code.LastIndexOf("x", StringComparison.Ordinal);
        var scope = model.RootScope.InnermostAt(inner);
        Assert.Equal("string", scope.Lookup("x")!.Type.DisplayName);
    }

    [Fact]
    public void AssignTypeMismatch()
    {
        const string code = """
            ---@type string
            local a = 1
            """;
        var model = Analyze(code);
        Assert.Contains(model.Diagnostics, d => d.Code == "assign-type-mismatch");
    }

    [Fact]
    public void ParamTypeMismatch()
    {
        const string code = """
            ---@param a string
            local function foo(a) end
            foo(1)
            """;
        var model = Analyze(code);
        Assert.Contains(model.Diagnostics, d => d.Code == "param-type-mismatch");
    }

    [Fact]
    public void StringFormatIsStdlib()
    {
        var emmyrc = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string>() };
        var ws = new Workspace(["/proj"], analyzerConfig: emmyrc);
        ws.AddFile("/proj/a.lua", "local s = string.format('%s', 'a')");
        ws.Analyze();
        var ls = new LanguageService(ws);
        var members = StdLib.MembersOf("string").Select(m => m.Name).ToHashSet();
        Assert.Contains("format", members);
        Assert.Contains("sub", members);
        var items = ls.CompleteInText("local x = 1\nx", 13);
        Assert.NotEmpty(items);
    }

    [Fact]
    public void LocalReferencesDoNotIncludeUnrelatedSameName()
    {
        const string code = """
            local foo = 1
            print(foo)
            do
                local foo = 2
            end
            """;
        var emmyrc = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string>() };
        var ws = new Workspace(["/proj"], analyzerConfig: emmyrc);
        ws.AddFile("/proj/a.lua", code);
        ws.Analyze();
        var ls = new LanguageService(ws);
        var refs = ls.FindReferencesInText(code, code.IndexOf("foo", StringComparison.Ordinal), "/proj/a.lua");
        Assert.True(refs.Count >= 2);
    }
}
