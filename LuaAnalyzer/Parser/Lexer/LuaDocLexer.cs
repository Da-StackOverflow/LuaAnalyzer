namespace LuaAnalyzer.Parser;

public enum LuaDocLexerState
{
    Init,
    Tag,
    Normal,
    FieldStart,
    Description,
    LongDescription,
    Trivia,
    See,
    Version,
    Source,
    NormalDescription,
    CastExpr,
    AttributeUse,
    Mapped,
    Extends,
}

public sealed class LuaDocLexer
{
    private readonly string _originText;
    private LuaTokenKind _originTokenKind;
    public LuaDocLexerState State { get; set; } = LuaDocLexerState.Init;
    public Reader CurrentReader { get; private set; }

    public LuaDocLexer(string originText)
    {
        _originText = originText;
        _originTokenKind = LuaTokenKind.None;
    }

    public bool IsInvalid => CurrentReader is null || CurrentReader.IsEof;

    public void Reset(LuaTokenKind kind, SourceRange range)
    {
        CurrentReader = Reader.FromRange(_originText, range);
        _originTokenKind = kind;
    }

    public LuaTokenKind Lex()
    {
        var reader = CurrentReader ?? throw new InvalidOperationException("doc lexer is not reset");
        reader.ResetBuff();
        if (reader.IsEof)
        {
            return LuaTokenKind.TkEof;
        }

        return State switch
        {
            LuaDocLexerState.Init => LexInit(),
            LuaDocLexerState.Tag => LexTag(),
            LuaDocLexerState.Normal => LexNormal(),
            LuaDocLexerState.FieldStart => LexFieldStart(),
            LuaDocLexerState.Description => LexDescription(),
            LuaDocLexerState.LongDescription => LexLongDescription(),
            LuaDocLexerState.Trivia => LexTrivia(),
            LuaDocLexerState.See => LexSee(),
            LuaDocLexerState.Version => LexVersion(),
            LuaDocLexerState.Source => LexSource(),
            LuaDocLexerState.NormalDescription => LexNormalDescription(),
            LuaDocLexerState.CastExpr => LexCastExpr(),
            LuaDocLexerState.AttributeUse => LexAttributeUse(),
            LuaDocLexerState.Mapped => LexMapped(),
            LuaDocLexerState.Extends => LexExtends(),
            _ => LuaTokenKind.TkEof,
        };
    }

    public SourceRange CurrentTokenRange => CurrentReader?.CurrentRange ?? SourceRange.Empty;

    public LuaDocLexer Clone()
    {
        return new(_originText)
        {
            State = State,
            _originTokenKind = _originTokenKind,
            CurrentReader = CurrentReader?.Clone(),
        };
    }

    private LuaTokenKind LexInit()
    {
        var reader = CurrentReader!;
        switch (reader.CurrentChar)
        {
            case '-' when reader.IsStartOfLine:
            {
                var count = reader.ConsumeCharNTimes('-', 3);
                return count switch
                {
                    2 => LexDashDashStart(reader),
                    3 => LexDashDashDashStart(reader, asContinueOr: false),
                    _ => EatTriviaStart(reader),
                };
            }
            case '/' when reader.IsStartOfLine:
            {
                var count = reader.ConsumeCharNTimes('/', 3);
                return count >= 2 ? LuaTokenKind.TkNormalStart : LuaTokenKind.TkNonStdComment;
            }
            default:
                reader.EatTillEnd();
                return LuaTokenKind.TkDocTrivia;
        }
    }

    private LuaTokenKind LexDashDashStart(Reader reader)
    {
        if (_originTokenKind == LuaTokenKind.TkLongComment)
        {
            reader.Bump();
            reader.EatWhen('=');
            reader.Bump();
            if (reader.CurrentChar == '@')
            {
                reader.Bump();
                return LuaTokenKind.TkDocLongStart;
            }
            return LuaTokenKind.TkLongCommentStart;
        }

        return LuaTokenKind.TkNormalStart;
    }

    private LuaTokenKind LexDashDashDashStart(Reader reader, bool asContinueOr)
    {
        reader.EatWhile(IsDocWhitespace);
        return reader.CurrentChar switch
        {
            '@' => BumpAnd(reader, LuaTokenKind.TkDocStart),
            '|' when asContinueOr => LexContinueOr(reader),
            _ => LuaTokenKind.TkNormalStart,
        };
    }

