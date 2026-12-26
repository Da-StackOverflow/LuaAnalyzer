namespace LuaAnalyzer.Parser;

public enum LuaDocParserState
{
    Normal,
    Mapped,
    Extends,
}

public sealed class LuaDocParser
{
    private readonly LuaParser _luaParser;
    private readonly IReadOnlyList<LuaTokenData> _tokens;
    public LuaDocLexer Lexer { get; }

    public bool LexerReaderNotEof => Lexer.CurrentReader is { IsEof: false };
    private LuaTokenKind _currentToken = LuaTokenKind.None;
    private SourceRange _currentTokenRange = SourceRange.Empty;
    private int _originTokenIndex;
    public LuaDocParserState State { get; set; } = LuaDocParserState.Normal;
    internal int ObjectFieldDepth { get; set; }

    private LuaDocParser(LuaParser luaParser, IReadOnlyList<LuaTokenData> tokens)
    {
        _luaParser = luaParser;
        _tokens = tokens;
        Lexer = new(luaParser.OriginText);
    }

    public static void Parse(LuaParser luaParser, IReadOnlyList<LuaTokenData> tokens)
    {
        var parser = new LuaDocParser(luaParser, tokens);
        if (tokens.Count > 0)
        {
            parser.Bump();
        }

        LuaDocGrammar.ParseComment(parser);
    }

    public LuaTokenKind CurrentToken => _currentToken;
    public SourceRange CurrentTokenRange => _currentTokenRange;
    public string OriginText => _luaParser.OriginText;
    public int MarkLevel => _luaParser.MarkLevel;

    public string CurrentTokenText
    {
        get
        {
            var range = _currentTokenRange;
            if (range.Length == 0 || range.Start + range.Length > OriginText.Length)
            {
                return string.Empty;
            }

            return OriginText.Substring(range.Start, range.Length);
        }
    }

    public Marker Mark(LuaSyntaxKind kind) => _luaParser.Mark(kind);

    public CompleteMarker Complete(Marker marker) => _luaParser.Complete(marker);

    public CompleteMarker Undo(Marker marker) => _luaParser.Undo(marker);

    public Marker Precede(CompleteMarker completed, LuaSyntaxKind kind) => _luaParser.Precede(completed, kind);

    public void SetKind(Marker marker, LuaSyntaxKind kind) => _luaParser.SetKind(marker, kind);

    public void PushNodeEnd() => _luaParser.PushNodeEnd();

    public void PushError(string message, SourceRange range = default) =>
        _luaParser.Errors.Add(LuaParseError.Doc(message, range == default ? CurrentTokenRange : range));

    public void SetCurrentTokenKind(LuaTokenKind kind) => _currentToken = kind;

    public void Bump()
    {
        if (_currentToken is not (LuaTokenKind.None or LuaTokenKind.TkEof))
        {
            _luaParser.Events.Add(MarkEvent.EatToken(_currentToken, _currentTokenRange));
        }

        CalcNextCurrentToken();
    }

    public void SetLexerState(LuaDocLexerState state)
    {
        switch (state)
        {
            case LuaDocLexerState.Description:
                if (_currentToken is not (
                    LuaTokenKind.TkWhitespace or LuaTokenKind.TkEndOfLine or LuaTokenKind.TkEof
                    or LuaTokenKind.TkDocContinueOr or LuaTokenKind.TkNormalStart
                    or LuaTokenKind.TkLongCommentStart or LuaTokenKind.TkDocStart
                    or LuaTokenKind.TkDocLongStart or LuaTokenKind.TkLongCommentEnd))
                {
                    RecalcDetail();
                }
                break;
            case LuaDocLexerState.Trivia:
                if (_currentToken is not (
                    LuaTokenKind.TkWhitespace or LuaTokenKind.TkEndOfLine or LuaTokenKind.TkEof
                    or LuaTokenKind.TkDocContinueOr))
                {
                    _currentToken = LuaTokenKind.TkDocTrivia;
                }
                break;
            case LuaDocLexerState.Normal when Lexer.State == LuaDocLexerState.CastExpr:
                RecalcCastType();
                break;
        }

        Lexer.State = state;
    }

