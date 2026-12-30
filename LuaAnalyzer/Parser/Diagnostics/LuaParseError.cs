namespace LuaAnalyzer.Parser;

public enum LuaParseErrorKind
{
	SyntaxError,
	DocError,
}

public sealed class LuaParseError
{
	public LuaParseErrorKind Kind    { get; }
	public string            Message { get; }
	public SourceRange       Range   { get; }

	public LuaParseError(LuaParseErrorKind kind, string message, SourceRange range)
	{
		Kind    = kind;
		Message = message;
		Range   = range;
	}

	public static LuaParseError Syntax(string message, SourceRange range)
	{
		return new(LuaParseErrorKind.SyntaxError, message, range);
	}

	public static LuaParseError Doc(string message, SourceRange range)
	{
		return new(LuaParseErrorKind.DocError, message, range);
	}

	public override string ToString()
	{
		return $"{Kind} {Range}: {Message}";
	}
}