    private static LuaTokenKind LexContinueOr(Reader reader)
    {
        reader.Bump();
        if (reader.CurrentChar is '+' or '>')
        {
            reader.Bump();
        }

        return LuaTokenKind.TkDocContinueOr;
    }

    private static LuaTokenKind EatTriviaStart(Reader reader)
    {
        reader.EatTillEnd();
        return LuaTokenKind.TkDocTriviaStart;
    }

    private static LuaTokenKind BumpAnd(Reader reader, LuaTokenKind kind)
    {
        reader.Bump();
        return kind;
    }

    private LuaTokenKind LexTag()
    {
        var reader = CurrentReader!;
        if (IsDocWhitespace(reader.CurrentChar))
        {
            reader.EatWhile(IsDocWhitespace);
            return LuaTokenKind.TkWhitespace;
        }

        if (LuaLexer.IsNameStart(reader.CurrentRune))
        {
            reader.BumpRune();
            while (!reader.IsEof && LuaLexer.IsNameContinue(reader.CurrentRune)) reader.BumpRune();
            return ToTag(reader.CurrentText);
        }

        if (reader.CurrentChar == '[')
        {
            reader.Bump();
            State = LuaDocLexerState.AttributeUse;
            return LuaTokenKind.TkDocAttributeUse;
        }

        if (reader.CurrentChar == '<')
        {
            reader.Bump();
            return LuaTokenKind.TkCallGeneric;
        }

        reader.EatTillEnd();
        return LuaTokenKind.TkDocTrivia;
    }

    private LuaTokenKind LexNormal()
    {
        var reader = CurrentReader!;
        switch (reader.CurrentChar)
        {
            case var ch when IsDocWhitespace(ch):
                reader.EatWhile(IsDocWhitespace);
                return LuaTokenKind.TkWhitespace;
            case ':':
                reader.Bump();
                return LuaTokenKind.TkColon;
            case '.':
                reader.Bump();
                if (reader.CurrentChar == '.' && reader.PeekNextChar == '.')
                {
                    reader.Bump();
                    reader.Bump();
                    return LuaTokenKind.TkDots;
                }
                return LuaTokenKind.TkDot;
            case ',':
                reader.Bump();
                return LuaTokenKind.TkComma;
            case '=':
                reader.Bump();
                return LuaTokenKind.TkDocMatch;
            case ';':
                reader.Bump();
                return LuaTokenKind.TkSemicolon;
            case '(':
                reader.Bump();
                return LuaTokenKind.TkLeftParen;
            case ')':
                reader.Bump();
                return LuaTokenKind.TkRightParen;
            case '[':
                reader.Bump();
                return LuaTokenKind.TkLeftBracket;
            case ']':
                reader.Bump();
                if (_originTokenKind == LuaTokenKind.TkLongComment)
                {
                    switch (reader.CurrentChar)
                    {
                        case '=':
                            reader.EatWhen('=');
                            reader.Bump();
                            return LuaTokenKind.TkLongCommentEnd;
                        case ']':
                            reader.Bump();
                            return LuaTokenKind.TkLongCommentEnd;
                    }
                }
                return LuaTokenKind.TkRightBracket;
            case '{':
                reader.Bump();
                return LuaTokenKind.TkLeftBrace;
            case '}':
                reader.Bump();
                return LuaTokenKind.TkRightBrace;
            case '<':
                reader.Bump();
                return LuaTokenKind.TkLt;
            case '>':
                reader.Bump();
                return LuaTokenKind.TkGt;
            case '|':
                reader.Bump();
                return LuaTokenKind.TkDocOr;
            case '&':
                reader.Bump();
                return LuaTokenKind.TkDocAnd;
            case '?':
                reader.Bump();
                return LuaTokenKind.TkDocQuestion;
            case '+':
                reader.Bump();
                return LuaTokenKind.TkPlus;
            case '-':
            {
                var count = reader.EatWhen('-');
                return count switch
                {
                    1 => LuaTokenKind.TkMinus,
                    3 => LexNormalTripleDash(reader),
                    _ => LuaTokenKind.TkDocTrivia,
                };
            }
            case '#':
                reader.EatTillEnd();
                return LuaTokenKind.TkDocDetail;
            case '@':
                reader.Bump();
                if (reader.CurrentChar == '[')
                {
                    reader.Bump();
                    return LuaTokenKind.TkDocAttributeUse;
                }
                reader.EatTillEnd();
                return LuaTokenKind.TkDocDetail;
            case var ch when char.IsAsciiDigit(ch):
                reader.EatWhile(char.IsAsciiDigit);
                return LuaTokenKind.TkInt;
            case '"' or '\'':
            {
                var quote = reader.CurrentChar;
                reader.Bump();
                reader.EatWhile(c => c != quote);
                if (reader.CurrentChar == quote)
                {
                    reader.Bump();
                }

                return LuaTokenKind.TkString;
            }
            case var ch when LuaLexer.IsNameStart(reader.CurrentRune) || ch == '`':
            {
                var (text, strTpl) = ReadDocName(reader);
                return strTpl ? LuaTokenKind.TkStringTemplateType : ToTokenOrName(text);
            }
            default:
                reader.EatTillEnd();
                return LuaTokenKind.TkDocTrivia;
        }
    }

