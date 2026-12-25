using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class ArrayFlowTests
{
    [Theory]
    [InlineData("local a={'Lua',42,true}", "a[1]", "string")]
    [InlineData("local a={'Lua',42,true}", "a[2]", "integer")]
    [InlineData("local a={'Lua',42,true}", "a[3]", "true")]
    [InlineData("local a={1,2} a[2]='s'", "a[2]", "string")]
    [InlineData("local a={1,2} local b=a b[1]='s'", "a[1]", "string")]
    [InlineData("local a={1,name='x',[8]=true,'s'}", "a[2]", "string")]
    [InlineData("local a={1,name='x',[8]=true,'s'}", "a.name", "string")]
    [InlineData("local a={1,name='x',[8]=true,'s'}", "a[8]", "true")]
    [InlineData("local a={['1']='x',42}", "a[1]", "integer")]
    [InlineData("local a={{name='Tom'},{name=42}}", "a[2].name", "integer")]
    [InlineData("local a={{name='Tom'}} local b=a[1] b.score=42", "a[1].score", "integer")]
    [InlineData("local a={{name='Tom'}} local b=a[1] a[1]={name=42}", "b.name", "string")]
    [InlineData("local a={{1,2},{'x'}}", "a[2][1]", "string")]
    [InlineData("local a={} a={42,'s'}", "rawget(a,2)", "string")]
    [InlineData("local a={} rawset(a,'items',{42,'s'})", "a.items[2]", "string")]
    [InlineData("local i=5 local a={[i]='x',42}", "a[5]", "string")]
    [InlineData("local a={1,'s',name=true}\n---@type integer\nlocal i", "a[i]", "integer | string | nil")]
    public void Infer(string setup, string expr, string expected)
    {
        var model = SemanticModel.Analyze(setup + "\nlocal result=" + expr);
        Assert.Equal(expected, model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("{0,pair()}", 3, "string")]
    [InlineData("{pair(),42}", 2, "integer")]
    [InlineData("{(pair())}", 2, "nil")]
    [InlineData("{x=pair()}", 2, "nil")]
    [InlineData("{pair(),x=1}", 2, "nil")]
    public void ReturnSlots(string initializer, int slot, string expected)
    {
        var src = "---@return integer, string\nlocal function pair() return 1,'x' end\nlocal a=" + initializer + "\nlocal result=rawget(a," + slot + ")";
        Assert.Equal(expected, SemanticModel.Analyze(src).FindSymbol("result").Type.DisplayName);
    }

    [Fact]
    public void CompleteArrayElement()
    {
        const string src = "local a={{name='Tom'},{level=2}}\na[1].";
        var items = new LanguageService(new Workspace()).CompleteInText(src, src.Length);
        Assert.Equal("string", Assert.Single(items, i => i.Label == "name").Detail);
        Assert.DoesNotContain(items, i => i.Label == "level");
    }
}
