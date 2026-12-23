using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Tests;

public class DocParserTests
{
    private static string Dump(string code) => LuaParser.Parse(code).Root.Dump(0);

    [Fact]
    public void ParsesClassParamReturn()
    {
        const string code = """
            ---@class Foo : Bar
            ---@field x integer
            ---@param a string
            ---@return number
            function f(a) end
            """;

        var dump = Dump(code);
        Assert.Contains("DocTagClass", dump);
        Assert.Contains("DocTagField", dump);
        Assert.Contains("DocTagParam", dump);
        Assert.Contains("DocTagReturn", dump);
        Assert.Contains("TypeName", dump);
    }

    [Fact]
    public void ParsesAliasUnionAndFun()
    {
        const string code = """
            ---@alias Id string | integer
            ---@type fun(a: string): boolean
            local f
            """;

        var dump = Dump(code);
        Assert.Contains("DocTagAlias", dump);
        Assert.Contains("TypeBinary", dump);
        Assert.Contains("TypeFun", dump);
        Assert.Contains("DocTagType", dump);
    }

    [Fact]
    public void ParsesGenericClass()
    {
        const string code = "---@class Array<T>";
        var dump = Dump(code);
        Assert.Contains("DocTagClass", dump);
        Assert.Contains("DocGenericDeclareList", dump);
        Assert.Contains("DocGenericParameter", dump);
    }

    [Fact]
    public void ParsesEnumAndSee()
    {
        const string code = """
            ---@enum Color
            ---| "red"
            ---| "blue"
            ---@see Color#red
            """;

        var dump = Dump(code);
        Assert.Contains("DocTagEnum", dump);
        Assert.Contains("DocEnumField", dump);
        Assert.Contains("DocTagSee", dump);
    }

    [Fact]
    public void ParsesTableObjectType()
    {
        const string code = "---@type { x: number, y: string }";
        var dump = Dump(code);
        Assert.Contains("TypeObject", dump);
        Assert.Contains("DocObjectField", dump);
    }

    [Fact]
    public void ParsesOverloadCastDiagnostic()
    {
        const string code = """
            ---@overload fun(a: number): string
            ---@cast a string
            ---@diagnostic disable: unused-local
            local a
            """;

        var dump = Dump(code);
        Assert.Contains("DocTagOverload", dump);
        Assert.Contains("DocTagCast", dump);
        Assert.Contains("DocTagDiagnostic", dump);
    }

    [Fact]
    public void OrdinaryCommentIsDescription()
    {
        const string code = """
            --- hello world
            local x = 1
            """;

        var dump = Dump(code);
        Assert.Contains("Comment", dump);
        Assert.Contains("DocDescription", dump);
        Assert.DoesNotContain("DocTagClass", dump);
    }
}
