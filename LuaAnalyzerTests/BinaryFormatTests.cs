using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class BinaryFormatTests
{
    private static SemanticModel Analyze(string src) => SemanticModel.Analyze(src, analyzerConfig: new AnalyzerConfig { RuntimeVersion = LuaLanguageLevel.Lua54 });

    [Theory]
    [InlineData("<I4 f z", "integer,number,string,integer")]
    [InlineData("!8 Xd x c12 s2", "string,string,integer")]
    [InlineData(">n=d", "number,number,integer")]
    [InlineData("xXh", "integer")]
    [InlineData("", "integer")]
    [InlineData("bBhHlLjJTiI", "integer,integer,integer,integer,integer,integer,integer,integer,integer,integer,integer,integer")]
    public void Slots(string format, string types)
    {
        var names = types.Split(',').Select((_, i) => $"r{i}").ToArray();
        var m = Analyze($"local {string.Join(',', names)}=string.unpack('{format}','data')");
        Assert.Equal(types, string.Join(',', names.Select(n => m.FindSymbol(n).Type.DisplayName)));
        Assert.DoesNotContain(m.Diagnostics, d => d.Code is "param-type-mismatch" or "missing-parameter");
    }
    [Theory]
    [InlineData("string.pack('I4z', 1)", "missing-parameter")]
    [InlineData("string.pack('I4z', 1, false)", "param-type-mismatch")]
    [InlineData("string.packsize('s2')", "param-type-mismatch")]
    [InlineData("string.packsize('z')", "param-type-mismatch")]
    [InlineData("string.unpack('I17','')", "param-type-mismatch")]
    [InlineData("string.unpack('c','')", "param-type-mismatch")]
    [InlineData("string.pack('X')", "param-type-mismatch")]
    [InlineData("string.pack('i0')", "param-type-mismatch")]
    [InlineData("string.pack('c9999999999999999')", "param-type-mismatch")]
    public void Invalid(string call, string code) => Assert.Contains(Analyze("local x=" + call).Diagnostics, d => d.Code == code);

    [Theory]
    [InlineData("string.pack('x')")]
    [InlineData("string.pack('I4fcz' .. 'z',1,2,'x','y')", false)]
    [InlineData("string.pack('I4fc1z',1,2,'x','y')")]
    [InlineData("string.packsize('Xdc5')")]
    public void Arguments(string call, bool valid = true) => Assert.Equal(valid, !Analyze("local x=" + call).Diagnostics.Any(d => d.Code is "missing-parameter" or "param-type-mismatch" or "redundant-parameter"));
}
