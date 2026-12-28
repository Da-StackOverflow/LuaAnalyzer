using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class ProtectedFlowTests
{
    [Theory]
    [InlineData("local ok,x,y=xpcall(math.modf,os.tmpname,1.5); if ok then return end; local r=x", "string")]
    [InlineData("local ok,x,y; ok,x,y=pcall(math.modf,1.5); assert(ok); local r=y", "number")]
    [InlineData("local n,ok,x=1,pcall(math.modf,1.5); assert(ok); local r=x", "integer")]
    [InlineData("local ok,x,y=pcall(math.modf,1.5); x=false; assert(ok); local r=y", "number")]
    public void Assignment(string src, string expected) => Assert.Equal(expected, SemanticModel.Analyze(src).FindSymbol("r").Type.DisplayName);

    [Theory]
    [InlineData("local saved=ok; if not saved then return end; local r=x", "integer")]
    [InlineData("local saved=ok; if saved then return end; local r=y", "nil")]
    [InlineData("local value=x; x=false; assert(ok); local r=value", "integer")]
    [InlineData("local saved=ok; ok=false; assert(saved); local r=y", "number")]
    [InlineData("local saved=ok; if saved == false then local r=x end", "string")]
    [InlineData("if ok then local r=x end", "integer")]
    [InlineData("if not ok then local r=x end", "string")]
    [InlineData("if ok then local r=y end", "number")]
    [InlineData("if ok then return end; local r=y", "nil")]
    [InlineData("if not ok then return end; local r=x", "integer")]
    [InlineData("assert(ok); local r=y", "number")]
    [InlineData("if ok == false then local r=x end", "string")]
    [InlineData("if true ~= ok then local r=y end", "nil")]
    [InlineData("x=false; if ok then local r=x end", "false")]
    [InlineData("ok=true; if ok then local r=x end", "integer | string")]
    [InlineData("if flag then ok=true end; if ok then local r=x end", "integer | string")]
    public void Guard(string body, string expected)
    {
        var src = "local ok,x,y=pcall(math.modf,1.5); " + body;
        var m = SemanticModel.Analyze(src);
        Assert.Equal(expected, m.RootScope.InnermostAt(src.IndexOf("r=", StringComparison.Ordinal)).Lookup("r").Type.DisplayName);
    }
}
