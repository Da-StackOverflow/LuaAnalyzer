using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class TableOperationTests
{
    [Theory]
    [InlineData("local a={} table.insert(a,'Lua') table.insert(a,42)", "a[2]", "integer")]
    [InlineData("local a={1,'s'} table.insert(a,1,true)", "a[2]", "integer")]
    [InlineData("local a={1,'s'} table.insert(a,2,true)", "a[3]", "string")]
    [InlineData("local a={1,'s'} local p=2 table.insert(a,p,true)", "a[2]", "true")]
    [InlineData("local a={1,'s'} local b=a table.remove(b,1)", "a[1]", "string")]
    [InlineData("local a={1,'s'} table.remove(a)", "rawget(a,2)", "nil")]
    [InlineData("local a={1,'s'}", "table.remove(a)", "string")]
    [InlineData("local a={1,'s'}", "table.remove(a,1)", "integer")]
    [InlineData("local a={}", "table.remove(a)", "nil")]
    [InlineData("local a={1,'s'} local x=table.remove(a,1)", "a[1]", "string")]
    [InlineData("local a={1,'s'} local x x=table.remove(a)", "x", "string")]
    [InlineData("local a={1,name='x'} table.insert(a,42)", "a.name", "string")]
    [InlineData("local a={1} local table={} table.insert(a,1,'s')", "a[1]", "integer")]
    [InlineData("local a={{x=1}} local b=a[1] table.insert(a,1,42) b.x='s'", "a[2].x", "string")]
    [InlineData("local a={1,{x=1}} local b=a[2] table.remove(a,1) b.x='s'", "a[1].x", "string")]
    [InlineData("local a={} table.insert(a,{x=42})", "a[1].x", "integer")]
    [InlineData("local a={{x=1},{x='s'}} local b=table.remove(a,1) b.x=false", "a[1].x", "string")]
    [InlineData("local b={x=1} local a={b} local c=table.remove(a) c.x='s'", "b.x", "string")]
    [InlineData("local a={items={1}} table.insert(a.items,'s')", "a.items[2]", "string")]
    public void Sequence(string setup, string expr, string expected)
    {
        var model = SemanticModel.Analyze(setup + "\nlocal result=" + expr);
        Assert.Equal(expected, model.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(model.Diagnostics, d => d.Code == "redundant-parameter");
    }
}
