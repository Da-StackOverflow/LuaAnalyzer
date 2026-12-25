using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class ClassMemberTests
{
    [Theory]
    [InlineData("Box<string>", "string")]
    [InlineData("Box<integer>", "integer")]
    [InlineData("Child<string>", "string[]")]
    [InlineData("Leaf", "integer[]")]
    [InlineData("Override", "boolean")]
    public void Resolve(string receiver, string expected)
    {
        var src = "---@class Box<T>\n---@field value T\n---@class Child<U>: Box<U[]>\n---@class Leaf: Child<integer>\n---@class Override: Leaf\n---@field value boolean\n---@type " + receiver + "\nlocal x\nlocal y=x.value";
        var m = SemanticModel.Analyze(src);
        Assert.Equal(expected, m.FindSymbol("y").Type.DisplayName);
    }

    [Theory]
    [InlineData("---@class A: A", 1)]
    [InlineData("---@class A: B\n---@class B: A\n---@class C: A", 2)]
    [InlineData("---@class A: B\n---@class B", 0)]
    public void Cycles(string source, int count)
    {
        Assert.Equal(count, SemanticModel.Analyze(source).Diagnostics.Count(d => d.Code == "circle-doc-class"));
    }
}