    public void BumpToEnd()
    {
        SetLexerState(LuaDocLexerState.Trivia);
        EatCurrentAndLexNext();
        SetLexerState(LuaDocLexerState.Init);
        Bump();
    }

    private void CalcNextCurrentToken()
    {
        var token = LexToken();
        _currentToken = token.Kind;
        _currentTokenRange = token.Range;
        if (_currentToken == LuaTokenKind.TkEof)
        {
            return;
        }

        switch (Lexer.State)
        {
            case LuaDocLexerState.Normal or LuaDocLexerState.Version
                or LuaDocLexerState.Mapped or LuaDocLexerState.Extends:
                while (_currentToken is LuaTokenKind.TkDocContinue or LuaTokenKind.TkEndOfLine
                       or LuaTokenKind.TkWhitespace)
                {
                    EatCurrentAndLexNext();
                }

                break;
            case LuaDocLexerState.FieldStart or LuaDocLexerState.See
                or LuaDocLexerState.Source or LuaDocLexerState.AttributeUse
                or LuaDocLexerState.CastExpr:
                while (_currentToken == LuaTokenKind.TkWhitespace)
                {
                    EatCurrentAndLexNext();
                }

                break;
            case LuaDocLexerState.Init:
                while (_currentToken is LuaTokenKind.TkEndOfLine or LuaTokenKind.TkWhitespace)
                {
                    EatCurrentAndLexNext();
                }

                break;
        }
    }

    private void EatCurrentAndLexNext()
    {
        _luaParser.Events.Add(MarkEvent.EatToken(_currentToken, _currentTokenRange));
        var token = LexToken();
        _currentToken = token.Kind;
        if (!token.Range.IsEmpty)
        {
            _currentTokenRange = token.Range;
        }
    }

    private LuaTokenData LexToken()
    {
        LuaTokenKind kind;
        while (true)
        {
            if (Lexer.IsInvalid)
            {
                var nextOriginIndex = _originTokenIndex == 0 && _currentToken == LuaTokenKind.None
                    ? 0
                    : _originTokenIndex + 1;
                if (nextOriginIndex >= _tokens.Count)
                {
                    return new(LuaTokenKind.TkEof,
                        new(_currentTokenRange.End, 0));
                }

                var next = _tokens[nextOriginIndex];
                _originTokenIndex = nextOriginIndex;
                if (next.Kind is LuaTokenKind.TkEndOfLine or LuaTokenKind.TkWhitespace or LuaTokenKind.TkShebang)
                {
                    return next;
                }

                Lexer.Reset(next.Kind, next.Range);
            }

            kind = Lexer.Lex();
            if (kind != LuaTokenKind.TkEof)
            {
                break;
            }
        }

        return new(kind, Lexer.CurrentTokenRange);
    }

    private void RecalcDetail()
    {
        _currentToken = LuaTokenKind.TkDocDetail;
        if (Lexer.IsInvalid)
        {
            return;
        }

        _currentToken = LuaTokenKind.None;
        var readRange = _currentTokenRange;
        var origin = _tokens[_originTokenIndex];
        var newRange = new SourceRange(readRange.Start, origin.Range.End - readRange.Start);
        Lexer.Reset(origin.Kind, newRange);
        Lexer.State = LuaDocLexerState.Description;
        Bump();
    }

    private void RecalcCastType()
    {
        if (Lexer.IsInvalid)
        {
            return;
        }

        var readRange = _currentTokenRange;
        var origin = _tokens[_originTokenIndex];
        var newRange = new SourceRange(readRange.Start, origin.Range.End - readRange.Start);
        Lexer.Reset(origin.Kind, newRange);
        Lexer.State = LuaDocLexerState.Normal;
        var token = LexToken();
        _currentToken = token.Kind;
        if (!token.Range.IsEmpty)
        {
            _currentTokenRange = token.Range;
        }
    }
}
