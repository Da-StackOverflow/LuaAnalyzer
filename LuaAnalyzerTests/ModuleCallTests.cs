using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class ModuleCallTests
{
    [Theory]
    [InlineData("return function(x) return x end", "local r=f(42)", "integer")]
    [InlineData("local function id(x) return x end return id", "local r=f('s')", "string")]
    [InlineData("return function(x) return x.name end", "local t={name=42} local r=f(t)", "integer")]
    [InlineData("return function(x,y) return y,x end", "local a,r=f(42,'s')", "integer")]
    [InlineData("return function(t,x) t.name=x end", "local t={} f(t,'s') local r=t.name", "string")]
    [InlineData("return {make=function(x) return {name=x} end}", "local a=f.make(42) local r=a.name", "integer")]
    [InlineData("local function set(t,v) t.x=v end return {update=set}", "local t={} f.update(t,'s') local r=t.x", "string")]
    [InlineData("return {read=function(t) return t.x end}", "local r=f.read({x=true})", "true")]
    [InlineData("return {id=function(x) return x end}", "local r=f['id'](42)", "integer")]
    [InlineData("local M={} M.id=function(v) return v end return M", "local r=f.id(true)", "true")]
    [InlineData("local M={} M.id=function(v) return v end M.id=function(v) return 's' end return M", "local r=f.id(42)", "string")]
    public void Imported(string source,string usage,string expected)
    {
        var ws = new Workspace(["/proj"]);
        ws.AddFile("/proj/lib.lua", source);
        var main = ws.AddFile("/proj/main.lua", "local f=require('lib')\n" + usage);
        ws.Analyze();
        Assert.Equal(expected,main.Model.FindSymbol("r").Type.DisplayName);
    }
}
