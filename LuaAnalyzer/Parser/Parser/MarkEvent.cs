namespace LuaAnalyzer.Parser;

public enum MarkEventKind
{
	NodeStart,
	EatToken,
	NodeEnd,
	Trivia,
}

public struct MarkEvent
{
	public MarkEventKind EventKind;
	public LuaSyntaxKind SyntaxKind;
	public LuaTokenKind  TokenKind;
	public SourceRange   Range;
	public int           Parent;

	public static MarkEvent NodeStart(LuaSyntaxKind kind, int parent = 0)
	{
		return new()
		{
			EventKind  = MarkEventKind.NodeStart,
			SyntaxKind = kind,
			Parent     = parent,
		};
	}

	public static MarkEvent EatToken(LuaTokenKind kind, SourceRange range)
	{
		return new()
		{
			EventKind = MarkEventKind.EatToken,
			TokenKind = kind,
			Range     = range,
		};
	}

	public static MarkEvent NodeEnd()
	{
		return new() { EventKind = MarkEventKind.NodeEnd, };
	}

	public static MarkEvent Trivia()
	{
		return new() { EventKind = MarkEventKind.Trivia, };
	}

	public static MarkEvent None()
	{
		return NodeStart(LuaSyntaxKind.None);
	}
}

public readonly struct Marker
{
	public int Position { get; }

	public Marker(int position)
	{
		Position = position;
	}
}

public readonly struct CompleteMarker
{
	public int           Start { get; }
	public LuaSyntaxKind Kind  { get; }

	public CompleteMarker(int start, LuaSyntaxKind kind)
	{
		Start = start;
		Kind  = kind;
	}

	public static CompleteMarker Empty
	{
		get => new(0, LuaSyntaxKind.None);
	}

	public bool IsInvalid
	{
		get => Kind == LuaSyntaxKind.None;
	}
}

public enum ParseFailReason
{
	Eof,
	UnexpectedToken,
}
