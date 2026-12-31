using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class DependencyTests
{
    [Theory]
    [InlineData("local require=function(name) return 1 end local x=require('missing')")]
    [InlineData("local function f(require) return require('missing') end")]
    [InlineData("local function require(name) return 1 end require('missing') require('missing')")]
    [InlineData("local name='dynamic' local x=require(name,'missing')")]
    public void NonImportsDoNotCreateEdges(string source)
    {
        var ws = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig());
        var use = ws.AddFile("/proj/use.lua", source);
        ws.Analyze();
        var before = use.Model;
        Assert.DoesNotContain(before.Diagnostics, d => d.Code is "unresolved-require" or "duplicate-require");
        ws.AddFile("/proj/missing.lua", "return 42");
        ws.AnalyzeFile("/proj/missing.lua");
        Assert.Same(before, use.Model);
    }

    [Theory]
    [InlineData("require(('pkg.data'))")]
    [InlineData("require 'pkg/data'")]
    [InlineData("require('pkg.data')")]
    [InlineData("require([[pkg.data]])")]
    public void MissingImportAppearsAndDisappears(string call)
    {
        var ws = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig());
        var use = ws.AddFile("/proj/use.lua", "local m=" + call + " local x=m.x");
        ws.Analyze();
        Assert.Contains(use.Model.Diagnostics, d => d.Code == "unresolved-require");
        var data = ws.AddFile("/proj/pkg/data.lua", "return {x=1}");
        ws.AnalyzeFiles([data.Path, data.Path]);
        Assert.DoesNotContain(ws.Diagnostics, d => d.Code == "unresolved-require");
        Assert.Equal("integer", use.Model.FindSymbol("x").Type.DisplayName);
        ws.RemoveFile(data.Path);
        ws.AnalyzeFiles([]);
        Assert.Contains(use.Model.Diagnostics, d => d.Code == "unresolved-require");
        Assert.NotEqual("integer", use.Model.FindSymbol("x").Type.DisplayName);
    }

    [Fact]
    public void BatchUpdateKeepsIndependentModelsAndReplacesDiagnostics()
    {
        var ws = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig());
        var stable = ws.AddFile("/proj/stable.lua", "return 1");
        var use = ws.AddFile("/proj/use.lua", "local a=require('a') local b=require('b') local x=a.x local y=b.y");
        ws.AddFile("/proj/a.lua", "return {x=1}");
        ws.AddFile("/proj/b.lua", "return {y='old'}");
        ws.Analyze();
        var saved = stable.Model;
        ws.RemoveFile("/proj/b.lua");
        ws.AddFile("/proj/a.lua", "return {x='new'}");
        ws.AnalyzeFiles(["/proj/b.lua", "/proj/a.lua"]);
        Assert.Same(saved, stable.Model);
        Assert.Single(ws.Diagnostics, d => d.Code == "unresolved-require");
        Assert.Equal("string", use.Model.FindSymbol("x").Type.DisplayName);
        ws.AddFile("/proj/b.lua", "return {y=2}");
        ws.AnalyzeFiles([]);
        Assert.Same(saved, stable.Model);
        Assert.DoesNotContain(ws.Diagnostics, d => d.Code == "unresolved-require");
        Assert.Equal("integer", use.Model.FindSymbol("y").Type.DisplayName);
        var incremental = use.Model;
        ws.AnalyzeFiles([]);
        Assert.Same(incremental, use.Model);
        ws.Analyze();
        foreach (var name in new[] { "x", "y" })
            Assert.Equal(incremental.FindSymbol(name).Type.DisplayName, use.Model.FindSymbol(name).Type.DisplayName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DynamicLoaderUsesCurrentProvider(bool strict)
    {
        var ws = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig { StrictRequirePath = strict });
        ws.AddFile("/proj/setup.lua", "Hub={} setmetatable(Hub,{__index=function(t,k) return require(k) end})");
        ws.AddFile("/proj/a/Data.lua", "return {x=42}");
        var use = ws.AddFile("/proj/use.lua", "local m=Hub.Data local x=m.x");
        ws.Analyze();
        var initial = use.Model.FindSymbol("x").Type.DisplayName;
        Assert.Equal(!strict, initial == "integer");
        var direct = ws.AddFile("/proj/Data.lua", "return {x='new'}");
        ws.AnalyzeFile(direct.Path);
        Assert.Equal("string", use.Model.FindSymbol("x").Type.DisplayName);
        ws.RemoveFile(direct.Path);
        ws.AnalyzeFile(direct.Path);
        Assert.Equal(initial, use.Model.FindSymbol("x").Type.DisplayName);
    }

    [Fact]
    public void RemovePartialDeclarationDropsOnlyItsFields()
    {
        var ws = new Workspace(["/proj"]);
        ws.AddFile("/proj/a.lua", "---@class (partial) Joined\n---@field a integer\nlocal A={}");
        var b = ws.AddFile("/proj/b.lua", "---@class (partial) Joined\n---@field b string\nlocal B={}");
        ws.Analyze();
        var previous = ws.Symbols;
        Assert.NotNull(previous.FindField("Joined", "b"));
        ws.RemoveFile(b.Path);
        ws.AnalyzeFiles([]);
        Assert.NotNull(previous.FindField("Joined", "b"));
        Assert.Null(ws.Symbols.FindField("Joined", "b"));
        Assert.NotNull(ws.Symbols.FindField("Joined", "a"));
        ws.Analyze();
        Assert.Null(ws.Symbols.FindField("Joined", "b"));
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("exact")]
    public void TypeFlagIsNotTheDeclarationName(string flag)
    {
        var model = SemanticModel.Analyze($"---@class ({flag}) Joined\n---@field id integer\nlocal T={{}}");
        var declaration = model.FindClass("Joined");
        Assert.NotNull(declaration);
        Assert.Null(model.FindClass(flag));
        Assert.Equal("id", Assert.Single(declaration.Fields).Name);
    }

    [Fact]
    public void GlobalIndexDoesNotMutatePartialDeclarations()
    {
        var left = SemanticModel.Analyze("---@class (partial) Joined\n---@field a integer\nlocal A={}");
        var right = SemanticModel.Analyze("---@class (partial) Joined\n---@field b string\nlocal B={}");
        var symbols = new GlobalSymbolTable();
        symbols.AddFrom(left); symbols.AddFrom(right);
        Assert.Equal(2, symbols.FindClass("Joined").Fields.Count);
        Assert.Equal("a", Assert.Single(left.FindClass("Joined").Fields).Name);
        Assert.Equal("b", Assert.Single(right.FindClass("Joined").Fields).Name);
        var isolated = new GlobalSymbolTable();
        isolated.AddFrom(left);
        Assert.Null(isolated.FindField("Joined", "b"));
    }

    [Theory]
    [InlineData("import('a')")]
    [InlineData("import 'a'")]
    public void ConfiguredLoaderParticipatesInInvalidation(string load)
    {
        var ws = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig { RequireLikeFunction = ["import"] });
        var main = ws.AddFile("/proj/use.lua", "local m=" + load + " local x=m.x");
        ws.AddFile("/proj/a.lua", "return {x=1}");
        ws.Analyze();
        Assert.Equal("integer", main.Model.FindSymbol("x").Type.DisplayName);
        ws.AddFile("/proj/a.lua", "return {x='s'}");
        ws.AnalyzeFiles([]);
        Assert.Equal("string", main.Model.FindSymbol("x").Type.DisplayName);
    }

    [Fact]
    public void ReexportsRefreshAndPreserveOtherDiagnostics()
    {
        var ws = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig());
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
        var ws = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig());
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
