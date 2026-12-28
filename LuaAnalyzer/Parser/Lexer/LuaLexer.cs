using System.ComponentModel;

namespace LuaAnalyzer.Parser;

public sealed class LuaLexer
{
    private Reader _reader;
    private readonly LexerConfig         _config;
    private readonly List<LuaParseError> _errors;
    private          LexerState          _state;

    public LuaLexer(string text, LexerConfig config, List<LuaParseError> errors = null)
        : this(new Reader(text), config, errors)
    {
    }

    public LuaLexer(Reader reader, LexerConfig config, List<LuaParseError> errors = null)
        : this(reader, LexerState.Normal, config, errors)
    {
    }

    public LuaLexer(Reader reader, LexerState state, LexerConfig config, List<LuaParseError> errors = null)
    {
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _config = config;
        _errors = errors;
        _state = state;
    }

    public List<LuaTokenData> ContinueWithNewReader(Reader reader)
    {
        if (!_reader.IsEof) throw new InvalidOperationException("Previous reader was not exhausted.");
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        return Tokenize();
    }

    public LexerState State => _state;

    public List<LuaTokenData> Tokenize()
    {
        var tokens = new List<LuaTokenData>();

        if (_state.StateKind == LexerState.Kind.Normal && _reader.CurrentChar == '#')
        {
            _reader.EatWhile(ch => ch is not '\n' and not '\r');
            tokens.Add(new(LuaTokenKind.TkShebang, _reader.CurrentRange));
        }

        while (!_reader.IsEof)
        {
            var kind = _state.StateKind switch
            {
                LexerState.Kind.Normal => Lex(),
                LexerState.Kind.String => LexString(_state.Quote),
                LexerState.Kind.LongString => LexLongString(_state.Sep),
                LexerState.Kind.LongComment => LexLongComment(),
                _ => LuaTokenKind.TkEof,
            };

            if (kind == LuaTokenKind.TkEof)
            {
                break;
            }

            tokens.Add(new(kind, _reader.CurrentRange));
        }

        return tokens;
    }

    private LuaTokenKind LexLongComment()
    {
        LexLongString(_state.Sep);
        return LuaTokenKind.TkLongComment;
    }

    private bool Support(LuaFeatures feature) => _config.Supports(feature);

    private LuaTokenKind NameToKind(string name) => name switch
    {
        "and" => LuaTokenKind.TkAnd,
        "break" => LuaTokenKind.TkBreak,
        "do" => LuaTokenKind.TkDo,
        "else" => LuaTokenKind.TkElse,
        "elseif" => LuaTokenKind.TkElseIf,
        "end" => LuaTokenKind.TkEnd,
        "false" => LuaTokenKind.TkFalse,
        "for" => LuaTokenKind.TkFor,
        "function" => LuaTokenKind.TkFunction,
        "goto" => Support(LuaFeatures.Goto) ? LuaTokenKind.TkGoto : LuaTokenKind.TkName,
        "if" => LuaTokenKind.TkIf,
        "in" => LuaTokenKind.TkIn,
        "local" => LuaTokenKind.TkLocal,
        "nil" => LuaTokenKind.TkNil,
        "not" => LuaTokenKind.TkNot,
        "or" => LuaTokenKind.TkOr,
        "repeat" => LuaTokenKind.TkRepeat,
        "return" => LuaTokenKind.TkReturn,
        "then" => LuaTokenKind.TkThen,
        "true" => LuaTokenKind.TkTrue,
        "until" => LuaTokenKind.TkUntil,
        "while" => LuaTokenKind.TkWhile,
        _ => LuaTokenKind.TkName,
    };

