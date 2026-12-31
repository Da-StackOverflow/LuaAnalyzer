using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class BitLibraryTests
{
    [Theory]
    [InlineData(LuaLanguageLevel.Lua51, false, false)]
    [InlineData(LuaLanguageLevel.LuaJit, true, false)]
    [InlineData(LuaLanguageLevel.LuaJit2, true, false)]
    [InlineData(LuaLanguageLevel.LuaJit3, true, false)]
    [InlineData(LuaLanguageLevel.Lua52, false, true)]
    [InlineData(LuaLanguageLevel.Lua53, false, false)]
    [InlineData(LuaLanguageLevel.Lua54, false, false)]
    [InlineData(LuaLanguageLevel.Lua55, false, false)]
    public void Versions(LuaLanguageLevel level, bool jit, bool lua52)
    {
        var cfg = new AnalyzerConfig { RuntimeVersion = level };
        var service = new LanguageService(new Workspace(analyzerConfig: cfg));
        foreach (var (lib, enabled) in new[] { ("bit", jit), ("bit32", lua52) })
        {
            var m = SemanticModel.Analyze($"local r={lib}.bnot(1)", analyzerConfig: cfg);
            Assert.Equal(enabled ? "integer" : "unknown", m.FindSymbol("r").Type.DisplayName);
            Assert.Equal(!enabled, m.Diagnostics.Any(d => d.Code == "undefined-global"));
            var names = service.CompleteInText(lib + ".", lib.Length + 1).Select(x => x.Label).ToHashSet();
            Assert.Equal(enabled ? 12 : 0, names.Count);
            Assert.Equal(enabled, names.Contains(lib == "bit" ? "tohex" : "extract"));
        }
    }

    [Theory]
    [InlineData("bit.tohex(1)", "string")]
    [InlineData("bit.bxor(1,2,3)", "integer")]
    [InlineData("bit.rol(1,2)", "integer")]
    [InlineData("bit32.btest(1,2)", "boolean")]
    [InlineData("bit32.extract(7,1)", "integer")]
    [InlineData("bit32.replace(1,2,3,4)", "integer")]
    public void Return(string expr, string expected)
    {
        var cfg = new AnalyzerConfig { RuntimeVersion = expr.StartsWith("bit32") ? LuaLanguageLevel.Lua52 : LuaLanguageLevel.LuaJit };
        var m = SemanticModel.Analyze("local r=" + expr, analyzerConfig: cfg);
        Assert.Equal(expected, m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics, d => d.Code is "missing-parameter" or "redundant-parameter" or "param-type-mismatch");
    }
}
