using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class DependencyTests
{
    [Fact]
    public void ReexportsRefreshAndPreserveOtherDiagnostics()
    {
        var ws = new Workspace(["/proj"], emmyrc: new Emmyrc());
        var main = ws.AddFile("/proj/main.lua", "local a=require('middle');local r=a.value");
        ws.AddFile("/proj/middle.lua", "return require('data')");
        ws.AddFile("/proj/other.lua", "require('missing')");
        ws.AddFile("/proj/data.lua", "return {value=1}");
        ws.Analyze();
        Assert.Equal("integer",main.Model.FindSymbol("r").Type.DisplayName);
        ws.AddFile("/proj/data.lua", "return {value='new'}");
        ws.AnalyzeFile("/proj/data.lua");
        Assert.Equal("string",main.Model.FindSymbol("r").Type.DisplayName);
        Assert.Contains(ws.Diagnostics,d=>d.Code=="unresolved-require");
    }
    [Fact]
    public void ImportedFunctionChecksArguments()
    {
        var ws = new Workspace(["/proj"], emmyrc: new Emmyrc());
        var main=ws.AddFile("/proj/main.lua","local f=require('fn');local r=f(1)");
        ws.AddFile("/proj/fn.lua","---@param s string\n---@return integer\nlocal function f(s) return 1 end\nreturn f");
        ws.Analyze();
        Assert.Equal("integer",main.Model.FindSymbol("r").Type.DisplayName);
        Assert.Contains(main.Model.Diagnostics,d=>d.Code=="param-type-mismatch");
    }
    [Fact]
    public void CyclicImportsWithConcreteExport()
    {
        var ws=new Workspace(["/proj"]);
        var a=ws.AddFile("/proj/a.lua","return require('b')");
        ws.AddFile("/proj/b.lua","local a=require('a');return 2");
        ws.Analyze();
        Assert.Equal("integer",a.ExportType.DisplayName);
    }
    [Fact]
    public void InheritsGenericAcrossFiles()
    {
        var ws=new Workspace(["/proj"]);
        var m=ws.AddFile("/proj/m.lua","---@type Child\nlocal x\nlocal r=x.value");
        ws.AddFile("/proj/child.lua","---@class Child: Base<string>");
        ws.AddFile("/proj/base.lua","---@class Base<T>\n---@field value T");
        ws.Analyze();
        Assert.Equal("string",m.Model.FindSymbol("r").Type.DisplayName);
    }
}