    private static LuaTokenKind LexNormalTripleDash(Reader reader)
    {
        reader.EatWhile(IsDocWhitespace);
        return reader.CurrentChar switch
        {
            '@' => BumpAnd(reader, LuaTokenKind.TkDocStart),
            '|' => LexContinueOr(reader),
            _ => LuaTokenKind.TkDocContinue,
        };
    }

    private LuaTokenKind LexFieldStart()
    {
        var reader = CurrentReader!;
        if (LuaLexer.IsNameStart(reader.CurrentRune))
        {
            var (text, _) = ReadDocName(reader);
            return ToModificationOrName(text);
        }

        return LexNormal();
    }

    private LuaTokenKind LexDescription()
    {
        var reader = CurrentReader!;
        if (IsDocWhitespace(reader.CurrentChar))
        {
            reader.EatWhile(IsDocWhitespace);
            return LuaTokenKind.TkWhitespace;
        }

        if (reader.CurrentChar == '-' && reader.IsStartOfLine)
        {
            var count = reader.ConsumeCharNTimes('-', 3);
            switch (count)
            {
                case 2:
                    return LexDashDashStart(reader);
                case 3:
                    reader.EatWhile(IsDocWhitespace);
                    return reader.CurrentChar switch
                    {
                        '@' => BumpAnd(reader, LuaTokenKind.TkDocStart),
                        '|' => LexContinueOr(reader),
                        _ => LuaTokenKind.TkNormalStart,
                    };
                default:
                    return EatTriviaStart(reader);
            }
        }

        reader.EatTillEnd();
        return LuaTokenKind.TkDocDetail;
    }

    private LuaTokenKind LexLongDescription()
    {
        var reader = CurrentReader!;
        var text = reader.SourceText;
        var triviaCount = 0;
        for (var i = text.Length - 1; i >= 0; i--)
        {
            var ch = text[i];
            if (ch is not (']' or '='))
            {
                break;
            }

            triviaCount++;
        }

        var endPos = text.Length - triviaCount;
        if (reader.CurrentEndPos < endPos)
        {
            while (reader.CurrentEndPos < endPos)
            {
                reader.Bump();
            }

            return LuaTokenKind.TkDocDetail;
        }

        reader.EatTillEnd();
        return LuaTokenKind.TkDocTrivia;
    }

    private LuaTokenKind LexTrivia()
    {
        CurrentReader!.EatTillEnd();
        return LuaTokenKind.TkDocTrivia;
    }

    private LuaTokenKind LexSee()
    {
        var reader = CurrentReader!;
        if (reader.CurrentChar is ' ' or '\t')
        {
            reader.EatWhile(IsDocWhitespace);
            return LuaTokenKind.TkWhitespace;
        }

        reader.EatTillEnd();
        return LuaTokenKind.TkDocSeeContent;
    }

    private LuaTokenKind LexVersion()
    {
        var reader = CurrentReader!;
        switch (reader.CurrentChar)
        {
            case ',':
                reader.Bump();
                return LuaTokenKind.TkComma;
            case '>':
                reader.Bump();
                if (reader.CurrentChar == '=')
                {
                    reader.Bump();
                    return LuaTokenKind.TkGe;
                }
                return LuaTokenKind.TkGt;
            case '<':
                reader.Bump();
                if (reader.CurrentChar == '=')
                {
                    reader.Bump();
                    return LuaTokenKind.TkLe;
                }
                return LuaTokenKind.TkLt;
            case var ch when IsDocWhitespace(ch):
                reader.EatWhile(IsDocWhitespace);
                return LuaTokenKind.TkWhitespace;
            case var ch when char.IsAsciiDigit(ch):
                reader.EatWhile(c => char.IsAsciiDigit(c) || c == '.');
                return LuaTokenKind.TkDocVersionNumber;
            case var ch when LuaLexer.IsNameStart(reader.CurrentRune):
            {
                var (text, _) = ReadDocName(reader);
                return text == "JIT" ? LuaTokenKind.TkDocVersionNumber : LuaTokenKind.TkName;
            }
            default:
                return LexNormal();
        }
    }

