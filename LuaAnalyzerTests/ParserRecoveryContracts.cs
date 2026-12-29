using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using Xunit;
namespace LuaAnalyzer.Tests;
public class ParserRecoveryContracts
{
    [Theory]
    [InlineData("call.ddd()",CallExpr,"call.ddd")]
    [InlineData("call[1].aaa.bbb.ccc()",CallExpr,"call.1.aaa.bbb.ccc")]
    [InlineData("local a = name",NameExpr,"name")]
    [InlineData("local a = name.bbb.ccc",IndexExpr,"name.bbb.ccc")]
    [InlineData("local a = name[okok.yes]",IndexExpr,"name.[okok.yes]")]
    public void Access(string code,LuaSyntaxKind kind,string expected)=>Assert.Equal(expected,LuaParser.Parse(code).Root.Descendants().First(n=>n.SyntaxKind==kind).AccessPath());

    [Theory]
    [InlineData("do a(): end")][InlineData("if true then a(): else end")][InlineData("if true then a(): elseif false then end")]
    [InlineData("repeat a(): until true")][InlineData("if a(): then end")][InlineData("while a(): do end")]
    [InlineData("for i = a():, 10 do end")][InlineData("for i = 1, a(): do end")][InlineData("for _, v in a(): do end")]
    [InlineData("local x = (a():)")][InlineData("local x = { a(): }")][InlineData("local x = t[a():]")]
    public void Colon(string code)=>Assert.Contains(LuaParser.Parse(code).Root.Descendants(),n=>n.SyntaxKind==IndexExpr && n.FirstToken(LuaTokenKind.TkColon)!=null && code[n.End-1]==':');

    [Theory][InlineData("return 1, 2 x = 1",12)][InlineData("return; x = 1",8)]
    public void ReturnBoundary(string text,int start)
    {
        var e=Assert.Single(LuaParser.Parse(text).Errors);
        Assert.Equal((LuaParseErrorKind.SyntaxError,"expected end of block after return",start),(e.Kind,e.Message,e.Range.Start));
    }
    [Theory][InlineData("", "and")][InlineData(" and true", "or")]
    public void Conditional(string suffix,string keyword)
    {
        var text="---@type ExtendsHoverShape extends table"+suffix;
        var e=Assert.Single(LuaParser.Parse(text).Errors);
        Assert.Equal((LuaParseErrorKind.DocError,"expected \""+keyword+"\"",text.Length,0),(e.Kind,e.Message,e.Range.Start,e.Range.Length));
    }
    [Fact] public void Reserved()=>Assert.Contains(LuaParser.Parse("---@class A<const>").Errors,e=>e.Message=="Identifier expected. 'const' is a reserved word that cannot be used here.");
    [Fact] public void Cast()
    {
        var root=LuaParser.Parse("---@cast obj.a.b.c.d string").Root;
        var index=root.Descendants().First(n=>n.SyntaxKind==IndexExpr);
        Assert.Equal("obj.a.b.c.d",index.AccessPath());Assert.Contains("string",root.GetText());
    }
    [Theory][InlineData("do return end")][InlineData("---@alias Copy<T> { [K in keyof T]: T[K] }")][InlineData("")]
    public void Valid(string text){var tree=LuaParser.Parse(text);Assert.Empty(tree.Errors);Assert.Equal(text,tree.Root.GetText());}
    [Fact] public void Recover()
    {
        const string text="function MyClass:Test1(data)\n    if self.nId == 123 and self. then\n\n    end\n    print(\"Test1\")\nend";
        var tree=LuaParser.Parse(text);Assert.Equal(0,tree.RemainingMarkDepth);Assert.Equal(text,tree.Root.GetText());
        var kinds=tree.Root.Descendants().Select(n=>n.SyntaxKind).ToArray();Assert.Contains(FuncStat,kinds);Assert.Contains(IfStat,kinds);
    }
}
