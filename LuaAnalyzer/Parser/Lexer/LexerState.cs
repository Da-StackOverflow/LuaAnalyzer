namespace LuaAnalyzer.Parser;

public readonly struct LexerState : IEquatable<LexerState>
{
    public enum Kind
    {
        Normal,
        String,
        LongString,
        LongComment,
    }

    public Kind StateKind { get; }
    public char Quote { get; }
    public int Sep { get; }

    private LexerState(Kind kind, char quote, int sep)
    {
        StateKind = kind;
        Quote = quote;
        Sep = sep;
    }

    public static LexerState Normal => new(Kind.Normal, '\0', 0);

    public static LexerState InString(char quote) => new(Kind.String, quote, 0);

    public static LexerState InLongString(int sep) => new(Kind.LongString, '\0', sep);

    public static LexerState InLongComment(int sep) => new(Kind.LongComment, '\0', sep);

    public bool Equals(LexerState other) =>
        StateKind == other.StateKind && Quote == other.Quote && Sep == other.Sep;

    public override bool Equals(object obj) => obj is LexerState other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(StateKind, Quote, Sep);
}
