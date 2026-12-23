namespace LuaAnalyzer.Parser;

public readonly struct LuaTokenData
{
    public LuaTokenKind Kind { get; }
    public SourceRange Range { get; }

    public LuaTokenData(LuaTokenKind kind, SourceRange range)
    {
        Kind = kind;
        Range = range;
    }

    public override string ToString() => $"{Kind} {Range}";
}
