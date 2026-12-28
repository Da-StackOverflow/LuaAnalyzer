namespace LuaAnalyzer.Parser;

/// <summary>
/// Accumulates a current token buffer while walking UTF-16 source text.
/// Mirrors emmylua_parser's Reader (byte offsets there, char offsets here).
/// </summary>
public sealed class Reader
{
    public const char Eof = '\0';

    private readonly string _text;
    private readonly SourceRange _validRange;
    private int _charIndex;
    private int _bufferStart;
    private int _bufferLength;
    private char _next;
    private char _current;
    private char _prev;

    public static Reader FromRange(string originText, SourceRange range) =>
        new(originText.Substring(range.Start, range.Length), range);

    public Reader(string text)
        : this(text, new(0, text.Length))
    {
    }

    public Reader(string text, SourceRange range)
    {
        if (text.Length != range.Length)
        {
            throw new ArgumentException("text length must match range length");
        }

        _text = text;
        _validRange = range;
        _charIndex = 0;
        _bufferStart = 0;
        _bufferLength = 0;
        _next = Eof;
        _current = Eof;
        _prev = Eof;

        _current = NextChar();
        _next = NextChar();
    }

    public bool IsEof => _current == Eof;

    public bool IsStartOfLine => _bufferStart == 0;

    public char PrevChar => _prev;

    public char CurrentChar => _current;

    public char PeekNextChar => _next;

    internal System.Text.Rune CurrentRune =>
        System.Text.Rune.TryCreate(_current, _next, out var pair) ? pair :
        System.Text.Rune.TryCreate(_current, out var single) ? single : System.Text.Rune.ReplacementChar;

    internal void BumpRune()
    {
        if (char.IsSurrogatePair(_current, _next)) Bump();
        Bump();
    }

    public SourceRange CurrentRange => new(_validRange.Start + _bufferStart, _bufferLength);

    public SourceRange TailRange => _validRange.Moved(_bufferStart + _bufferLength);

    public string CurrentText => _text.Substring(_bufferStart, _bufferLength);

    public string TailText => _text[(_bufferStart + _bufferLength)..];

    public string SourceText => _text;

    public int CurrentEndPos => _bufferStart + _bufferLength;

    public Reader Clone()
    {
        return (Reader)MemberwiseClone();
    }

    public void Bump()
    {
        if (_current == Eof)
        {
            return;
        }

        _bufferLength += 1;
        _prev = _current;
        _current = _next;
        _next = NextChar();
    }

    public void ResetBuff()
    {
        _bufferStart += _bufferLength;
        _bufferLength = 0;
    }

    public int EatWhen(char ch)
    {
        var count = 0;
        while (!IsEof && _current == ch)
        {
            count++;
            Bump();
        }
        return count;
    }

    public int ConsumeCharNTimes(char ch, int count)
    {
        var eaten = 0;
        while (!IsEof && _current == ch && eaten < count)
        {
            eaten++;
            Bump();
        }
        return eaten;
    }

    public int EatWhile(Func<char, bool> predicate)
    {
        var count = 0;
        while (!IsEof && predicate(_current))
        {
            count++;
            Bump();
        }
        return count;
    }

    public int EatTillEnd() => EatWhile(static _ => true);

    private char NextChar()
    {
        if (_charIndex >= _text.Length)
        {
            return Eof;
        }

        return _text[_charIndex++];
    }
}
