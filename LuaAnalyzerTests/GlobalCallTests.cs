using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class GlobalCallTests
{
    [Theory]
    [InlineData("local r=select('#',1,nil,'abc')", "integer")]
    [InlineData("local r=select(2,1,'x',true)", "string")]
    [InlineData("local x,r=select(-2,1,'x',true)", "true")]
    [InlineData("local r=select(-1,1,'x')", "string")]
    [InlineData("local r=select(2,math.modf(1.5))", "number")]
    [InlineData("local r=select(1,nil,1)", "nil")]
    [InlineData("local select=function() return false end; local r=select()", "false")]
    [InlineData("local r=pcall(math.modf,1.5)", "boolean")]
    [InlineData("local ok,r=pcall(math.modf,1.5)", "integer | string")]
    [InlineData("local ok,x,r=pcall(math.modf,1.5)", "number?")]
    [InlineData("local ok,r=xpcall(math.modf,os.tmpname,1.5)", "integer | string")]
    [InlineData("local ok,x,r=xpcall(math.modf,os.tmpname,1.5)", "number?")]
    public void Slots(string src, string expected)
    {
        var model = SemanticModel.Analyze(src, analyzerConfig: new AnalyzerConfig());
        Assert.Equal(expected, model.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(model.Diagnostics, d => d.Code is "missing-parameter" or "redundant-parameter" or "param-type-mismatch");
    }
    [Theory]
    [InlineData("select(0,1)", "param-type-mismatch")]
    [InlineData("select(-3,1,2)", "param-type-mismatch")]
    [InlineData("select('bad',1)", "param-type-mismatch")]
    [InlineData("pcall(math.modf,false)", "param-type-mismatch")]
    [InlineData("pcall(math.modf)", "missing-parameter")]
    [InlineData("xpcall(math.modf,false,1)", "param-type-mismatch")]
    public void Invalid(string src, string code) => Assert.Contains(SemanticModel.Analyze(src, analyzerConfig: new AnalyzerConfig()).Diagnostics, d => d.Code == code);
}
