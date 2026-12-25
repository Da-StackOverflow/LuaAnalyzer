using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class NestedTableTests
{
    [Theory]
    [InlineData("a={info={name=42}} b.name=false", "a.info.name", "integer")]
    [InlineData("rawset(a,'info',nil) b.name=false", "rawget(a,'info')", "nil")]
    [InlineData("rawset(a,'info',{name=42}) b.name=false", "a.info.name", "integer")]
    [InlineData("", "a.info.name", "string")]
    [InlineData("b.score=100", "a.info.score", "integer")]
    [InlineData("a.info.name=42", "b.name", "integer")]
    [InlineData("a.info={name=42} b.name=false", "a.info.name", "integer")]
    [InlineData("a.info={name=42}", "b.name", "string")]
    [InlineData("a.info.inner={} a.info.inner.x=42", "b.inner.x", "integer")]
    [InlineData("if flag then b.name=42 else b.name='s' end", "a.info.name", "integer | string")]
    [InlineData("local c={ref=b} c.ref.name=42", "a.info.name", "integer")]
    [InlineData("b.self=b b.name=42", "a.info.name", "integer")]
    [InlineData("rawset(b,'score',42)", "a.info.score", "integer")]
    public void Nested(string steps, string expr, string expected)
    {
        var model = SemanticModel.Analyze("local a={info={name='Tom'}} local b=a.info\n" + steps + "\nlocal result=" + expr);
        Assert.Equal(expected, model.FindSymbol("result").Type.DisplayName);
    }

    [Fact]
    public void NestedCompletion()
    {
        const string src = "local info={wrong=1} local a={info={name='Tom'}} local b=a.info b.score=42\na.info.";
        var items = new LanguageService(new Workspace()).CompleteInText(src, src.Length);
        Assert.Equal("integer", Assert.Single(items, i => i.Label == "score").Detail);
        Assert.DoesNotContain(items, i => i.Label == "wrong");
    }

    [Fact]
    public void ReferencesFollowChildIdentity()
    {
        const string src = "local a={info={name=1}} local b=a.info print(a.info.name,b.name) a.info={name=2} print(a.info.name)";
        var service = new LanguageService(new Workspace());
        var refs = service.FindReferencesInText(src, src.IndexOf("b.name") + 2);
        Assert.Equal(new[] { src.IndexOf("name"), src.IndexOf("info.name") + 5, src.IndexOf("b.name") + 2 }, refs.Select(r => r.Range.Start));
    }
}
