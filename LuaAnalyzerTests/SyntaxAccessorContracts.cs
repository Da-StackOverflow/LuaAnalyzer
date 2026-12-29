using LuaAnalyzer.Parser;
using LuaAnalyzer.Analysis;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Tests;
public class SyntaxAccessorContracts
{
    [Fact] public void Owners()
    {
        const string code="-- 1 comment\nlocal t = 123 -- 2 comment\n\nlocal c = {\n    aa = 1123, -- 3 comment\n    bb = 123, --[[4 comment]]\n    -- 5 comment\n    qi = 123,\n}";
        var comments=LuaParser.Parse(code).Root.Descendants().Where(n=>n.SyntaxKind==Comment).ToArray();
        Assert.Equal(Enumerable.Range(1,5).Select(i=>i+" comment"),comments.Select(n=>n.DescriptionText()));
        Assert.Equal(new[]{"local t = 123","local t = 123","aa = 1123","bb = 123","qi = 123"},comments.Select(n=>n.CommentOwner(code)?.GetText()));
    }
    [Theory][InlineData("---hello\n---world\n---      hihihi","hello\nworld\n      hihihi")]
    [InlineData("---Command-line arguments of Lua Standalone.\n---\n---[View documents](command:extension.lua.doc?[\"en-us/54/manual.html/pdf-arg\"])","Command-line arguments of Lua Standalone.\n\n[View documents](command:extension.lua.doc?[\"en-us/54/manual.html/pdf-arg\"])")]
    public void Description(string code,string expected)=>Assert.Equal(expected,LuaParser.Parse(code).Root.Descendants().First(n=>n.SyntaxKind==Comment).DescriptionText());
    [Fact] public void Prefix()
    {
        var root=LuaParser.Parse("---@type string --1\nlocal s\n").Root;
        var tokens=root.Descendants().SelectMany(n=>n.ChildTokens()).Where(t=>t.TokenKind is TkDocStart or TkDocLongStart or TkDocContinue or TkDocContinueOr or TkNormalStart).OrderBy(t=>t.Start);
        Assert.Equal(new[]{(TkDocStart,"---@"),(TkNormalStart,"--")},tokens.Select(t=>(t.TokenKind,t.Text)));
    }
    [Fact] public void Directives()
    {
        Assert.Equal("-- fmt: off\nlocal a=1\n-- fmt: on\nlocal b = 2\n",LuaFormatter.Format("-- fmt: off\nlocal a=1\n-- fmt: on\nlocal b=2\n"));
        Assert.Equal("--- fmt: off\nlocal a = 1\n",LuaFormatter.Format("--- fmt: off\nlocal a=1\n"));
    }
    [Fact] public void Generics()
    {
        var slots=LuaParser.Parse("---@class A<T = number>\n---@class B<T extends number = string>\n---@class C<const T, U>\n").Root.Descendants().Where(n=>n.SyntaxKind==DocGenericParameter).Select(n=>n.GenericParts()).ToArray();
        Assert.Equal(4,slots.Length);Assert.Null(slots[0].Constraint);Assert.Equal("number",slots[0].Default.GetText());Assert.Equal("number",slots[1].Constraint.GetText());Assert.Equal("string",slots[1].Default.GetText());Assert.Equal(("T",true),(slots[2].Name,slots[2].Constant));Assert.Equal(("U",false),(slots[3].Name,slots[3].Constant));
    }
    [Fact] public async Task Traversal()
    {
        var tree=LuaParser.Parse("local a = 1\nlocal b = 2\nprint(a + b)");var expected=tree.Root.Dump(0);
        var results=await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Task.Run(()=>tree.Root.Dump(0))));Assert.All(results,s=>Assert.Equal(expected,s));
    }
    [Theory][InlineData("function foo(a, b)\nreturn a + b\nend")][InlineData("function foo(a, b)\nreturn a + b")][InlineData("-- comment\nlocal t\n-- inline comment")]
    [InlineData("function f()\n-- hh\nlocal t\nend")][InlineData("local\n")][InlineData("JsonData.this[] = nil\n---@param key string\n---@return boolean\nlocal t")]
    [InlineData("--- yeysysf\n---@class Test\n--- oooo\n---@class Test2\n---\n---hhhh\n---@field a string")]
    public void RoundTrip(string code){var root=LuaParser.Parse(code).Root;Assert.Equal(code,root.GetText());Assert.NotEmpty(root.Dump(0));}
    [Fact] public void Levels()
    {
        Assert.Empty(LuaParser.Parse("if a ~= b then\nend",new(LuaLanguageLevel.Lua51,enableEmmyLuaDoc:false)).Errors);
        var config=new ParserConfig(LuaLanguageLevel.Lua54,enableEmmyLuaDoc:false);
        Assert.DoesNotContain(LuaParser.Parse("---@param key string\n---@return boolean\nlocal t",config).Root.Descendants(),n=>n.SyntaxKind==DocTagParam);
        Assert.Contains(LuaParser.Parse("function MyClass:Test1(data)\nif self.nId == 123 and self. then\nend\nprint('Test1')\nend",config).Root.Descendants(),n=>n.SyntaxKind==IfStat);
    }
    [Fact] public void Statements()
    {
        var root=LuaParser.Parse("local a = 123\nlocal b<const> = 123\nfunction f() end\nlocal t={}\nfunction t:aaa() end").Root;
        var first=root.Descendants().First(n=>n.SyntaxKind==LocalStat);Assert.Equal(new SourceRange(6,1),first.FirstChild(LocalName).Range);Assert.Equal(new SourceRange(10,3),first.FirstChild(LiteralExpr).Range);
        var attrib=root.Descendants().First(n=>n.SyntaxKind==LuaSyntaxKind.Attribute);Assert.Contains("const",attrib.GetText());Assert.Equal("b",attrib.Parent.NameText());
        Assert.Equal(new[]{"f","t.aaa"},root.Descendants().Where(n=>n.SyntaxKind==FuncStat).Select(n=>n.ChildNodes().First().AccessPath()));
        const string source="local a=1\nlocal b=2\nlocal function foo(x) return x+1 end\nfunction f() end\nlocal c=foo(a+b)\nif c>2 then print(c) elseif c==2 then else print('b') end\nfor i=1,10 do print(i) end\nfor i,v in ipairs({1,2,3}) do print(i,v) end\nwhile c<10 do c=c+1 end\nrepeat c=c-1 until c==0\n::ll::\ngoto ll\nlocal a=c['string']";
        var nodes=LuaParser.Parse(source).Root.DescendantsAndSelf().ToArray();
        foreach(var kind in new[]{Chunk,Block,LocalStat,AssignStat,CallExprStat,LabelStat,GotoStat,WhileStat,RepeatStat,IfStat,ElseIfClauseStat,ElseClauseStat,ForStat,ForRangeStat,FuncStat,LocalFuncStat,ReturnStat,NameExpr,IndexExpr,TableArrayExpr})Assert.Contains(nodes,n=>n.SyntaxKind==kind);
        foreach(var n in nodes.Where(n=>n.SyntaxKind is LabelStat or GotoStat))Assert.Equal("ll",n.FirstToken(TkName).Text);
        foreach(var n in nodes.Where(n=>n.SyntaxKind is ForStat or ForRangeStat or IfStat or WhileStat or RepeatStat))Assert.NotNull(n.FirstChild(Block));
        foreach(var n in nodes.Where(n=>n.SyntaxKind is FuncStat or LocalFuncStat))Assert.NotNull(n.FirstChild(ClosureExpr));
    }
}
