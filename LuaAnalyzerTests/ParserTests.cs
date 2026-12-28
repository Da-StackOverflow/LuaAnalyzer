using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Tests;

public class ParserTests
{
    [Fact]
    public void ParsesFunctionAndReturn()
    {
        const string code = """
            function foo(a, b)
                return a + b
            end
            """;

        var tree = LuaParser.Parse(code);
        var dump = tree.Root.Dump(0);
        Assert.Contains("FuncStat", dump);
        Assert.Contains("ReturnStat", dump);
        Assert.Contains("BinaryExpr", dump);
        Assert.False(tree.HasSyntaxErrors);
    }

    [Fact]
    public void RecoversFromMissingEnd()
    {
        const string code = """
            function foo(a, b)
                return a + b
            """;

        var tree = LuaParser.Parse(code);
        Assert.Contains(tree.Errors, e => e.Message.Contains("end"));
        Assert.Contains("FuncStat", tree.Root.Dump(0));
    }

    [Fact]
    public void ParsesLocalAssignAndCall()
    {
        const string code = """
            local a, b = 1, 2
            print(a + b)
            """;

        var dump = LuaParser.Parse(code).Root.Dump(0);
        Assert.Contains("LocalStat", dump);
        Assert.Contains("CallExprStat", dump);
        Assert.DoesNotContain("RequireCallExpr", dump);
    }

    [Fact]
    public void ParsesIfWhileFor()
    {
        const string code = """
            if a then
              while b do
                for i = 1, 10 do
                  break
                end
              end
            elseif c then
            else
            end
            """;

        var dump = LuaParser.Parse(code).Root.Dump(0);
        Assert.Contains("IfStat", dump);
        Assert.Contains("WhileStat", dump);
        Assert.Contains("ForStat", dump);
        Assert.Contains("ElseIfClauseStat", dump);
        Assert.Contains("ElseClauseStat", dump);
    }

    [Fact]
    public void ParsesGenericForAndTable()
    {
        const string code = "for k, v in pairs({a = 1, 2}) do end";
        var dump = LuaParser.Parse(code).Root.Dump(0);
        Assert.Contains("ForRangeStat", dump);
        Assert.Contains("TableObjectExpr", dump);
    }

    [Fact]
    public void ParsesRequireAsSpecialCall()
    {
        const string code = "require 'mod'";
        var dump = LuaParser.Parse(code).Root.Dump(0);
        Assert.Contains("RequireCallExpr", dump);
    }

    [Fact]
    public void ParsesEmptyFile()
    {
        var tree = LuaParser.Parse("");
        Assert.Equal(LuaSyntaxKind.Chunk, tree.Root.SyntaxKind);
        Assert.False(tree.HasSyntaxErrors);
    }

    [Fact]
    public void IncompleteIndexKeepsTree()
    {
        const string code = """
            function MyClass:Test1(data)
                if self.nId == 123 and self. then
                end
                print("Test1")
            end
            """;

        var dump = LuaParser.Parse(code).Root.Dump(0);
        Assert.Contains("FuncStat", dump);
        Assert.Contains("IfStat", dump);
    }

    [Theory]
    [InlineData("do a(): end")]
    [InlineData("if true then a(): else end")]
    [InlineData("if true then a(): elseif false then end")]
    [InlineData("repeat a(): until true")]
    [InlineData("if a(): then end")]
    [InlineData("while a(): do end")]
    [InlineData("for i = a():, 10 do end")]
    [InlineData("for i = 1, a(): do end")]
    [InlineData("for _, v in a(): do end")]
    [InlineData("local x = (a():)")]
    [InlineData("local x = { a(): }")]
    [InlineData("local x = t[a():]")]
    public void IncompleteColonIndexEndsAtColon(string code)
    {
        var root = LuaParser.Parse(code).Root;
        var colon = code.IndexOf(':');
        Assert.Contains(root.Descendants(), node =>
            node.SyntaxKind == LuaSyntaxKind.IndexExpr &&
            node.Range.Start <= colon &&
            node.Range.Start + node.Range.Length == colon + 1);
        Assert.Equal(code, root.GetText());
    }

    [Fact]
    public void LocalConstAttributeLua54()
    {
        const string code = "local a <const> = 1";
        var tree = LuaParser.Parse(code, new ParserConfig(LuaLanguageLevel.Lua54));
        Assert.Contains("Attribute", tree.Root.Dump(0));
        Assert.DoesNotContain(tree.Errors, e => e.Message.Contains("not supported"));
    }
}
