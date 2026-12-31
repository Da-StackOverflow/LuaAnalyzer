using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class FactoryReturnTests
{
    [Theory]
    [InlineData("local t={} return t", "local a=f() local b=f() a.x=1", "rawget(b,'x')", "nil")]
    [InlineData("return x", "local a=f({name='Tom'})", "a.name", "string")]
    [InlineData("return {child=x}", "local a={} local b=f(a) b.child.score=42", "a.score", "integer")]
    [InlineData("if flag then return {x=1} end return {x='s'}", "local a=f()", "a.x", "integer | string")]
    [InlineData("if flag then return {x=1} end return {y=2}", "local a=f()", "a.x", "integer | nil")]
    [InlineData("return 1,x", "local a={} local n,b=f(a) b.score=42", "a.score", "integer")]
    [InlineData("local t={} t.name=x return t", "local a=f(42) local b=f('Tom')", "a.name", "integer")]
    [InlineData("return 42", "local a=f()", "a", "integer")]
    [InlineData("return x", "local a=f('s')", "a", "string")]
    [InlineData("return {name=x,level=y}", "local a=f('Tom',10)", "a.name", "string")]
    [InlineData("local t={} t.name=x t.level=y return t", "local a=f('Tom',10)", "a.level", "integer")]
    [InlineData("return {info={name=x}}", "local a=f('Tom') a.info.score=42", "a.info.score", "integer")]
    [InlineData("return {x,y}", "local a=f(1,'s')", "a[2]", "string")]
    [InlineData("return {}", "local a=f() local b=f() a.score=42", "rawget(b,'score')", "nil")]
    [InlineData("local t={name=x} return t", "local a=f('x') local b=f(42) b.name=false", "a.name", "string")]
    [InlineData("return x", "local a={} local b=f(a) b.score=42", "a.score", "integer")]
    [InlineData("return x", "local a={} local b=f(a) a.score=42", "b.score", "integer")]
    [InlineData("return x,y", "local a,b=f('s',42)", "b", "integer")]
    [InlineData("return {name=x},{level=y}", "local a,b=f('s',42)", "b.level", "integer")]
    [InlineData("return x,x", "local a,b=f({}) a.score=42", "b.score", "integer")]
    [InlineData("if flag then return 42 end", "local a=f()", "a", "nil | integer")]
    [InlineData("if flag then return {x=1} end return {x=2}", "local a=f()", "a.x", "integer")]
    [InlineData("return {x=x}", "local function wrap(v) return f(v) end local a=wrap(42)", "a.x", "integer")]
    [InlineData("return x,y", "local function wrap() return f(42,'s') end local a,b=wrap()", "b", "string")]
    public void Infer(string body, string setup, string expression, string expected)
    {
        var src = "local function f(x,y) " + body + " end\n" + setup + "\nlocal result=" + expression;
        Assert.Equal(expected, SemanticModel.Analyze(src).FindSymbol("result").Type.DisplayName);
    }

    [Fact]
    public void FactoryNavigation()
    {
        const string src = "local function make(n) local t={} t.name=n return t end\nlocal p=make('Tom')\nprint(p.name)";
        var service = new LanguageService(new Workspace());
        var hover = service.HoverInText(src, src.LastIndexOf("name"));
        Assert.Equal("string", hover.Type.DisplayName);
        Assert.Equal(src.IndexOf("name"), hover.Location.Range.Start);
        var completion = src + "\np.";
        var items = service.CompleteInText(completion, completion.Length);
        Assert.Equal("string", Assert.Single(items, item => item.Label == "name").Detail);
    }

    [Fact]
    public void ArgumentChecksStillRun()
    {
        var model = SemanticModel.Analyze("---@param x integer\nlocal function f(x) return x end\nlocal a=f('s')", analyzerConfig: new AnalyzerConfig());
        Assert.Single(model.Diagnostics, d => d.Code == "param-type-mismatch");
    }

    [Fact]
    public void AnnotationWins()
    {
        var model = SemanticModel.Analyze("---@return string\nlocal function f() return 42 end\nlocal a=f()");
        Assert.Equal("string", model.FindSymbol("a").Type.DisplayName);
    }
}
