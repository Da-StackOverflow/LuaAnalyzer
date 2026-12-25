using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class ModuleStateTests
{
    [Theory]
    [InlineData("local v=1 return {set=function(x) v=x end,get=function() return v end}", "a.set('s') local r=b.get()", "string")]
    [InlineData("local t={sub={x=1}} return {set=function(x) t.sub.x=x end,get=function() return t.sub.x end}", "a.set(true) local r=b.get()", "true")]
    [InlineData("local M={x=1} function M:set(v) self.x=v end function M:get() return self.x end return M", "a:set('s') local r=b:get()", "string")]
    [InlineData("local M={x=1} function M:set(v) self.x=v end function M.get() return M.x end return M", "a:set('s') local r=b.get()", "string")]
    [InlineData("local function id(v) return v end return function(x) return id(x) end", "local r=a(42)", "integer")]
    [InlineData("local id=function(v) return v end return function(x) return id(x) end", "local r=a('s')", "string")]
    [InlineData("local t={x=1} return {set=function(v) t={x=v} end,get=function() return t.x end}", "a.set('new') local r=b.get()", "string")]
    public void Captured(string source, string code, string expected)
    {
        var ws = new Workspace(["/proj"]);
        ws.AddFile("/proj/lib.lua", source);
        var main = ws.AddFile("/proj/main.lua", "local a=require('lib') local b=require('lib') " + code);
        ws.Analyze();
        Assert.Equal(expected, main.Model.FindSymbol("r").Type.DisplayName);
    }

    private const string Lib = "local t={x=1} local M={} function M.set(v) t.x=v end function M.get() return t.x end function M.ref() return t end return M";
    [Theory]
    [InlineData("local r=a.get()", "integer")]
    [InlineData("a.set('s') local r=a.get()", "string")]
    [InlineData("a.set('s') local r=b.get()", "string")]
    [InlineData("a.set('s') local r=c.get()", "integer")]
    [InlineData("local t=a.ref() t.x=true local r=b.get()", "true")]
    [InlineData("local t=a.ref() b.set('s') local r=t.x", "string")]
    public void Shared(string code, string expected)
    {
        var ws = new Workspace(["/proj"]);
        ws.AddFile("/proj/lib.lua", Lib);
        ws.AddFile("/proj/other.lua", Lib);
        var main = ws.AddFile("/proj/main.lua", "local a=require('lib') local b=require('lib') local c=require('other') " + code);
        ws.Analyze();
        Assert.Equal(expected,main.Model.FindSymbol("r").Type.DisplayName);
    }
}
