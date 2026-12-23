using LuaAnalyzer.Analysis;

namespace LuaAnalyzer.Tests;

public class LanguageServiceTests
{
    private static LanguageService NewService()
    {
        var emmyrc = new Emmyrc { DisabledDiagnostics = new HashSet<string>() };
        var ws = new Workspace(["/proj"], emmyrc: emmyrc);
        ws.AddFile("/proj/point.lua", """
            ---@class Point
            ---@field x number
            ---@field y number
            local Point = {}
            return Point
            """);
        ws.AddFile("/proj/main.lua", """
            ---@type Point
            local p
            local M = require("point")
            """);
        ws.Analyze();
        return new LanguageService(ws);
    }

    [Fact]
    public void RequireGetsNamedClassNotPlainTable()
    {
        var ls = NewService();
        var main = ls.Workspace.FindFile("/proj/main.lua")!;
        Assert.Equal("Point", main.Model.FindSymbol("M")!.Type.DisplayName);
    }

    [Fact]
    public void CompletesClassFieldsOnDot()
    {
        var ls = NewService();
        const string text = """
            ---@type Point
            local p
            p.
            """;
        var items = ls.CompleteInText(text, text.Length);
        Assert.Contains(items, i => i.Label == "x");
        Assert.Contains(items, i => i.Label == "y");
    }

    [Fact]
    public void CompletesLocalsAndKeywords()
    {
        var ls = NewService();
        const string text = "local foo = 1\nfo";
        var items = ls.CompleteInText(text, text.Length);
        Assert.Contains(items, i => i.Label == "foo");
        Assert.Contains(items, i => i.Label == "for");
    }

    [Fact]
    public void CompletesCrossFileClassName()
    {
        var ls = NewService();
        const string text = "---@type Po";
        var items = ls.CompleteInText(text, text.Length);
        Assert.Contains(items, i => i.Label == "Point");
    }

    [Fact]
    public void GotoLocalDefinition()
    {
        var ls = NewService();
        const string text = """
            local foo = 1
            print(foo)
            """;
        var loc = ls.GotoDefinitionInText(text, text.LastIndexOf("foo", StringComparison.Ordinal));
        Assert.NotNull(loc);
        Assert.Equal("foo", loc!.Name);
        Assert.True(loc.Range.Start < text.LastIndexOf("foo", StringComparison.Ordinal));
    }

    [Fact]
    public void GotoClassDefinitionAcrossFiles()
    {
        var ls = NewService();
        const string text = "---@type Point\nlocal p";
        var loc = ls.GotoDefinitionInText(text, text.IndexOf("Point", StringComparison.Ordinal));
        Assert.NotNull(loc);
        Assert.Equal("Point", loc!.Name);
        Assert.Contains("point.lua", loc.FilePath.Replace('\\', '/'));
    }

    [Fact]
    public void GotoFieldDefinition()
    {
        var ls = NewService();
        const string text = """
            ---@type Point
            local p
            print(p.x)
            """;
        var loc = ls.GotoDefinitionInText(text, text.LastIndexOf('x'));
        Assert.NotNull(loc);
        Assert.Equal("x", loc!.Name);
    }

    [Fact]
    public void FuzzySubstringCompletion()
    {
        var ls = NewService();
        const string text = "---@type nt";
        var items = ls.CompleteInText(text, text.Length);
        Assert.Contains(items, i => i.Label == "Point");
    }

    [Fact]
    public void SelfCompletesClassFields()
    {
        var emmyrc = new Emmyrc { DisabledDiagnostics = new HashSet<string>() };
        var ws = new Workspace(["/proj"], emmyrc: emmyrc);
        ws.AddFile("/proj/point.lua", """
            ---@class Point
            ---@field x number
            ---@field y number
            local Point = {}
            function Point:Move()
            end
            return Point
            """);
        ws.Analyze();
        var ls = new LanguageService(ws);
        const string text = """
            ---@class Point
            ---@field x number
            function Point:Move()
                self.
            end
            """;
        var items = ls.CompleteInText(text, text.LastIndexOf('.') + 1);
        Assert.Contains(items, i => i.Label == "x");
    }

    [Fact]
    public void SignatureHelpOnCall()
    {
        var ls = NewService();
        const string text = """
            ---@param a string
            ---@param b integer
            local function foo(a, b) end
            foo(
            """;
        var help = ls.SignatureHelpInText(text, text.Length);
        Assert.NotNull(help);
        Assert.Contains("a: string", help!.Label);
        Assert.Equal(0, help.ActiveParameter);
    }

    [Fact]
    public void MergesClassFieldsFromTwoFiles()
    {
        var emmyrc = new Emmyrc { DisabledDiagnostics = new HashSet<string>() };
        var ws = new Workspace(["/proj"], emmyrc: emmyrc);
        ws.AddFile("/proj/a.lua", """
            ---@class User
            ---@field id integer
            """);
        ws.AddFile("/proj/b.lua", """
            ---@class User
            ---@field name string
            """);
        ws.Analyze();
        var ls = new LanguageService(ws);
        var fields = ls.Symbols.GetFields("User").Select(f => f.Name).ToHashSet();
        Assert.Contains("id", fields);
        Assert.Contains("name", fields);
    }
}
