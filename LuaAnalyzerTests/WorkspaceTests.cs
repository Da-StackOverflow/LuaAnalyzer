using LuaAnalyzer.Analysis;

namespace LuaAnalyzer.Tests;

public class WorkspaceTests
{
    [Theory]
    [InlineData("{}", false)]
    [InlineData("{\"strict.requirePath\":true}", true)]
    [InlineData("{\"strict\":{\"requirePath\":true}}", true)]
    [InlineData("{\"strict\":{\"requirePath\":false}}", false)]
    public void StrictPathsDisableBothFallbacks(string json, bool strict)
    {
        var ws = new Workspace(["/proj"], analyzerConfig: ProjectConfig.Parse(json));
        var provider = ws.AddFile("/proj/vendor/net/client.lua", "return 1");
        Assert.Same(provider, ws.FindModule("vendor/net/client"));
        Assert.Equal(strict, ws.FindModule("net.client") == null);
        Assert.Null(ws.FindModule("et.client"));
        var alias = ws.AddFile("/proj/alt.lua", "return 2", "real");
        Assert.Equal(strict, ws.FindModule("alt") == null);
        Assert.Same(alias, ws.FindModule("real"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FuzzyLookupUsesSegmentsThenOrdinalName(bool reverse)
    {
        var ws = new Workspace(["/proj"]);
        string[] names = ["a.deep.lib", "c.lib", "b.lib", "otherlib"];
        foreach (var name in reverse ? names.Reverse() : names) ws.AddFile("/proj/" + name + ".lua", "return 42", name);
        Assert.Equal("b.lib", ws.FindModule("lib").ModuleName);
        ws.RemoveFile("/proj/b.lib.lua");
        Assert.Equal("c.lib", ws.FindModule("lib").ModuleName);
        ws.RemoveFile("/proj/c.lib.lua");
        Assert.Equal("a.deep.lib", ws.FindModule("lib").ModuleName);
        ws.RemoveFile("/proj/a.deep.lib.lua");
        Assert.Null(ws.FindModule("lib"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RewritePrioritySurvivesRemovalAndRestoration(bool strict)
    {
        var cfg = new AnalyzerConfig { StrictRequirePath = strict, ModuleMap = [new(@"^old\.", "mid."), new(@"^mid\.", "api.")] };
        var ws = new Workspace(["/proj"], analyzerConfig: cfg);
        var use = ws.AddFile("/proj/use.lua", "local m=require('old.data') local x=m.x");
        Assert.Null(ws.FindModule("old.data"));
        var fuzzy = ws.AddFile("/proj/vendor/api/data.lua", "return {x=false}");
        ws.AddFile("/proj/a.lua", "return {}", "a.old.data");
        Assert.Same(strict ? null : fuzzy, ws.FindModule("old.data"));
        var mapped = ws.AddFile("/proj/api/data.lua", "return {x='s'}");
        Assert.Same(mapped, ws.FindModule("old/data"));
        ws.Analyze();
        Assert.Equal("string", use.Model.FindSymbol("x").Type.DisplayName);
        var exact = ws.AddFile("/proj/exact.lua", "return {x=1}", "old.data");
        ws.AnalyzeFile(exact.Path);
        Assert.Equal("integer", use.Model.FindSymbol("x").Type.DisplayName);
        ws.RemoveFile(exact.Path);
        ws.AnalyzeFile(exact.Path);
        Assert.Equal("string", use.Model.FindSymbol("x").Type.DisplayName);
        ws.Analyze();
        Assert.Equal("string", use.Model.FindSymbol("x").Type.DisplayName);
    }

    [Theory]
    [InlineData("pkg/x.luau", "pkg.x")]
    [InlineData("pkg/x/init.luau", "pkg.x")]
    [InlineData("src/pkg/x.mod.lua", "pkg.x")]
    [InlineData("src/pkg/x.mod.lua.bak", "src.pkg.x.mod.lua.bak")]
    [InlineData("pkg/x/init.lua", "pkg.x")]
    public void MostSpecificPatternAndNestedRoot(string relative, string name)
    {
        var ws = new Workspace(["/proj", "/proj/game"], ["?.lua", "?/init.lua", "src/?.mod.lua"],
            analyzerConfig: new AnalyzerConfig { Extensions = ["*.luau"] });
        Assert.Equal(name, ws.InferModuleName("/proj/game/" + relative));
    }

    [Theory]
    [InlineData("/proj/./pkg/data.lua")]
    [InlineData("/proj/pkg/temp/../data.lua")]
    [InlineData(@"\proj\pkg\data.lua")]
    public void EquivalentPathsReplaceOneEntry(string path)
    {
        var ws = new Workspace(["/proj"]);
        var first = ws.AddFile("/proj/pkg/data.lua", "return 1");
        var next = ws.AddFile(path, "return 's'");
        Assert.Same(next, Assert.Single(ws.Files));
        Assert.Same(next, ws.FindFile(first.Path));
        Assert.Same(next, ws.FindModule("pkg.data"));
        Assert.True(ws.RemoveFile(path));
        Assert.Null(ws.FindModule("pkg.data"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("./")]
    public void EmptyModuleQueriesDoNotResolve(string name)
    {
        var workspace = new Workspace();
        workspace.AddFile("/p/implementation.lua", "return 42", "");
        Assert.Null(workspace.FindModule(name));
    }

    [Theory]
    [InlineData("vendor.module")]
    [InlineData("vendor/module")]
    [InlineData("vendor\\module")]
    public void ExplicitModuleNamesUseTheSameKeyAsRequire(string name)
    {
        var workspace = new Workspace();
        var file = workspace.AddFile("/p/implementation.lua", "return 42", name);
        Assert.Same(file, workspace.FindModule("vendor.module"));
        Assert.Same(file, workspace.FindModule("vendor/module"));
        Assert.True(workspace.RemoveFile(file.Path));
        Assert.Null(workspace.FindModule("vendor.module"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void IncrementalDeepDependency(bool annotation)
    {
        var ws = new Workspace(["/proj"]);
        var stable = ws.AddFile("/proj/stable.lua", "return 5");
        var use = ws.AddFile("/proj/use.lua", (annotation ? "---@module 'm0'\nlocal p={}" : "local p=require('m0')") + "\nlocal value=p.x");
        for (int i = 0; i < 12; i++) ws.AddFile($"/proj/m{i}.lua", $"return require('m{i+1}')");
        ws.AddFile("/proj/m12.lua", "return {x=1}");
        ws.Analyze();
        var snapshot = stable.Model;
        Assert.Equal("integer", use.Model.FindSymbol("value").Type.DisplayName);
        ws.AddFile("/proj/m12.lua", "return {x='new'}");
        ws.AnalyzeFile("/proj/m12.lua");
        Assert.Equal("string", use.Model.FindSymbol("value").Type.DisplayName);
        Assert.Same(snapshot, stable.Model);
        Assert.True(ws.RemoveFile("/proj/m12.lua"));
        ws.AnalyzeFile("/proj/m12.lua");
        Assert.NotEqual("string", use.Model.FindSymbol("value").Type.DisplayName);
        ws.AddFile("/proj/m12.lua", "return {x=1}");
        ws.AnalyzeFile("/proj/m12.lua");
        Assert.Equal("integer", use.Model.FindSymbol("value").Type.DisplayName);
        Assert.Same(snapshot, stable.Model);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecursiveExportsIgnoreUnrelatedFilesAndRegistrationOrder(bool reverse)
    {
        var ws = new Workspace(["/proj"]);
        var names = new[] { "a", "b" };
        if (reverse) Array.Reverse(names);
        foreach (var name in names)
            ws.AddFile($"/proj/{name}.lua", name == "a" ? "return {b=require('b'),x=1}" : "return {a=require('a')}");
        var use = ws.AddFile("/proj/use.lua", "local b=require('b') local value=b.a.x");
        ws.Analyze();
        Assert.Equal("integer", use.Model.FindSymbol("value").Type.DisplayName);
        var before = ws.FindModule("a").ExportType.DisplayName;
        for (int i = 0; i < 8; i++) ws.AddFile($"/proj/extra{i}.lua", "return 1");
        ws.Analyze();
        Assert.Equal(before, ws.FindModule("a").ExportType.DisplayName);
        ws.AddFile("/proj/a.lua", "return {b=require('b'),x='new'}");
        ws.AnalyzeFile("/proj/a.lua");
        var updated = ws.FindModule("b").ExportType.DisplayName;
        Assert.Equal("string", use.Model.FindSymbol("value").Type.DisplayName);
        ws.Analyze();
        Assert.Equal(updated, ws.FindModule("b").ExportType.DisplayName);
        Assert.Equal("string", use.Model.FindSymbol("value").Type.DisplayName);
    }

    [Fact]
    public void IncrementalCycleBreakAndRestore()
    {
        var ws = new Workspace(["/proj"]);
        var use = ws.AddFile("/proj/use.lua", "local p=require('a') local v=p.x");
        ws.AddFile("/proj/a.lua", "return require('b')");
        ws.AddFile("/proj/b.lua", "return require('a')");
        ws.Analyze();
        ws.AddFile("/proj/b.lua", "return {x=1}");
        ws.AnalyzeFile("/proj/b.lua");
        Assert.Equal("integer", use.Model.FindSymbol("v").Type.DisplayName);
        ws.AddFile("/proj/b.lua", "return require('a')");
        ws.AnalyzeFile("/proj/b.lua");
        Assert.NotEqual("integer", use.Model.FindSymbol("v").Type.DisplayName);
    }

    [Fact]
    public void IncrementalBatchUpdatesBothBranches()
    {
        var ws = new Workspace(["/proj"]);
        var use = ws.AddFile("/proj/use.lua", "local a=require('a') local b=require('b') local x=a.x local y=b.y");
        ws.Analyze();
        ws.AddFile("/proj/a.lua", "return {x=1}");
        ws.AddFile("/proj/b.lua", "return {y='ok'}");
        ws.AnalyzeFile("/proj/a.lua");
        Assert.Equal("integer", use.Model.FindSymbol("x").Type.DisplayName);
        Assert.Equal("string", use.Model.FindSymbol("y").Type.DisplayName);
    }

    [Fact]
    public void IncrementalClassWithoutImport()
    {
        var ws = new Workspace(["/proj"]);
        var use = ws.AddFile("/proj/use.lua", "---@type Entry\nlocal p\nlocal x=p.x");
        ws.AddFile("/proj/types.lua", "---@class Entry\n---@field x integer\nlocal E={}");
        ws.Analyze();
        Assert.Equal("integer", use.Model.FindSymbol("x").Type.DisplayName);
        ws.AddFile("/proj/types.lua", "---@class Entry\n---@field x string\nlocal E={}");
        ws.AnalyzeFile("/proj/types.lua");
        Assert.Equal("string", use.Model.FindSymbol("x").Type.DisplayName);
        ws.RemoveFile("/proj/types.lua");
        ws.AnalyzeFile("/proj/types.lua");
        Assert.Null(ws.Symbols.FindClass("Entry"));
        Assert.NotEqual("string", use.Model.FindSymbol("x").Type.DisplayName);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PathFallbackTracksRootPriorityAcrossEdits(bool reverse)
    {
        var ws = new Workspace(["/first", "/second"], patterns: ["?.lua", "?/init.lua"]);
        var main = ws.AddFile("/first/use.lua", "local a=require('lib') local v=a.x");
        void AddFirst() => ws.AddFile("/first/lib/init.lua", "return {x=1}", "firstAlias");
        void AddSecond() => ws.AddFile("/second/lib.lua", "return {x='text'}", "secondAlias");
        if (reverse) { AddSecond(); AddFirst(); } else { AddFirst(); AddSecond(); }
        ws.Analyze();
        Assert.Same(ws.FindFile("/first/lib/init.lua"), ws.FindModule("lib"));
        Assert.True(ws.RemoveFile("/first/lib/init.lua"));
        ws.AnalyzeFile("/first/lib/init.lua");
        Assert.Same(ws.FindFile("/second/lib.lua"), ws.FindModule("lib"));
        Assert.Equal("string", main.Model.FindSymbol("v").Type.DisplayName);
        AddFirst();
        ws.AnalyzeFile("/first/lib/init.lua");
        Assert.Same(ws.FindFile("/first/lib/init.lua"), ws.FindModule("lib"));
        Assert.Equal("integer", main.Model.FindSymbol("v").Type.DisplayName);
    }

    [Fact]
    public void IncrementalRootFallback()
    {
        var ws = new Workspace(["/first", "/second"]);
        var main = ws.AddFile("/first/use.lua", "local a=require('lib') local v=a.x");
        var first = ws.AddFile("/first/lib.lua", "return {x=1}");
        var other = ws.AddFile("/second/lib.lua", "return {x='text'}");
        ws.Analyze();
        Assert.Same(first, ws.FindModule("lib"));
        Assert.True(ws.RemoveFile(first.Path));
        Assert.False(ws.RemoveFile(first.Path));
        ws.AnalyzeFile(first.Path);
        Assert.Same(other, ws.FindModule("lib"));
        Assert.Equal("string", main.Model.FindSymbol("v").Type.DisplayName);
    }

    [Fact]
    public void ReplaceModuleNameInvalidatesConsumer()
    {
        var ws = new Workspace(["/proj"]);
        ws.AddFile("/proj/provider.lua", "return 1", "old");
        ws.AddFile("/proj/main.lua", "return require('old')");
        ws.Analyze();
        var next = ws.AddFile("/proj/provider.lua", "return 'next'", "new");
        Assert.Null(ws.FindModule("old"));
        Assert.Same(next, ws.FindModule("new"));
        ws.AnalyzeFile(next.Path);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ModulePatternOrder(bool initFirst, bool reverse)
    {
        var ws = new Workspace(["/proj"], initFirst ? ["?/init.lua", "?.lua"] : ["?.lua", "?/init.lua"]);
        string[] paths = ["/proj/a.lua", "/proj/a/init.lua"];
        foreach (var path in reverse ? paths.Reverse() : paths) ws.AddFile(path, "return {}");
        Assert.Same(ws.FindFile(paths[initFirst ? 1 : 0]), ws.FindModule("a"));
    }

    [Theory]
    [InlineData("local proxy")]
    [InlineData("proxy")]
    public void ModuleAnnotationTracksExport(string name)
    {
        var ws = new Workspace(["/proj"]);
        var use = ws.AddFile("/proj/use.lua", "---@module 'src'\n" + name + "={}\nlocal value=proxy.x");
        ws.AddFile("/proj/src.lua", "return {x=1}");
        ws.Analyze();
        Assert.IsType<ModuleType>(use.Model.FindSymbol("proxy").Type);
        Assert.Equal("integer", use.Model.FindSymbol("value").Type.DisplayName);
    }

    [Fact]
    public void RequireResolvesReturnedClass()
    {
        var ws = new Workspace(["/proj"]);
        ws.AddFile("/proj/mod.lua", """
            ---@class Point
            ---@field x number
            local M = {}
            return M
            """);
        var main = ws.AddFile("/proj/main.lua", """
            local M = require("mod")
            """);
        ws.Analyze();

        var symbol = main.Model.FindSymbol("M");
        Assert.NotNull(symbol);
        Assert.NotNull(ws.FindModule("mod"));
        Assert.Equal("Point", symbol!.Type.DisplayName);
    }

    [Fact]
    public void RequireResolvesReturnedAliasAndNamedType()
    {
        var ws = new Workspace(["/proj"]);
        ws.AddFile("/proj/id.lua", """
            ---@alias Id string | integer
            ---@type Id
            local v = 1
            return v
            """);
        var main = ws.AddFile("/proj/main.lua", """
            local v = require("id")
            """);
        ws.Analyze();

        Assert.Equal("Id", main.Model.FindSymbol("v")!.Type.DisplayName);
    }

    [Fact]
    public void InitLuaModule()
    {
        var ws = new Workspace(["/proj"]);
        ws.AddFile("/proj/pkg/init.lua", "return 'ok'");
        var main = ws.AddFile("/proj/main.lua", "local x = require('pkg')");
        ws.Analyze();

        Assert.Equal("string", main.Model.FindSymbol("x")!.Type.DisplayName);
    }

    [Fact]
    public void NestedModulePath()
    {
        var ws = new Workspace(["/proj"]);
        ws.AddFile("/proj/a/b.lua", "return 1");
        var main = ws.AddFile("/proj/main.lua", "local n = require('a.b')");
        ws.Analyze();

        Assert.Equal("integer", main.Model.FindSymbol("n")!.Type.DisplayName);
    }

    [Fact]
    public void UnresolvedRequireDiagnostic()
    {
        var emmyrc = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string>() };
        var ws = new Workspace(["/proj"], analyzerConfig: emmyrc);
        ws.AddFile("/proj/main.lua", "local x = require('missing')");
        ws.Analyze();

        Assert.Contains(ws.Diagnostics, d => d.Code == "unresolved-require" && d.Message.Contains("missing"));
    }

    [Fact]
    public void DefaultEmmyrcSuppressesUnresolvedRequire()
    {
        var ws = new Workspace(["/proj"]);
        ws.AddFile("/proj/main.lua", "local x = require('missing')");
        ws.Analyze();
        Assert.DoesNotContain(ws.Diagnostics, d => d.Code == "unresolved-require");
    }

    [Fact]
    public void ModuleMapStripsGameScriptsPrefix()
    {
        var ws = new Workspace(["D:/work/LuaScripts/GameScripts"]);
        Assert.Equal("Battle.Foo", ws.InferModuleName("D:/work/LuaScripts/GameScripts/Battle/Foo.lua"));
    }

    [Fact]
    public void IgnoreGlobsSkipCfg()
    {
        Assert.True(AnalyzerConfig.Default.ShouldIgnore("D:/LuaScripts/GameScripts/Cfg.lua"));
        Assert.True(AnalyzerConfig.Default.ShouldIgnore("D:/LuaScripts/.svn/x.lua"));
        Assert.False(AnalyzerConfig.Default.ShouldIgnore("D:/LuaScripts/GameScripts/Battle/Foo.lua"));
    }

    [Fact]
    public void ModuleNameFromRelativePath()
    {
        var ws = new Workspace(["D:/work/game"]);
        Assert.Equal("lib.foo", ws.InferModuleName("D:/work/game/lib/foo.lua"));
        Assert.Equal("lib.foo", ws.InferModuleName("D:/work/game/lib/foo/init.lua"));
    }
}
