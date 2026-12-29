namespace LuaAnalyzer.Parser;

public sealed class LuaParser
{
    private readonly string _text;
    private readonly List<MarkEvent> _events = [];
    private readonly List<LuaTokenData> _tokens;
    private int _tokenIndex;
    private LuaTokenKind _currentToken;
    private int _markLevel;
    private int _ternaryDepth;
    private int _parenDepth;
    private int _ternaryParenDepth;

    public ParserConfig Config { get; }
    public List<LuaParseError> Errors { get; }
    public string OriginText => _text;
    public List<MarkEvent> Events => _events;

    private LuaParser(string text, ParserConfig config, List<LuaTokenData> tokens, List<LuaParseError> errors)
    {
        _text = text;
        Config = config;
        _tokens = tokens;
        Errors = errors;
        _currentToken = LuaTokenKind.None;
    }

    public static LuaSyntaxTree Parse(string text, ParserConfig config = null)
    {
        config ??= ParserConfig.Default;
        var errors = new List<LuaParseError>();
        var lexer = new LuaLexer(text, config.LexerConfig, errors);
        var tokens = lexer.Tokenize();
        var parser = new LuaParser(text, config, tokens, errors);
        try { LuaGrammar.ParseChunk(parser); }
        catch (InsufficientExecutionStackException)
        {
            errors.Add(LuaParseError.Syntax("Syntax nesting exceeds the available parser stack.",parser.CurrentTokenRange));
            var raw=new GreenNode(LuaSyntaxKind.UnknownStat,[new GreenToken(LuaTokenKind.TkUnknown,text)]);
            return new(new GreenNode(LuaSyntaxKind.Chunk,[new GreenNode(LuaSyntaxKind.Block,[raw])]),errors);
        }
        var builder = new LuaTreeBuilder(parser._text, parser._events);
        var root = builder.Build();
        return new(root, parser.Errors) { RemainingMarkDepth = parser.MarkLevel };
    }

    public int MarkLevel => _markLevel;

    public LuaTokenKind CurrentToken => _currentToken;

    public int CurrentTokenIndex => _tokenIndex;

    public SourceRange CurrentTokenRange
    {
        get
        {
            if (_tokenIndex >= _tokens.Count)
            {
                return _tokens.Count == 0 ? SourceRange.Empty : _tokens[^1].Range;
            }

            return _tokens[_tokenIndex].Range;
        }
    }

    public string CurrentTokenText
    {
        get
        {
            if (_tokenIndex >= _tokens.Count)
            {
                return string.Empty;
            }

            var range = _tokens[_tokenIndex].Range;
            return _text.Substring(range.Start, range.Length);
        }
    }

    public void Init()
    {
        _currentToken = _tokens.Count == 0 ? LuaTokenKind.TkEof : _tokens[0].Kind;
        if (_currentToken.IsTrivia())
        {
            Bump();
        }
    }

    public void SetCurrentTokenKind(LuaTokenKind kind)
    {
        if (_tokenIndex < _tokens.Count)
        {
            _tokens[_tokenIndex] = new LuaTokenData(kind, _tokens[_tokenIndex].Range);
            _currentToken = kind;
        }
    }

    public LuaTokenKind PeekNextToken()
    {
        var next = _tokenIndex + 1;
        SkipTrivia(ref next);
        return next >= _tokens.Count ? LuaTokenKind.None : _tokens[next].Kind;
    }

    public void EnterTernary()
    {
        _ternaryParenDepth = _parenDepth;
        _ternaryDepth++;
    }

    public void LeaveTernary() => _ternaryDepth = Math.Max(0, _ternaryDepth - 1);

    public bool InsideTernaryBranch => _ternaryDepth > 0;

    public void EnterParen() => _parenDepth++;

    public void LeaveParen() => _parenDepth = Math.Max(0, _parenDepth - 1);

    public bool ParenDepthExceedsTernaryRef => _parenDepth > _ternaryParenDepth;

    public Marker Mark(LuaSyntaxKind kind)
    {
        if(_markLevel>=64 && (_markLevel & 15)==0)
            System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        var position = _events.Count;
        _events.Add(MarkEvent.NodeStart(kind));
        _markLevel++;
        return new Marker(position);
    }

    public void PushNodeEnd()
    {
        _markLevel--;
        _events.Add(MarkEvent.NodeEnd());
    }

    public void SetKind(Marker marker, LuaSyntaxKind kind)
    {
        var ev = _events[marker.Position];
        ev.SyntaxKind = kind;
        _events[marker.Position] = ev;
    }

    public CompleteMarker Complete(Marker marker)
    {
        var kind = _events[marker.Position].SyntaxKind;
        var finish = _events.Count;
        if (finish == marker.Position + 1)
        {
            var ev = _events[marker.Position];
            ev.SyntaxKind = LuaSyntaxKind.None;
            _events[marker.Position] = ev;
            _markLevel--;
            return new(0, LuaSyntaxKind.None);
        }

        PushNodeEnd();
        return new(marker.Position, kind);
    }