    private LuaTokenKind Lex()
    {
        _reader.ResetBuff();

        switch (_reader.CurrentChar)
        {
            case '\n' or '\r':
                return LexNewLine();
            case ' ' or '\t':
                return LexWhiteSpace();
            case '-':
            {
                _reader.Bump();
                if (_reader.CurrentChar == '=' && Support(LuaFeatures.MinusAssign))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkMinusAssign;
                }

                if (_reader.CurrentChar == '>' && Support(LuaFeatures.ShortFunction))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkArrow;
                }

                if (_reader.CurrentChar != '-')
                {
                    return LuaTokenKind.TkMinus;
                }

                _reader.Bump();
                if (_reader.CurrentChar == '[')
                {
                    _reader.Bump();
                    var sep = SkipSep();
                    if (_reader.CurrentChar == '[')
                    {
                        _reader.Bump();
                        _state = LexerState.InLongComment(sep);
                        LexLongString(sep);
                        return LuaTokenKind.TkLongComment;
                    }
                }

                _reader.EatWhile(ch => ch is not '\n' and not '\r');
                return LuaTokenKind.TkShortComment;
            }
            case '[':
            {
                _reader.Bump();
                var sep = SkipSep();
                if (sep == 0 && _reader.CurrentChar != '[')
                {
                    return LuaTokenKind.TkLeftBracket;
                }

                if (_reader.CurrentChar != '[')
                {
                    Error("invalid long string delimiter");
                    return LuaTokenKind.TkLongString;
                }

                _reader.Bump();
                _state = LexerState.InLongString(sep);
                return LexLongString(sep);
            }
            case '=':
            {
                _reader.Bump();
                if (_reader.CurrentChar != '=')
                {
                    return LuaTokenKind.TkAssign;
                }

                _reader.Bump();
                return LuaTokenKind.TkEq;
            }
            case '<':
            {
                _reader.Bump();
                switch (_reader.CurrentChar)
                {
                    case '=':
                        _reader.Bump();
                        return LuaTokenKind.TkLe;
                    case '<':
                        if (!Support(LuaFeatures.BitwiseOperation))
                        {
                            Error("bitwise operation is not supported");
                        }

                        _reader.Bump();
                        if (_reader.CurrentChar == '=' && Support(LuaFeatures.ShiftLeftAssign))
                        {
                            _reader.Bump();
                            return LuaTokenKind.TkShiftLeftAssign;
                        }
                        return LuaTokenKind.TkShl;
                    default:
                        return LuaTokenKind.TkLt;
                }
            }
            case '>':
            {
                _reader.Bump();
                switch (_reader.CurrentChar)
                {
                    case '=':
                        _reader.Bump();
                        return LuaTokenKind.TkGe;
                    case '>':
                        if (!Support(LuaFeatures.BitwiseOperation))
                        {
                            Error("bitwise operation is not supported");
                        }

                        _reader.Bump();
                        if (_reader.CurrentChar == '=' && Support(LuaFeatures.ShiftRightAssign))
                        {
                            _reader.Bump();
                            return LuaTokenKind.TkShiftRightAssign;
                        }
                        return LuaTokenKind.TkShr;
                    default:
                        return LuaTokenKind.TkGt;
                }
            }
            case '~':
            {
                _reader.Bump();
                if (_reader.CurrentChar == '=')
                {
                    _reader.Bump();
                    return LuaTokenKind.TkNe;
                }

                if (Support(LuaFeatures.ShiftRightArithmetic)
                    && _reader.CurrentChar == '>'
                    && _reader.PeekNextChar == '>')
                {
                    _reader.Bump();
                    _reader.Bump();
                    if (Support(LuaFeatures.ShrArithmeticAssign) && _reader.CurrentChar == '=')
                    {
                        _reader.Bump();
                        return LuaTokenKind.TkShrArithmeticAssign;
                    }
                    return LuaTokenKind.TkShrArithmetic;
                }

                if (!Support(LuaFeatures.BitwiseOperation))
                {
                    Error("bitwise operation is not supported");
                }

                return LuaTokenKind.TkBitXor;
            }
            case ':':
            {
                _reader.Bump();
                if (_reader.CurrentChar != ':')
                {
                    return LuaTokenKind.TkColon;
                }

                _reader.Bump();
                return LuaTokenKind.TkDbColon;
            }
            case '"' or '\'' or '`':
            {
                var quote = _reader.CurrentChar;
                if (quote == '`' && !Support(LuaFeatures.StringInterpolation))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkUnknown;
                }

