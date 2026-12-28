using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Tests;

public class LexerTests
{
    [Theory]
    [InlineData("\U00010400name", LuaTokenKind.TkName)]
    [InlineData("name²", LuaTokenKind.TkName)]
    [InlineData("\U0001F600", LuaTokenKind.TkUnknown)]
    public void TokenizesWholeUnicodeScalars(string source, LuaTokenKind expected)
    {
        var token = Assert.Single(new LuaLexer(source, LexerConfig.Default).Tokenize());
        Assert.Equal(expected, token.Kind);
        Assert.Equal(new SourceRange(0, source.Length), token.Range);
    }

    [Theory]
    [InlineData("'abc","def'",LuaTokenKind.TkString)]
    [InlineData("\"abc","def\"",LuaTokenKind.TkString)]
    [InlineData("[[abc","def]]",LuaTokenKind.TkLongString)]
    [InlineData("[==[abc","]=]def]==]",LuaTokenKind.TkLongString)]
    [InlineData("--[[abc","def]]",LuaTokenKind.TkLongComment)]
    [InlineData("--[=[abc","#def]=]",LuaTokenKind.TkLongComment)]
    public void ResumeLexing(string start,string end,LuaTokenKind kind)
    {
        var lexer=new LuaLexer(start,LexerConfig.Default);
        Assert.Equal(kind,Assert.Single(lexer.Tokenize()).Kind);
        var state=lexer.State;
        Assert.NotEqual(LexerState.Normal,state);
        Assert.Empty(lexer.ContinueWithNewReader(new Reader("")));
        Assert.Equal(state,lexer.State);
        var text=start+end+"+1";
        Reader Tail()=>Reader.FromRange(text,new SourceRange(start.Length,end.Length+2));
        var restored=new LuaLexer(Tail(),state,LexerConfig.Default);
        var tokens=lexer.ContinueWithNewReader(Tail());
        Assert.Equal(restored.Tokenize(),tokens);
        Assert.Equal(new[]{kind,LuaTokenKind.TkPlus,LuaTokenKind.TkInt},tokens.Select(t=>t.Kind));
        Assert.Equal(new SourceRange(start.Length,end.Length),tokens[0].Range);
        Assert.Equal(LexerState.Normal,lexer.State);
    }

    [Fact]
    public void UnconsumedInputIsPreserved()
    {
        var lexer=new LuaLexer("return",LexerConfig.Default);
        Assert.Throws<InvalidOperationException>(()=>lexer.ContinueWithNewReader(new Reader("1")));
        Assert.Equal(LuaTokenKind.TkReturn,Assert.Single(lexer.Tokenize()).Kind);
    }

    [Fact]
    public void TokenizesBasicLua()
    {
        const string text = "local a = 1\nprint(a + 2.0)";
        var lexer = new LuaLexer(text, LexerConfig.Default);
        var kinds = lexer.Tokenize().Select(t => t.Kind).ToArray();

        Assert.Equal(
        [
            LuaTokenKind.TkLocal, LuaTokenKind.TkWhitespace, LuaTokenKind.TkName,
            LuaTokenKind.TkWhitespace, LuaTokenKind.TkAssign, LuaTokenKind.TkWhitespace,
            LuaTokenKind.TkInt, LuaTokenKind.TkEndOfLine, LuaTokenKind.TkName,
            LuaTokenKind.TkLeftParen, LuaTokenKind.TkName, LuaTokenKind.TkWhitespace,
            LuaTokenKind.TkPlus, LuaTokenKind.TkWhitespace, LuaTokenKind.TkFloat,
            LuaTokenKind.TkRightParen,
        ], kinds);
    }

    [Fact]
    public void ShebangIsAToken()
    {
        const string text = "#!/usr/bin/env lua\nlocal x = 1";
        var tokens = new LuaLexer(text, LexerConfig.Default).Tokenize();
        Assert.Equal(LuaTokenKind.TkShebang, tokens[0].Kind);
        Assert.Equal("#!/usr/bin/env lua", text.Substring(tokens[0].Range.Start, tokens[0].Range.Length));
    }

    [Fact]
    public void LongStringAndComment()
    {
        const string text = "a = [[hello]] --[[c]]";
        var kinds = new LuaLexer(text, LexerConfig.Default).Tokenize().Select(t => t.Kind).ToArray();
        Assert.Contains(LuaTokenKind.TkLongString, kinds);
        Assert.Contains(LuaTokenKind.TkLongComment, kinds);
    }

    [Fact]
    public void HexAndExpFloat()
    {
        const string text = "0x1.2p3 1.2e-3";
        var kinds = new LuaLexer(text, LexerConfig.Default).Tokenize()
            .Where(t => t.Kind is not (LuaTokenKind.TkWhitespace or LuaTokenKind.TkEndOfLine))
            .Select(t => t.Kind)
            .ToArray();
        Assert.Equal([LuaTokenKind.TkFloat, LuaTokenKind.TkFloat], kinds);
    }

    [Fact]
    public void BinaryIntegerNeedsLuaJit()
    {
        const string text = "0b1010";
        var defaultKinds = new LuaLexer(text, LexerConfig.Default).Tokenize().Select(t => t.Kind).ToArray();
        Assert.Equal([LuaTokenKind.TkInt, LuaTokenKind.TkName], defaultKinds);

        var jit = new LexerConfig(LuaLanguageLevel.LuaJit);
        var jitKinds = new LuaLexer(text, jit).Tokenize().Select(t => t.Kind).ToArray();
        Assert.Equal([LuaTokenKind.TkInt], jitKinds);
    }

    [Fact]
    public void ConcatDotsAndDot()
    {
        const string text = "a.b .. c ...";
        var kinds = new LuaLexer(text, LexerConfig.Default).Tokenize()
            .Where(t => t.Kind != LuaTokenKind.TkWhitespace)
            .Select(t => t.Kind)
            .ToArray();
        Assert.Equal(
        [
            LuaTokenKind.TkName, LuaTokenKind.TkDot, LuaTokenKind.TkName,
            LuaTokenKind.TkConcat, LuaTokenKind.TkName, LuaTokenKind.TkDots,
        ], kinds);
    }

    [Fact]
    public void UnfinishedStringReportsError()
    {
        var errors = new List<LuaParseError>();
        new LuaLexer("\"abc", LexerConfig.Default, errors).Tokenize();
        Assert.Contains(errors, e => e.Message.Contains("unfinished string"));
    }
}
