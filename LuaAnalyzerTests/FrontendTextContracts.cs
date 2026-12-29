using LuaAnalyzer.Parser;
using LuaAnalyzer.Analysis;
using System.Text;
namespace LuaAnalyzer.Tests;
public class FrontendTextContracts
{
    [Fact] public void ReaderState()
    {
        var r=new Reader("Hello");Assert.Equal('H',r.CurrentChar);Assert.Equal('e',r.PeekNextChar);Assert.False(r.IsEof);
        r.Bump();Assert.Equal('e',r.CurrentChar);Assert.Equal("H",r.CurrentText);Assert.Equal(new SourceRange(0,1),r.CurrentRange);
        r.ResetBuff();Assert.False(r.IsStartOfLine);Assert.False(r.IsEof);Assert.Equal('e',r.CurrentChar);r.Bump();Assert.Equal(new SourceRange(1,1),r.CurrentRange);
        r.EatTillEnd();Assert.True(r.IsEof);
        r=new Reader("aaaHello");Assert.Equal(3,r.EatWhen('a'));Assert.Equal('H',r.CurrentChar);Assert.Equal("aaa",r.CurrentText);
        r=new Reader("12345Hello");Assert.Equal(5,r.EatWhile(char.IsDigit));Assert.Equal('H',r.CurrentChar);
    }
    [Theory][InlineData(1,3,4)][InlineData(2,4,17)][InlineData(3,0,21)]
    public void Coordinates(int line,int col,int bytes)
    {
        const string s="\n--hihii\n--你好啊\n--aiaiai\n--1231313 好了好了\n        ";var index=LineIndex.Parse(s);int offset=index.GetOffset(line,col,s);
        Assert.Equal(bytes,Encoding.UTF8.GetByteCount(s.AsSpan(0,offset)));Assert.Equal((line,col),index.GetLineCol(offset,s).Value);
    }
    [Theory][InlineData("'\\\n        aaa'","\n        aaa")][InlineData("'\\z\n        aaa'","aaa")]
    public void Multiline(string text,string expected)=>Assert.Equal(expected,LuaTokenValues.String(text));
    [Fact] public void CommentLex()
    {
        const string s="-- comment";var lexer=new LuaDocLexer(s);lexer.Reset(LuaTokenKind.TkShortComment,new(0,s.Length));
        Assert.Equal(LuaTokenKind.TkNormalStart,lexer.Lex());Assert.Equal(LuaTokenKind.TkDocTrivia,lexer.Lex());var r=lexer.CurrentTokenRange;Assert.Equal(" comment",s[r.Start..r.End]);
    }
    [Theory][InlineData("{@link Widget.value}")][InlineData(":lua:obj:`Widget.value`")][InlineData("{lua:obj}`Widget.value`")]
    public void Reference(string markup)
    {
        var text="---@class Widget\n---@field value number\nlocal w={}\n--- "+markup+"\nlocal b";
        var target=new LanguageService(new Workspace()).GotoDefinitionInText(text,text.LastIndexOf("value",StringComparison.Ordinal)+2,"sample.lua");
        Assert.NotNull(target);Assert.Equal(text.IndexOf("value",StringComparison.Ordinal),target.Range.Start);
    }
    [Theory][InlineData("","da39a3ee5e6b4b0d3255bfef95601890afd80709")][InlineData("abc","a9993e364706816aba3e25717850c26c9cd0d89d")][InlineData("The quick brown fox jumps over the lazy dog","2fd4e1c67a2d28fced849ee1bb76e7391b93eb12")]
    public void HashVectors(string input,string expected)=>Assert.Equal(expected,Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(input))));
    [Fact] public void BlobVector()=>Assert.Contains("index e69de29bb2d1d6434b8b29ae775ad8c2e48c5391..ce013625030ba8dba906f756967f9e9ca394464a 100644",UnifiedDiff.Render("x","","hello\n"));
    [Fact] public void Diff()
    {
        string Diff(bool color=false,bool inline=false)=>UnifiedDiff.Render("src/test.lua","local x=1\n","local x = 1\n",3,color,inline);
        var d=Diff();Assert.StartsWith("diff --git a/src/test.lua b/src/test.lua\n",d);Assert.Contains("--- a/src/test.lua\n+++ b/src/test.lua\n@@ -1 +1 @@\n-local x=1\n+local x = 1\n",d);
        Assert.DoesNotContain("\u001b[",d);Assert.DoesNotContain("[-",d);Assert.DoesNotContain("{+",d);
        var c=Diff(true);Assert.Contains("\u001b[",c);Assert.DoesNotContain("[-",c);Assert.DoesNotContain("{+",c);Assert.DoesNotContain("1;4;91",c);Assert.DoesNotContain("1;4;92",c);
        Assert.Contains("1;4;91",Diff(true,true));Assert.Contains("1;4;92",Diff(true,true));
        Assert.Contains("@@ -2 +2 @@",UnifiedDiff.Render(null,"a\nb\n","a\nc\n",0));Assert.DoesNotContain("@@ -2,1 +2,1 @@",UnifiedDiff.Render(null,"a\nb\n","a\nc\n",0));
        Assert.Contains("\\ No newline at end of file",UnifiedDiff.Render(null,"a\nb","a\nc"));Assert.Empty(UnifiedDiff.Render("src/test.lua","x","x"));Assert.Empty(UnifiedDiff.Render(null,"a\r\nb\r\n","a\nb\n"));
        Assert.Contains("@@ -0,0 +1 @@",UnifiedDiff.Render(null,"line1\nline2\n","NEW\nline1\nline2\n",0));Assert.Contains("@@ -1 +0,0 @@",UnifiedDiff.Render(null,"NEW\nline1\nline2\n","line1\nline2\n",0));
        Assert.DoesNotContain("index ",UnifiedDiff.Render(null,"local x=1\n","local x = 1\n"));
        string Blob(string content)=>Convert.ToHexStringLower(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes($"blob {Encoding.UTF8.GetByteCount(content)}\0"+content)));
        Assert.Contains("index "+Blob("local x=1\n")+".."+Blob("local x = 1\n")+" 100644",d);
    }
}
