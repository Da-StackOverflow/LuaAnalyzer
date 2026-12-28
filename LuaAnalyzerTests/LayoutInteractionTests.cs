using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class LayoutInteractionTests
{
    [Theory]
    [InlineData("if ready then go() else stop() end\n","if ready then\n    go()\nelse\n    stop()\nend\n")]
    [InlineData("if ok then go() end\n","if ok then go() end\n")]
    [InlineData("---@class Pet\nlocal p = { age = 1 }\n","---@class Pet\nlocal p = {\n    age = 1\n}\n")]
    [InlineData("---@type table < string, number >\nlocal ages\n","---@type table<string, number>\nlocal ages\n")]
    [InlineData("---@type fun( n : number ) : string\nlocal render\n","---@type fun(n: number): string\nlocal render\n")]
    [InlineData("---@type 'a, b: c' | string\nlocal value\n","---@type 'a, b: c' | string\nlocal value\n")]
    [InlineData("---@alias Choice\n---|>'x'\n---|+'y'\n","---@alias Choice\n--- |> 'x'\n--- |+ 'y'\n")]
    [InlineData("run(function ()\n    work()\nend)\n","run(function ()\n    work()\nend)\n")]
    [InlineData("local n = value--[[note]] + 3\n","local n = value--[[note]] + 3\n")]
    [InlineData("-- fmt: off\nif x then a() else b() end\n-- fmt: on\n","-- fmt: off\nif x then a() else b() end\n-- fmt: on\n")]
    [InlineData("-- fmt: off\n---@type table < string, number >\nlocal x=1 --keep\n-- fmt: on\n---@type table < string, number >\nlocal y=2\n","-- fmt: off\n---@type table < string, number >\nlocal x=1 --keep\n-- fmt: on\n---@type table<string, number>\nlocal y = 2\n")]
    [InlineData("-- fmt: off\nlocal a={\n    1,\n    2\n}\n-- fmt: on\nlocal b = {\n    3,\n    4\n}\n","-- fmt: off\nlocal a={\n    1,\n    2\n}\n-- fmt: on\nlocal b = { 3, 4 }\n")]
    [InlineData("local marker = \"fmt: off\"\nlocal a = { 1, }\n","local marker = \"fmt: off\"\nlocal a = { 1 }\n")]
    public void PreserveSemantics(string source,string expected) => NestedArguments(120,source,expected);

    [Theory]
    [InlineData("builder.new()\n    .setName(\"test\") -- 222\n    .setVersion(\"1.0.0\") -- 333\n","builder.new()\n    .setName(\"test\") -- 222\n    .setVersion(\"1.0.0\") -- 333\n")]
    [InlineData("builder.new()\n -- nofowo\n    .setName(\"test\", function()\n        return \"1.0.0\" + 1\n    end).setVersion(\"1.0.0\", function()\n        return \"1.0.0\" + 1\n    end) -- 333\n","builder.new()\n    -- nofowo\n    .setName(\"test\", function ()\n        return \"1.0.0\" + 1\n    end).setVersion(\"1.0.0\", function ()\n        return \"1.0.0\" + 1\n    end) -- 333\n")]
    [InlineData("local result = builder.new()\n:reset()\n","local result = builder.new()\n    :reset()\n")]
    public void ExplicitChainComments(string source,string expected) => NestedArguments(120,source,expected);

    [Theory]
    [InlineData("foo(\na,\n-- tail\n)\n","foo(\na,\n-- tail\n)\n")]
    [InlineData("local f = function(\na,\n-- tail\n)\n    return a\nend\n","local f = function(\na,\n-- tail\n)\n    return a\nend\n")]
    [InlineData("local t = {\na=1,\n-- tail\n}\n","local t = {\n    a = 1\n    -- tail\n}\n")]
    public void ClosingComments(string source,string expected) => NestedArguments(120,source,expected);

    [Fact]
    public void NestedTrailingSeparatorBeforeComment()
    {
        var layout=FormatterSettings.RustDefaults.Layout with { TableSeparator=LuaFormatter.Separator.Always };
        const string source="local t = {\n    inner = {\n        x = 1 -- note\n        ,\n    }\n}\n";
        const string expected="local t = {\n    inner = {\n        x = 1, -- note\n    },\n}\n";
        var actual=LuaFormatter.Format(source,layout:layout);
        Assert.Equal(expected,actual);
        Assert.Empty(LuaFormatter.Edits(actual,layout:layout));
    }

    [Theory]
    [InlineData(40,"test(1, \"hello\", function()\n        return 1, 2, 34\n    end, 4, 5, 6, 7, 8, 9, 10)\n","test(1, \"hello\", function ()\n    return 1, 2, 34\nend, 4, 5, 6, 7, 8, 9, 10\n)\n")]
    [InlineData(120,"table.sort({ 3, 1, 2 }, function(a, b)\n        return a < b\n    end)\n","table.sort({ 3, 1, 2 }, function (a, b)\n    return a < b\nend)\n")]
    [InlineData(120,"run({\n    value = {\n        1, -- keep\n        2\n    }\n})\n","run({\n    value = {\n        1, -- keep\n        2\n    }\n})\n")]
    [InlineData(28,"check(function()\n    return not not k3\nend, 'LOADTRUE', 'RETURN1', 'EXTRA')\n","check(function ()\n    return not not k3\nend,\n    'LOADTRUE', 'RETURN1',\n    'EXTRA')\n")]
    [InlineData(28,"test(1, \"hello\", function()\n        return 1, 2, 34\n    end, 4, 5, 6, 7, 8, 9, 10)\n","test(\n    1,\n    \"hello\",\n    function ()\n        return 1, 2, 34\n    end,\n    4,\n    5,\n    6,\n    7,\n    8,\n    9,\n    10\n)\n")]
    public void NestedArguments(int limit,string source,string expected)
    {
        var settings=FormatterSettings.RustDefaults;
        var actual=LuaFormatter.Format(source,maxLineWidth:limit,layout:settings.Layout);
        Assert.Equal(expected,actual);
        Assert.Empty(LuaFormatter.Edits(actual,maxLineWidth:limit,layout:settings.Layout));
    }
}
