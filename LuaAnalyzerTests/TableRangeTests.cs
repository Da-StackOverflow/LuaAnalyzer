using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class TableRangeTests
{
    [Theory]
    [InlineData("local a={{x=1},{x=2}} local b=table.pack(table.unpack(a)) b[2].x='s'", "a[2].x", "string")]
    [InlineData("local a={1,'s'} local b=table.pack(table.remove(a))", "b[1]", "string")]
    [InlineData("local a=table.pack(1,nil,nil) local b=table.pack(table.unpack(a,1,a.n)) local x,y,z=table.unpack(b,1,b.n)", "z", "nil")]
    [InlineData("local a=table.pack()", "a.n", "integer")]
    [InlineData("local a=table.pack(42,nil,'x')", "a[3]", "string")]
    [InlineData("local a=table.pack(42,nil,'x')", "rawget(a,2)", "nil")]
    [InlineData("local a=table.pack(42,nil,'x') local x,y,z=table.unpack(a,1,a.n)", "z", "string")]
    [InlineData("local a=table.pack(42,nil,'x') local x,y,z=table.unpack(a,1,a.n)", "y", "nil")]
    [InlineData("local a={42,'x',true} local x,y=table.unpack(a,2,3)", "y", "true")]
    [InlineData("local x,y=table.unpack({1,'x'})", "y", "string")]
    [InlineData("local x,y=table.unpack(table.pack(1,'x'))", "y", "string")]
    [InlineData("local a={1,'x'} local x,y x,y=table.unpack(a)", "y", "string")]
    [InlineData("local a={1,'x'} local x,y=table.unpack(a,2,1)", "x", "nil")]
    [InlineData("local a={1,'x'} local x,y=table.unpack(a,2,2)", "y", "nil")]
    [InlineData("local a={1,'x'} local b=table.pack(table.unpack(a))", "b[2]", "string")]
    [InlineData("local a={{x=1},{x=2}} local b,c=table.unpack(a) c.x='s'", "a[2].x", "string")]
    [InlineData("local a={1,'s',true} table.move(a,1,2,2)", "a[3]", "string")]
    [InlineData("local a={1,'s',true} table.move(a,2,3,1)", "a[1]", "string")]
    [InlineData("local a={1,'s'} local b={} table.move(a,1,2,2,b)", "b[3]", "string")]
    [InlineData("local a={1,'s'} local b={} local c=table.move(a,1,2,2,b) c.x=42", "b.x", "integer")]
    [InlineData("local a={{x=1}} local b={} table.move(a,1,1,1,b) b[1].x='s'", "a[1].x", "string")]
    [InlineData("local a={1} local b={1,2} table.move(a,1,2,1,b)", "rawget(b,2)", "nil")]
    [InlineData("local a={1} local b={'x'} table.move(a,2,1,1,b)", "b[1]", "string")]
    [InlineData("local a={1} local table={} table.move(a,2,2,1)", "a[1]", "integer")]
    public void Verify(string setup, string expression, string expected)
    {
        var model = SemanticModel.Analyze(setup + "\nlocal result=" + expression);
        Assert.Equal(expected, model.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(model.Diagnostics, d => d.Code == "redundant-parameter");
    }
}