    private LuaTokenKind LexSource()
    {
        var reader = CurrentReader!;
        if (IsDocWhitespace(reader.CurrentChar))
        {
            reader.EatWhile(IsDocWhitespace);
            return LuaTokenKind.TkWhitespace;
        }

        if (LuaLexer.IsNameStart(reader.CurrentRune))
        {
            reader.BumpRune();
            while (!reader.IsEof && (LuaLexer.IsNameContinue(reader.CurrentRune) || IsSourcePunctuation(reader.CurrentChar))) reader.BumpRune();
            return LuaTokenKind.TkDocPath;
        }

        if (reader.CurrentChar is '"' or '\'')
        {
            reader.Bump();
            reader.EatWhile(c => c is not ('\'' or '"'));
            if (reader.CurrentChar is '\'' or '"')
            {
                reader.Bump();
            }

            return LuaTokenKind.TkDocPath;
        }

        return LexNormal();
    }

    private LuaTokenKind LexNormalDescription()
    {
        var reader = CurrentReader!;
        if (IsDocWhitespace(reader.CurrentChar))
        {
            reader.EatWhile(IsDocWhitespace);
            return LuaTokenKind.TkWhitespace;
        }

        if (char.IsAsciiLetter(reader.CurrentChar) || reader.CurrentChar == '#')
        {
            if (reader.CurrentChar == '#')
            {
                reader.Bump();
            }

            reader.EatWhile(char.IsAsciiLetter);
            var text = reader.CurrentText;
            if (text is "region" or "#region")
            {
                return LuaTokenKind.TkDocRegion;
            }

            if (text is "endregion" or "#endregion")
            {
                return LuaTokenKind.TkDocEndRegion;
            }

            reader.EatTillEnd();
            return LuaTokenKind.TkDocDetail;
        }

        if (reader.CurrentChar == '-' && reader.IsStartOfLine)
        {
            var count = reader.ConsumeCharNTimes('-', 3);
            return count switch
            {
                2 => LexDashDashStart(reader),
                3 => LexDashDashDashStart(reader, asContinueOr: false),
                _ => EatTriviaStart(reader),
            };
        }

        if (reader.CurrentChar == '/' && reader.IsStartOfLine)
        {
            var count = reader.ConsumeCharNTimes('/', 3);
            return count >= 2 ? LuaTokenKind.TkNormalStart : LuaTokenKind.TkNonStdComment;
        }

        reader.EatTillEnd();
        return LuaTokenKind.TkDocDetail;
    }

    private LuaTokenKind LexCastExpr()
    {
        var reader = CurrentReader!;
        if (IsDocWhitespace(reader.CurrentChar))
        {
            reader.EatWhile(IsDocWhitespace);
            return LuaTokenKind.TkWhitespace;
        }

        if (reader.CurrentChar == '.')
        {
            reader.Bump();
            return LuaTokenKind.TkDot;
        }

        if (LuaLexer.IsNameStart(reader.CurrentRune))
        {
            reader.BumpRune();
            while (!reader.IsEof && LuaLexer.IsNameContinue(reader.CurrentRune)) reader.BumpRune();
            return LuaTokenKind.TkName;
        }

        return LexNormal();
    }

