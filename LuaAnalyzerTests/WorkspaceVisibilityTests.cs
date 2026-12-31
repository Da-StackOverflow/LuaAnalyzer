using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class WorkspaceVisibilityTests
{
    private static Workspace Project() => new(["/proj"], analyzerConfig: new AnalyzerConfig(), libraryRoots: ["/proj/lib", "/proj/lib2"]);
    const string Import = "local a=require('m')";
    const string Hidden = "require-module-not-visible";
    const string Conflict = "inconsistent-type-access-modifier";

    [Theory]
    [InlineData("---@internal\nreturn {}", 1)]
    [InlineData("---@internal\nlocal m={}\nreturn m", 1)]
    [InlineData("local m={}\n---@internal\nreturn m", 0)]
    [InlineData("---@public\nlocal m={}\nreturn m", 0)]
    [InlineData("return {}", 0)]
    [InlineData("---@meta _\nreturn {}", 1)]
    [InlineData("---@meta no-require\nreturn {}", 1)]
    [InlineData("if flag then\n---@internal\nreturn {} end\nreturn {}", 1)]
    [InlineData("local function f()\n---@internal\nreturn {} end\nreturn {}", 0)]
    public void Exports(string source, int count)
    {
        var ws = Project();
        var main = ws.AddFile("/proj/main.lua", Import);
        ws.AddFile("/proj/lib/m.lua", source);
        ws.Analyze();
        Assert.Equal(count, main.Model.Diagnostics.Count(d => d.Code == Hidden));
        Assert.Equal(count, ws.Diagnostics.Count(d => d.Code == Hidden));
        Assert.DoesNotContain(ws.Diagnostics, d => d.Code is "unresolved-require" or "unknown-doc-tag");
        if (count > 0) Assert.Equal(Import.IndexOf('\''), Assert.Single(main.Model.Diagnostics, d => d.Code == Hidden).Range.Start);
    }

    [Theory]
    [InlineData("/proj/lib/main.lua",0)]
    [InlineData("/proj/library/main.lua",1)]
    [InlineData("/proj/lib2/main.lua",1)]
    [InlineData("/proj/main.lua",1)]
    public void Unsaved(string path, int count)
    {
        var ws = Project();
        ws.AddFile("/proj/lib/m.lua", "---@internal\nreturn {}");
        ws.Analyze();
        Assert.Equal(count, new LanguageService(ws).DiagnosticsInText(Import,path).Count(d => d.Code == Hidden));
    }

    [Theory]
    [InlineData("(public)","(internal)",2)]
    [InlineData("","(public)",0)]
    [InlineData("","(internal)",2)]
    [InlineData("(file)","",2)]
    [InlineData("(partial,internal)","(partial,internal)",0)]
    [InlineData("(partial,public)","(partial,internal)",2)]
    public void Modifiers(string first,string second,int count)
    {
        var model = SemanticModel.Analyze($"---@class {first} Foo\nlocal a={{}}\n---@class {second} Foo\nlocal b={{}}",analyzerConfig:new AnalyzerConfig());
        Assert.Equal(count, model.Diagnostics.Count(d=>d.Code==Conflict));
    }

    [Theory]
    [InlineData("/proj/b.lua","internal",1)]
    [InlineData("/proj/b.lua","file",0)]
    [InlineData("/proj/lib/b.lua","internal",0)]
    public void OtherFiles(string path,string access,int count)
    {
        var ws=Project();
        var main=ws.AddFile("/proj/main.lua","---@class Foo\nlocal F={}");
        ws.AddFile(path,$"---@class ({access}) Foo\nlocal B={{}}");
        ws.Analyze();
        Assert.Equal(count,main.Model.Diagnostics.Count(d=>d.Code==Conflict));
    }
}
