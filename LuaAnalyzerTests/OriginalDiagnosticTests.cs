using LuaAnalyzer.Analysis;
using System.Text.Json;

namespace LuaAnalyzer.Tests;

public class OriginalDiagnosticTests
{
    [Theory]
    [InlineData("x.kind='foo' x.a=1", false)]
    [InlineData("x.kind='foo' x.a=1 x.kind='bar'", true)]
    [InlineData("x.kind='foo' x.a='wrong'", true)]
    [InlineData("x.kind='foo'", true)]
    public void StructuralReturn(string writes, bool mismatch)
    {
        var source = "---@class Foo\n---@field kind 'foo'\n---@field a integer\n---@return Foo\nlocal function build()\nlocal x={}\n" + writes + "\nreturn x\nend";
        var model = SemanticModel.Analyze(source, analyzerConfig: new AnalyzerConfig());
        Assert.Equal(mismatch, model.Diagnostics.Any(d => d.Code == "return-type-mismatch"));
    }

    [Theory]
    [InlineData("passive", false)]
    [InlineData("active", true)]
    [InlineData("", true)]
    public void EnumKeyField(string key, bool mismatch)
    {
        var source = "---@class ability\n---@field t abilityType\n\n---@enum (key) abilityType\nlocal abilityType={passive=1}\n---@param a ability\nfunction test(a) end\ntest({t='" + key + "'})";
        var model = SemanticModel.Analyze(source, analyzerConfig: new AnalyzerConfig());
        Assert.True(mismatch == model.Diagnostics.Any(d => d.Code == "assign-type-mismatch"),
            string.Join(",", model.Enums.Select(e => e.Name)) + ": " + string.Join(";", model.Diagnostics.Select(d => d.Code + d.Message)));
    }

    public static IEnumerable<object[]> Cases()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "DiagnosticCases.json")));
        foreach (var row in doc.RootElement.EnumerateArray())
            yield return [row[0].GetString(), row[1].GetString(), row[2].GetString(), row[3].GetBoolean()];
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Original(string id, string code, string source, bool expected)
    {
        var ws = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig());
        // Rust reuses the workspace across assertions inside the same test function.
        var prefix = id[..(id.LastIndexOf(':') + 1)];
        int index = 0;
        foreach (var prior in Cases().TakeWhile(row => (string)row[0] != id))
            if (((string)prior[0]).StartsWith(prefix, StringComparison.Ordinal))
                ws.AddFile($"/proj/prior{index++}.lua", (string)prior[2]);
        var file = ws.AddFile("/proj/main.lua", source);
        ws.Analyze();
        var hits = file.Model.Diagnostics.Where(d => d.Code == code).ToArray();
        Assert.True(expected == (hits.Length > 0), $"{id}: expected {code}={expected} actual={string.Join("; ", hits.Select(d => d.Message))}\n{source}");
    }

    [Theory]
    [InlineData("A: B", "B: A")]
    [InlineData("A<T>: B<T>", "B<U>: A<U>")]
    public void Cycle(string left, string right)
    {
        var ws = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig());
        var a = ws.AddFile("/proj/a.lua", "---@class " + left + "\nlocal A={}");
        var b = ws.AddFile("/proj/b.lua", "---@class " + right + "\nlocal B={}");
        ws.AddFile("/proj/c.lua", "---@class C: A\nlocal C={}");
        ws.Analyze();
        Assert.Equal(2, ws.Diagnostics.Count(d => d.Code == "circle-doc-class"));
        foreach (var (file, text) in new[] { (a,left), (b,right) })
        {
            var range = Assert.Single(file.Model.Diagnostics, d => d.Code == "circle-doc-class").Range;
            Assert.Equal(text, file.Text.Substring(range.Start, range.Length));
        }
        ws.AddFile(b.Path, "---@class B\nlocal B={}");
        ws.AnalyzeFile(b.Path);
        Assert.DoesNotContain(ws.Diagnostics, d => d.Code == "circle-doc-class");
    }
}