                _reader.Bump();
                _state = LexerState.InString(quote);
                return LexString(quote);
            }
            case '.':
            {
                if (char.IsAsciiDigit(_reader.PeekNextChar))
                {
                    return LexNumber();
                }

                _reader.Bump();
                if (_reader.CurrentChar != '.')
                {
                    return LuaTokenKind.TkDot;
                }

                _reader.Bump();
                if (_reader.CurrentChar != '.')
                {
                    if (Support(LuaFeatures.ConcatAssign) && _reader.CurrentChar == '=')
                    {
                        _reader.Bump();
                        return LuaTokenKind.TkConcatAssign;
                    }
                    return LuaTokenKind.TkConcat;
                }

                _reader.Bump();
                return LuaTokenKind.TkDots;
            }
            case >= '0' and <= '9':
                return LexNumber();
            case '/':
            {
                _reader.Bump();
                var current = _reader.CurrentChar;
                if (current == '*' && Support(LuaFeatures.SlashStar))
                {
                    _reader.Bump();
                    while (true)
                    {
                        var ch = _reader.CurrentChar;
                        if (ch == '*')
                        {
                            _reader.Bump();
                            if (_reader.CurrentChar == '/')
                            {
                                _reader.Bump();
                                return LuaTokenKind.TkLongComment;
                            }
                        }
                        else if (_reader.IsEof)
                        {
                            Error("unfinished long comment");
                            return LuaTokenKind.TkLongComment;
                        }
                        else
                        {
                            _reader.Bump();
                        }
                    }
                }

                if (current == '=' && Support(LuaFeatures.SlashAssign))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkSlashAssign;
                }

                if (current != '/')
                {
                    return LuaTokenKind.TkDiv;
                }

                if (Support(LuaFeatures.DoubleSlash))
                {
                    _reader.Bump();
                    _reader.EatWhile(ch => ch is not '\n' and not '\r');
                    return LuaTokenKind.TkShortComment;
                }

                if (!Support(LuaFeatures.IntegerFloorDivision))
                {
                    Error("integer division is not supported");
                }

                _reader.Bump();
                if (_reader.CurrentChar == '=' && Support(LuaFeatures.DoubleSlashAssign))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkDoubleSlashAssign;
                }
                return LuaTokenKind.TkIDiv;
            }
            case '*':
            {
                _reader.Bump();
                if (_reader.CurrentChar == '=' && Support(LuaFeatures.StarAssign))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkStarAssign;
                }
                return LuaTokenKind.TkMul;
            }
            case '+':
            {
                _reader.Bump();
                if (_reader.CurrentChar == '=' && Support(LuaFeatures.PlusAssign))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkPlusAssign;
                }
                return LuaTokenKind.TkPlus;
            }
            case '%':
            {
                _reader.Bump();
                if (_reader.CurrentChar == '=' && Support(LuaFeatures.PercentAssign))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkPercentAssign;
                }
                return LuaTokenKind.TkMod;
            }
            case '^':
            {
                _reader.Bump();
                if (_reader.CurrentChar == '=' && Support(LuaFeatures.CaretAssign))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkCaretAssign;
                }
                return LuaTokenKind.TkPow;
            }
            case '#':
                _reader.Bump();
                return LuaTokenKind.TkLen;
            case '!':
            {
                _reader.Bump();
                if (_reader.CurrentChar == '=' && Support(LuaFeatures.NotEqual))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkNe;
                }
                return Support(LuaFeatures.Exclamation) ? LuaTokenKind.TkToggle : LuaTokenKind.TkUnknown;
            }
            case '&':
            {
                _reader.Bump();
                if (_reader.CurrentChar == '&' && Support(LuaFeatures.DoubleAmpAnd))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkLogicalAnd;
                }
                if (_reader.CurrentChar == '=' && Support(LuaFeatures.AmpAssign))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkAmpAssign;
                }
                if (!Support(LuaFeatures.BitwiseOperation))
                {
                    Error("bitwise operation is not supported");
                }

                return LuaTokenKind.TkBitAnd;
            }
            case '|':
            {
                _reader.Bump();
                if (_reader.CurrentChar == '|' && Support(LuaFeatures.DoublePipeOr))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkLogicalOr;
                }
                if (_reader.CurrentChar == '=' && Support(LuaFeatures.PipeAssign))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkPipeAssign;
                }
                if (!Support(LuaFeatures.BitwiseOperation))
                {
                    Error("bitwise operation is not supported");
                }

                return LuaTokenKind.TkBitOr;
            }
            case '(':
                _reader.Bump();
                return LuaTokenKind.TkLeftParen;
            case ')':
                _reader.Bump();
                return LuaTokenKind.TkRightParen;
            case '{':
                _reader.Bump();
                return LuaTokenKind.TkLeftBrace;
            case '}':
                _reader.Bump();
                return LuaTokenKind.TkRightBrace;
            case ']':
                _reader.Bump();
                return LuaTokenKind.TkRightBracket;
            case ';':
                _reader.Bump();
                return LuaTokenKind.TkSemicolon;
            case ',':
                _reader.Bump();
                return LuaTokenKind.TkComma;
            case '@':
                _reader.Bump();
                return LuaTokenKind.TkAt;
            case '?':
            {
                _reader.Bump();
                if (_reader.CurrentChar == '?' && Support(LuaFeatures.NilCoalescingOperator))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkNilCoalescing;
                }
                if (_reader.CurrentChar == '.' && Support(LuaFeatures.SafeNavigationOperator))
                {
                    _reader.Bump();
                    return LuaTokenKind.TkSafeNavigation;
                }
                if (Support(LuaFeatures.Ternary))
                {
                    return LuaTokenKind.TkTernary;
                }

                Error("ternary operator is not supported");
                return LuaTokenKind.TkUnknown;
            }
            default:
                if (_reader.IsEof)
                {
                    return LuaTokenKind.TkEof;
                }

                if (IsNameStart(_reader.CurrentRune))
                {
                    _reader.BumpRune();
                    while (!_reader.IsEof && IsNameContinue(_reader.CurrentRune))
                        _reader.BumpRune();
                    return NameToKind(_reader.CurrentText);
                }

                _reader.BumpRune();
                return LuaTokenKind.TkUnknown;
        }
    }

    private LuaTokenKind LexNewLine()
    {
        switch (_reader.CurrentChar)
        {
            case '\n':
                _reader.Bump();
                if (_reader.CurrentChar == '\r')
                {
                    _reader.Bump();
                }

                break;
            case '\r':
                _reader.Bump();
                if (_reader.CurrentChar == '\n')
                {
                    _reader.Bump();
                }

                break;
        }

        return LuaTokenKind.TkEndOfLine;
    }

    private LuaTokenKind LexWhiteSpace()
    {
        _reader.EatWhile(ch => ch is ' ' or '\t');
        return LuaTokenKind.TkWhitespace;
    }

    private int SkipSep() => _reader.EatWhen('=');

    private LuaTokenKind LexString(char quote)
    {
        while (!_reader.IsEof)
        {
            var ch = _reader.CurrentChar;
            if (ch == quote || ch is '\n' or '\r')
            {
                break;
            }

            if (ch != '\\')
            {
                _reader.Bump();
                continue;
            }

            _reader.Bump();
            switch (_reader.CurrentChar)
            {
                case 'z':
                    _reader.Bump();
                    _reader.EatWhile(c => c is ' ' or '\t' or '\r' or '\n');
                    break;
                case '\r' or '\n':
                    LexNewLine();
                    break;
                default:
                    _reader.Bump();
                    break;
            }
        }

        if (_reader.CurrentChar == quote || !_reader.IsEof)
        {
            _state = LexerState.Normal;
        }

        if (_reader.CurrentChar != quote)
        {
            Error("unfinished string");
            return LuaTokenKind.TkString;
        }

        _reader.Bump();
        return LuaTokenKind.TkString;
    }

    private LuaTokenKind LexLongString(int sep)
    {
        var end = false;
        while (!_reader.IsEof)
        {
            if (_reader.CurrentChar == ']')
            {
                _reader.Bump();
                var count = _reader.EatWhen('=');
                if (count == sep && _reader.CurrentChar == ']')
                {
                    _reader.Bump();
                    end = true;
                    break;
                }
            }
            else
            {
                _reader.Bump();
            }
        }

        if (end || !_reader.IsEof)
        {
            _state = LexerState.Normal;
        }

        if (!end)
        {
            Error("unfinished long string or comment");
        }

        return LuaTokenKind.TkLongString;
    }

    private enum NumberState
    {
        Int,
        Float,
        Hex,
        HexFloat,
        WithExpo,
        Bin,
    }

    private LuaTokenKind LexNumber()
    {
        var state = NumberState.Int;
        var first = _reader.CurrentChar;
        _reader.Bump();
        switch (first)
        {
            case '0':
                while (true)
                {
                    switch (_reader.CurrentChar)
                    {
                        case 'x' or 'X':
                            _reader.Bump();
                            state = NumberState.Hex;
                            break;
                        case 'b' or 'B' when Support(LuaFeatures.BinaryInteger):
                            _reader.Bump();
                            state = NumberState.Bin;
                            break;
                        case '_' when Support(LuaFeatures.UnderscoreNumber):
                            _reader.Bump();
                            continue;
                    }
                    break;
                }
                break;
            case '.':
                state = NumberState.Float;
                break;
        }

        while (!_reader.IsEof)
        {
            var ch = _reader.CurrentChar;
            if (Support(LuaFeatures.UnderscoreNumber) && ch == '_')
            {
                _reader.Bump();
                continue;
            }

            var cont = state switch
            {
                NumberState.Int => ch switch
                {
                    >= '0' and <= '9' => true,
                    '.' => IncState(ref state, NumberState.Float),
                    'e' or 'E' => EatExpo(ref state),
                    _ => false,
                },
                NumberState.Float => ch switch
                {
                    >= '0' and <= '9' => true,
                    'e' or 'E' => EatExpo(ref state),
                    _ => false,
                },
                NumberState.Hex => ch switch
                {
                    >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F' => true,
                    '.' => IncState(ref state, NumberState.HexFloat),
                    'P' or 'p' => EatExpo(ref state),
                    _ => false,
                },
                NumberState.HexFloat => ch switch
                {
                    >= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F' => true,
                    'P' or 'p' => EatExpo(ref state),
                    _ => false,
                },
                NumberState.WithExpo => char.IsAsciiDigit(ch),
                NumberState.Bin => ch is '0' or '1',
                _ => false,
            };

            if (cont)
            {
                _reader.Bump();
            }
            else
            {
                break;
            }
        }

        if (Support(LuaFeatures.ComplexNumber) && _reader.CurrentChar is 'i' or 'I')
        {
            _reader.Bump();
            return LuaTokenKind.TkComplex;
        }

        if (Support(LuaFeatures.LlInteger)
            && state is NumberState.Int or NumberState.Hex or NumberState.Bin)
        {
            _reader.EatWhile(ch => ch is 'u' or 'U' or 'l' or 'L');
            return LuaTokenKind.TkInt;
        }

        if (char.IsAsciiLetter(_reader.CurrentChar))
        {
            Error($"unexpected character '{_reader.CurrentChar}' after number literal");
        }

        return state is NumberState.Int or NumberState.Hex ? LuaTokenKind.TkInt : LuaTokenKind.TkFloat;
    }

    private static bool IncState(ref NumberState state, NumberState next)
    {
        if (!Enum.IsDefined(state))
        {
            throw new InvalidEnumArgumentException(nameof(state), (int)state, typeof(NumberState));
        }

        state = next;
        return true;
    }

    private bool EatExpo(ref NumberState state)
    {
        if (!Enum.IsDefined(state))
        {
            throw new InvalidEnumArgumentException(nameof(state), (int)state, typeof(NumberState));
        }

        if (_reader.PeekNextChar is '+' or '-')
        {
            _reader.Bump();
        }

        state = NumberState.WithExpo;
        return true;
    }

    private void Error(string message)
    {
        _errors?.Add(LuaParseError.Syntax(message, _reader.CurrentRange));
    }

    internal static bool IsNameStart(System.Text.Rune ch) => System.Text.Rune.IsLetter(ch) || ch.Value == '_';

    internal static bool IsNameContinue(System.Text.Rune ch) =>
        IsNameStart(ch) || System.Text.Rune.IsNumber(ch);
}
