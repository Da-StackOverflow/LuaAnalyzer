namespace EmmyLua.Parser;

internal enum MarkEventKind
{
    NodeStart,
    EatToken,
    NodeEnd,
    Trivia,
}

internal struct MarkEvent
{
    public MarkEventKind EventKind;
    public LuaSyntaxKind SyntaxKind;
    public LuaTokenKind TokenKind;
    public SourceRange Range;
    public int Parent;

    public static MarkEvent NodeStart(LuaSyntaxKind kind, int parent = 0) => new()
    {
        EventKind = MarkEventKind.NodeStart,
        SyntaxKind = kind,
        Parent = parent,
    };

    public static MarkEvent EatToken(LuaTokenKind kind, SourceRange range) => new()
    {
        EventKind = MarkEventKind.EatToken,
        TokenKind = kind,
        Range = range,
    };

    public static MarkEvent NodeEnd() => new() { EventKind = MarkEventKind.NodeEnd };

    public static MarkEvent Trivia() => new() { EventKind = MarkEventKind.Trivia };

    public static MarkEvent None() => NodeStart(LuaSyntaxKind.None);
}

internal readonly struct Marker
{
    public int Position { get; }

    public Marker(int position) => Position = position;
}

internal readonly struct CompleteMarker
{
    public int Start { get; }
    public LuaSyntaxKind Kind { get; }

    public CompleteMarker(int start, LuaSyntaxKind kind)
    {
        Start = start;
        Kind = kind;
    }

    public static CompleteMarker Empty => new(0, LuaSyntaxKind.None);

    public bool IsInvalid => Kind == LuaSyntaxKind.None;
}

internal enum ParseFailReason
{
    Eof,
    UnexpectedToken,
}