    public CompleteMarker Undo(Marker marker)
    {
        var ev = _events[marker.Position];
        ev.SyntaxKind = LuaSyntaxKind.None;
        _events[marker.Position] = ev;
        if (_markLevel > 0)
        {
            _markLevel--;
        }

        return new(marker.Position, LuaSyntaxKind.None);
    }

    public Marker Precede(CompleteMarker completed, LuaSyntaxKind kind)
    {
        var m = Mark(kind);
        var ev = _events[completed.Start];
        ev.Parent = m.Position;
        _events[completed.Start] = ev;
        _events.Add(MarkEvent.Trivia());
        return m;
    }

    public void Bump()
    {
        if (!_currentToken.IsInvalidForEat() && _tokenIndex < _tokens.Count)
        {
            var token = _tokens[_tokenIndex];
            _events.Add(MarkEvent.EatToken(token.Kind, token.Range));
        }

        var nextIndex = _tokenIndex + 1;
        SkipTrivia(ref nextIndex);
        ParseTriviaTokens(nextIndex);
        _tokenIndex = nextIndex;

        if (_tokenIndex >= _tokens.Count)
        {
            _currentToken = LuaTokenKind.TkEof;
            return;
        }

        _currentToken = _tokens[_tokenIndex].Kind;
    }

    public void PushError(string message, SourceRange range = default)
    {
        Errors.Add(LuaParseError.Syntax(message, range == default ? CurrentTokenRange : range));
    }

    private void SkipTrivia(ref int index)
    {
        while (index < _tokens.Count && _tokens[index].Kind.IsTrivia())
        {
            index++;
        }
    }

    private void ParseTriviaTokens(int nextIndex)
    {
        var lineCount = 0;
        var start = _tokenIndex;
        var docTokens = new List<LuaTokenData>();

        for (var i = start; i < nextIndex; i++)
        {
            var token = _tokens[i];
            switch (token.Kind)
            {
                case LuaTokenKind.TkShortComment or LuaTokenKind.TkLongComment:
                    lineCount = 0;
                    docTokens.Add(token);
                    break;
                case LuaTokenKind.TkEndOfLine:
                    lineCount++;
                    if (docTokens.Count == 0)
                    {
                        _events.Add(MarkEvent.EatToken(token.Kind, token.Range));
                    }
                    else
                    {
                        docTokens.Add(token);
                    }

                    if (lineCount > 1 && docTokens.Count > 0)
                    {
                        EatComments(docTokens);
                        docTokens.Clear();
                    }
                    else if (docTokens.Count == 2 && i >= 2)
                    {
                        var tempIndex = i - 2;
                        var inlineComment = false;
                        while (tempIndex >= 0)
                        {
                            var kind = _tokens[tempIndex].Kind;
                            if (kind == LuaTokenKind.TkEndOfLine)
                            {
                                break;
                            }

                            if (kind == LuaTokenKind.TkWhitespace)
                            {
                                tempIndex--;
                                continue;
                            }

                            inlineComment = true;
                            break;
                        }

                        if (inlineComment)
                        {
                            EatComments(docTokens);
                            docTokens.Clear();
                        }
                    }
                    break;
                case LuaTokenKind.TkShebang or LuaTokenKind.TkWhitespace:
                    if (docTokens.Count == 0)
                    {
                        _events.Add(MarkEvent.EatToken(token.Kind, token.Range));
                    }
                    else
                    {
                        docTokens.Add(token);
                    }

                    break;
                default:
                    if (docTokens.Count > 0)
                    {
                        EatComments(docTokens);
                        docTokens.Clear();
                    }
                    break;
            }
        }

        if (docTokens.Count > 0)
        {
            EatComments(docTokens);
        }
    }

    private void EatComments(List<LuaTokenData> commentTokens)
    {
        var triviaStart = commentTokens.Count;
        for (var i = commentTokens.Count - 1; i >= 0; i--)
        {
            if (commentTokens[i].Kind is LuaTokenKind.TkWhitespace or LuaTokenKind.TkEndOfLine)
            {
                triviaStart = i;
            }
            else
            {
                break;
            }
        }

        var tokens = commentTokens.GetRange(0, triviaStart);
        if (Config.EnableEmmyLuaDoc)
        {
            LuaDocParser.Parse(this, tokens);
        }
        else
        {
            foreach (var token in tokens)
            {
                _events.Add(MarkEvent.EatToken(token.Kind, token.Range));
            }
        }

        for (var i = triviaStart; i < commentTokens.Count; i++)
        {
            _events.Add(MarkEvent.EatToken(commentTokens[i].Kind, commentTokens[i].Range));
        }
    }
}