    private LuaTokenKind LexAttributeUse()
    {
        var reader = CurrentReader!;
        if (IsDocWhitespace(reader.CurrentChar))
        {
            reader.EatWhile(IsDocWhitespace);
            return LuaTokenKind.TkWhitespace;
        }

        switch (reader.CurrentChar)
        {
            case '(':
                reader.Bump();
                return LuaTokenKind.TkLeftParen;
            case ')':
                reader.Bump();
                return LuaTokenKind.TkRightParen;
            case ',':
                reader.Bump();
                return LuaTokenKind.TkComma;
            case ']':
                reader.Bump();
                return LuaTokenKind.TkRightBracket;
            case '"' or '\'':
            {
                var quote = reader.CurrentChar;
                reader.Bump();
                reader.EatWhile(c => c != quote);
                if (reader.CurrentChar == quote)
                {
                    reader.Bump();
                }

                return LuaTokenKind.TkString;
            }
            case '.' when char.IsAsciiDigit(reader.PeekNextChar):
            case var ch when char.IsAsciiDigit(ch):
                return LexNumber();
            case var ch when LuaLexer.IsNameStart(reader.CurrentRune):
            {
                var (text, _) = ReadDocName(reader);
                return text switch
                {
                    "true" => LuaTokenKind.TkTrue,
                    "false" => LuaTokenKind.TkFalse,
                    "nil" => LuaTokenKind.TkNil,
                    _ => LuaTokenKind.TkName,
                };
            }
            default:
                return LexNormal();
        }
    }

    private LuaTokenKind LexMapped()
    {
        var reader = CurrentReader!;
        if (IsDocWhitespace(reader.CurrentChar))
        {
            reader.EatWhile(IsDocWhitespace);
            return LuaTokenKind.TkWhitespace;
        }

        if (LuaLexer.IsNameStart(reader.CurrentRune))
        {
            var (text, _) = ReadDocName(reader);
            return text == "readonly" ? LuaTokenKind.TkDocReadonly : LuaTokenKind.TkName;
        }

        return LexNormal();
    }

    private LuaTokenKind LexExtends()
    {
        var reader = CurrentReader!;
        if (IsDocWhitespace(reader.CurrentChar))
        {
            reader.EatWhile(IsDocWhitespace);
            return LuaTokenKind.TkWhitespace;
        }

        if (LuaLexer.IsNameStart(reader.CurrentRune))
        {
            var (text, _) = ReadDocName(reader);
            return text switch
            {
                "true" => LuaTokenKind.TkTrue,
                "false" => LuaTokenKind.TkFalse,
                "nil" => LuaTokenKind.TkNil,
                "new" => LuaTokenKind.TkDocNew,
                "keyof" => LuaTokenKind.TkDocKeyOf,
                _ => LuaTokenKind.TkName,
            };
        }

        return LexNormal();
    }

    private enum DocNumberState { Int, Float, Hex, HexFloat, WithExpo }

