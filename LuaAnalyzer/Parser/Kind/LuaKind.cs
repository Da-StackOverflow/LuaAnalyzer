namespace LuaAnalyzer.Parser;

public readonly struct LuaKind : IEquatable<LuaKind>
{
    private const ushort SyntaxFlag = 0x8000;

    public ushort Raw { get; }

    private LuaKind(ushort raw) => Raw = raw;

    public static LuaKind FromSyntax(LuaSyntaxKind kind) => new((ushort)((ushort)kind | SyntaxFlag));

    public static LuaKind FromToken(LuaTokenKind kind) => new((ushort)kind);

    public bool IsSyntax => (Raw & SyntaxFlag) != 0;

    public bool IsToken => !IsSyntax;

    public LuaSyntaxKind ToSyntax() => IsSyntax ? (LuaSyntaxKind)(Raw & 0x7FFF) : LuaSyntaxKind.None;

    public LuaTokenKind ToToken() => IsSyntax ? LuaTokenKind.None : (LuaTokenKind)Raw;

    public static implicit operator LuaKind(LuaSyntaxKind kind) => FromSyntax(kind);

    public static implicit operator LuaKind(LuaTokenKind kind) => FromToken(kind);

    public bool Equals(LuaKind other) => Raw == other.Raw;

    public override bool Equals(object obj) => obj is LuaKind other && Equals(other);

    public override int GetHashCode() => Raw;

    public override string ToString() => IsSyntax ? ToSyntax().ToString() : ToToken().ToString();
}
