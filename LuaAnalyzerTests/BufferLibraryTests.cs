using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class BufferLibraryTests
{
    private const string Prefix = "local m=require('string.buffer'); local b=m.new(64); ";
    [Theory]
    [InlineData("local r=b:put('a',42):reset():set('b')", "string.buffer")]
    [InlineData("local r=b:putf('%d',1):skip(1):tostring()", "string")]
    [InlineData("local r=b:get()", "string")]
    [InlineData("local a,c,r=b:get(1,2,nil)", "string")]
    [InlineData("local a,r=b.get(b,1,2)", "string")]
    [InlineData("local p,r=b:reserve(8)", "integer")]
    [InlineData("local r=b:ref()", "ffi.cdata")]
    [InlineData("local p,n=b:ref(); local r=b:set(p,n):commit(1)", "string.buffer")]
    [InlineData("local r=m.encode({x=42})", "string")]
    public void Results(string code, string type)
    {
        var m = SemanticModel.Analyze(Prefix + code, analyzerConfig: new AnalyzerConfig { RuntimeVersion = LuaLanguageLevel.LuaJit });
        Assert.Equal(type, m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics, d => d.Code is "missing-parameter" or "redundant-parameter" or "param-type-mismatch" or "undefined-field");
    }
    [Theory]
    [InlineData(LuaLanguageLevel.LuaJit, 14)]
    [InlineData(LuaLanguageLevel.Lua54, 0)]
    public void Completion(LuaLanguageLevel version, int count)
    {
        var service = new LanguageService(new Workspace(analyzerConfig: new AnalyzerConfig { RuntimeVersion = version }));
        var text = Prefix + "b:";
        Assert.Equal(count, service.CompleteInText(text, text.Length).Select(x => x.Label).Distinct().Count());
    }
}
