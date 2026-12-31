using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class FileMethodTests
{
    [Theory]
    [InlineData("local r=io.read()", "string?")]
    [InlineData("local r=io.read('*n')", "number?")]
    [InlineData("local r=f:read('a')", "string")]
    [InlineData("local x,r=f:read('l','n')", "number?")]
    [InlineData("local x,r=io.read('n',4)", "string?")]
    [InlineData("local r=f.read(f,'*L')", "string?")]
    [InlineData("local io={read=function() return 42 end}; local r=io.read()", "integer")]
    [InlineData("local r=f:seek()", "integer?")]
    [InlineData("local r=f:seek('set',0)", "integer?")]
    [InlineData("local r=f.seek(f,'cur')", "integer?")]
    [InlineData("local ok,r=f:flush()", "string?")]
    [InlineData("local ok,r=f:close()", "\"exit\" | \"signal\"")]
    [InlineData("local ok,why,r=f:close()", "integer")]
    [InlineData("local r=f:write('x',2)", "file?")]
    [InlineData("local r=io.write('a')", "file?")]
    public void Result(string stmt, string expected)
    {
        var model = SemanticModel.Analyze("local f=io.tmpfile(); " + stmt, analyzerConfig: new AnalyzerConfig());
        Assert.Equal(expected, model.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(model.Diagnostics, d => d.Code is "undefined-field" or "param-type-mismatch" or "missing-parameter" or "redundant-parameter");
    }

    [Fact]
    public void MethodsNotGlobal()
    {
        const string text = "local f=io.tmpfile(); f:";
        var service = new LanguageService(new Workspace());
        var items = service.CompleteInText(text, text.Length).Select(x => x.Label).ToHashSet();
        foreach (var name in new[] { "read", "write", "seek", "flush", "close", "lines", "setvbuf" }) Assert.Contains(name, items);
        Assert.False(StdLib.IsLibrary("file"));
    }
}
