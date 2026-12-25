using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class ModuleMethodTests
{
 [Fact]
 public void CycleRecoversAfterEdit()
 {
     var ws = new Workspace(["/proj"]);
     ws.AddFile("/proj/a.lua", "return require('b')");
     ws.AddFile("/proj/b.lua", "return require('a')");
     var main = ws.AddFile("/proj/main.lua", "local f=require('a') local r=f(42)");
     ws.Analyze();
     Assert.Equal("unknown", main.Model.FindSymbol("r").Type.DisplayName);
     ws.AddFile("/proj/b.lua", "return function(x) return x end");
     ws.AnalyzeFile("/proj/b.lua");
     Assert.Equal("integer", main.Model.FindSymbol("r").Type.DisplayName);
 }

 [Theory]
 [InlineData("return function(v) return v end", "f(42)", "integer")]
 [InlineData("return {id=function(v) return v end}", "f.id('abc')", "string")]
 [InlineData("local M={} function M:id(v) return v end return M", "f:id(true)", "true")]
 public void Forward(string source, string call, string expected)
 {
     var ws = new Workspace(["/proj"]);
     ws.AddFile("/proj/lib.lua",source);
     ws.AddFile("/proj/a.lua","return require('lib')");
     ws.AddFile("/proj/b.lua","return require('a')");
     var main = ws.AddFile("/proj/main.lua","local f=require('b') local r="+call);
     ws.Analyze();
     Assert.Equal(expected, main.Model.FindSymbol("r").Type.DisplayName);
 }

 [Theory]
 [InlineData("local M={x=42} function M:read() return self.x end return M", "local r=f:read()", "integer")]
 [InlineData("local M={} function M:id(x) return x end return M", "local r=f:id('abc')", "string")]
 [InlineData("local M={} function M:set(v) self.x=v end return M", "f:set('s') local r=f.x", "string")]
 [InlineData("local M={} M.read=function(self) return self.x end return M", "local r=f.read({x=42})", "integer")]
 public void Methods(string source,string use,string expected)
 { var ws=new Workspace(["/proj"]); ws.AddFile("/proj/lib.lua",source); var main=ws.AddFile("/proj/main.lua","local f=require('lib')\n"+use); ws.Analyze(); Assert.Equal(expected,main.Model.FindSymbol("r").Type.DisplayName); }
}