    private LuaTokenKind LexNumber()
    {
        var reader = CurrentReader!;
        var state = DocNumberState.Int;
        var first = reader.CurrentChar;
        reader.Bump();
        switch (first)
        {
            case '0' when reader.CurrentChar is 'X' or 'x':
                reader.Bump();
                state = DocNumberState.Hex;
                break;
            case '.':
                state = DocNumberState.Float;
                break;
        }

        while (!reader.IsEof)
        {
            var ch = reader.CurrentChar;
            var cont = false;
            switch (state)
            {
                case DocNumberState.Int:
                    if (ch is >= '0' and <= '9')
                    {
                        cont = true;
                    }
                    else if (ch == '.')
                    {
                        state = DocNumberState.Float;
                        cont = true;
                    }
                    else if (ch is 'e' or 'E')
                    {
                        if (reader.PeekNextChar is '+' or '-')
                        {
                            reader.Bump();
                        }

                        state = DocNumberState.WithExpo;
                        cont = true;
                    }
                    break;
                case DocNumberState.Float:
                    if (ch is >= '0' and <= '9')
                    {
                        cont = true;
                    }
                    else if (ch is 'e' or 'E')
                    {
                        if (reader.PeekNextChar is '+' or '-')
                        {
                            reader.Bump();
                        }

                        state = DocNumberState.WithExpo;
                        cont = true;
                    }
                    break;
                case DocNumberState.Hex:
                    if (ch is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F')
                    {
                        cont = true;
                    }
                    else if (ch == '.')
                    {
                        state = DocNumberState.HexFloat;
                        cont = true;
                    }
                    else if (ch is 'P' or 'p')
                    {
                        if (reader.PeekNextChar is '+' or '-')
                        {
                            reader.Bump();
                        }

                        state = DocNumberState.WithExpo;
                        cont = true;
                    }
                    break;
                case DocNumberState.HexFloat:
                    if (ch is >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F')
                    {
                        cont = true;
                    }
                    else if (ch is 'P' or 'p')
                    {
                        if (reader.PeekNextChar is '+' or '-')
                        {
                            reader.Bump();
                        }

                        state = DocNumberState.WithExpo;
                        cont = true;
                    }
                    break;
                case DocNumberState.WithExpo:
                    cont = char.IsAsciiDigit(ch);
                    break;
            }

            if (cont)
            {
                reader.Bump();
            }
            else
            {
                break;
            }
        }

        return state is DocNumberState.Int or DocNumberState.Hex ? LuaTokenKind.TkInt : LuaTokenKind.TkFloat;
    }

    private static LuaTokenKind ToTag(string text) => text switch
    {
        "class" => LuaTokenKind.TkTagClass,
        "enum" => LuaTokenKind.TkTagEnum,
        "interface" => LuaTokenKind.TkTagInterface,
        "alias" => LuaTokenKind.TkTagAlias,
        "module" => LuaTokenKind.TkTagModule,
        "field" => LuaTokenKind.TkTagField,
        "type" => LuaTokenKind.TkTagType,
        "param" => LuaTokenKind.TkTagParam,
        "return" => LuaTokenKind.TkTagReturn,
        "return_cast" => LuaTokenKind.TkTagReturnCast,
        "return_overload" => LuaTokenKind.TkTagReturnOverload,
        "generic" => LuaTokenKind.TkTagGeneric,
        "see" => LuaTokenKind.TkTagSee,
        "overload" => LuaTokenKind.TkTagOverload,
        "async" => LuaTokenKind.TkTagAsync,
        "cast" => LuaTokenKind.TkTagCast,
        "deprecated" => LuaTokenKind.TkTagDeprecated,
        "private" or "protected" or "public" or "package" or "internal" => LuaTokenKind.TkTagVisibility,
        "readonly" => LuaTokenKind.TkTagReadonly,
        "diagnostic" => LuaTokenKind.TkTagDiagnostic,
        "meta" => LuaTokenKind.TkTagMeta,
        "version" => LuaTokenKind.TkTagVersion,
        "as" => LuaTokenKind.TkTagAs,
        "nodiscard" => LuaTokenKind.TkTagNodiscard,
        "operator" => LuaTokenKind.TkTagOperator,
        "mapping" => LuaTokenKind.TkTagMapping,
        "namespace" => LuaTokenKind.TkTagNamespace,
        "using" => LuaTokenKind.TkTagUsing,
        "source" => LuaTokenKind.TkTagSource,
        "language" => LuaTokenKind.TkTagLanguage,
        "schema" => LuaTokenKind.TkTagSchema,
        _ => LuaTokenKind.TkTagOther,
    };

    private static LuaTokenKind ToModificationOrName(string text) => text switch
    {
        "private" or "protected" or "public" or "package" => LuaTokenKind.TkDocVisibility,
        "readonly" => LuaTokenKind.TkDocReadonly,
        _ => LuaTokenKind.TkName,
    };

    private static LuaTokenKind ToTokenOrName(string text) => text switch
    {
        "true" => LuaTokenKind.TkTrue,
        "false" => LuaTokenKind.TkFalse,
        "keyof" => LuaTokenKind.TkDocKeyOf,
        "extends" => LuaTokenKind.TkDocExtends,
        "as" => LuaTokenKind.TkDocAs,
        "in" => LuaTokenKind.TkIn,
        "and" => LuaTokenKind.TkAnd,
        "or" => LuaTokenKind.TkOr,
        "else" => LuaTokenKind.TkDocElse,
        _ => LuaTokenKind.TkName,
    };

    private static bool IsDocWhitespace(char ch) => ch is ' ' or '\t' or '\r' or '\n';

    private static bool IsSourcePunctuation(char ch) =>
        ch is '.' or '-' or '/' or ' ' or ':' or '#' or '\\';

    private static (string Text, bool StrTpl) ReadDocName(Reader reader)
    {
        reader.BumpRune();
        var strTpl = false;
        while (!reader.IsEof)
        {
            var ch = reader.CurrentChar;
            if (LuaLexer.IsNameContinue(reader.CurrentRune))
            {
                reader.BumpRune();
                continue;
            }

            if (ch is '.' or '-' or '*')
            {
                var next = reader.PeekNextChar;
                if (next is '.' or '-' or '*')
                {
                    break;
                }

                reader.Bump();
                continue;
            }

            if (ch == '`')
            {
                strTpl = true;
                reader.Bump();
                continue;
            }

            break;
        }

        return (reader.CurrentText, strTpl);
    }
}
