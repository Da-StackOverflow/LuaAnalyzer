namespace LuaAnalyzer.Parser;

public readonly struct LuaKind : IEquatable<LuaKind>
{
	private const ushort SyntaxFlag = 0x8000;

	public ushort Raw { get; }

	private LuaKind(ushort raw)
	{
		Raw = raw;
	}

	public static LuaKind FromSyntax(LuaSyntaxKind kind)
	{
		return new((ushort)((ushort)kind | SyntaxFlag));
	}

	public static LuaKind FromToken(LuaTokenKind kind)
	{
		return new((ushort)kind);
	}

	public bool IsSyntax
	{
		get => (Raw & SyntaxFlag) != 0;
	}

	public bool IsToken
	{
		get => !IsSyntax;
	}

	public LuaSyntaxKind ToSyntax()
	{
		return IsSyntax ? (LuaSyntaxKind)(Raw & 0x7FFF) : LuaSyntaxKind.None;
	}

	public LuaTokenKind ToToken()
	{
		return IsSyntax ? LuaTokenKind.None : (LuaTokenKind)Raw;
	}

	public static implicit operator LuaKind(LuaSyntaxKind kind)
	{
		return FromSyntax(kind);
	}

	public static implicit operator LuaKind(LuaTokenKind kind)
	{
		return FromToken(kind);
	}

	public bool Equals(LuaKind other)
	{
		return Raw == other.Raw;
	}

	public override bool Equals(object obj)
	{
		return obj is LuaKind other && Equals(other);
	}

	public override int GetHashCode()
	{
		return Raw;
	}

	public override string ToString()
	{
		return IsSyntax ? ToSyntax().ToString() : ToToken().ToString();
	}
}
