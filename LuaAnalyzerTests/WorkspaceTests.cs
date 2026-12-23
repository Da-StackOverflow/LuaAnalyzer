using LuaAnalyzer.Analysis;

namespace LuaAnalyzer.Tests;

public class WorkspaceTests
{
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
        var emmyrc = new Emmyrc { DisabledDiagnostics = new HashSet<string>() };
        var ws = new Workspace(["/proj"], emmyrc: emmyrc);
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
        Assert.True(Emmyrc.Default.ShouldIgnore("D:/LuaScripts/GameScripts/Cfg.lua"));
        Assert.True(Emmyrc.Default.ShouldIgnore("D:/LuaScripts/.svn/x.lua"));
        Assert.False(Emmyrc.Default.ShouldIgnore("D:/LuaScripts/GameScripts/Battle/Foo.lua"));
    }

    [Fact]
    public void ModuleNameFromRelativePath()
    {
        var ws = new Workspace(["D:/work/game"]);
        Assert.Equal("lib.foo", ws.InferModuleName("D:/work/game/lib/foo.lua"));
        Assert.Equal("lib.foo", ws.InferModuleName("D:/work/game/lib/foo/init.lua"));
    }
}
