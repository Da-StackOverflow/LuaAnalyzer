namespace EmmyLua.Parser;

public enum LuaFeatures
{
    Goto = 1,
    BitwiseOperation,
    IntegerFloorDivision,
    LocalAttrib,
    GlobalDeclaration,
    NamedVararg,
    DoubleSlash,
    SlashStar,
    ComplexNumber,
    LlInteger,
    BinaryInteger,
    PlusAssign,
    MinusAssign,
    StarAssign,
    SlashAssign,
    PercentAssign,
    CaretAssign,
    DoubleSlashAssign,
    PipeAssign,
    AmpAssign,
    ShiftLeftAssign,
    ShiftRightAssign,
    ShrArithmeticAssign,
    ConcatAssign,
    XorAssign,
    DoublePipeOr,
    DoubleAmpAnd,
    Exclamation,
    NotEqual,
    Continue,
    ShiftRightArithmetic,
    Ternary,
    SafeNavigationOperator,
    NilCoalescingOperator,
    ConstDeclaration,
    UnderscoreNumber,
    ShortFunction,
    StringInterpolation,
}

public readonly struct LuaFeaturesSet : IEquatable<LuaFeaturesSet>
{
    private readonly ulong _bits;

    public LuaFeaturesSet(ulong bits) => _bits = bits;

    public static LuaFeaturesSet Empty => default;

    public static LuaFeaturesSet Lua51() => Empty;

    public static LuaFeaturesSet Lua52() => Lua51().With(LuaFeatures.Goto);

    public static LuaFeaturesSet Lua53() =>
        Lua52().With(LuaFeatures.BitwiseOperation).With(LuaFeatures.IntegerFloorDivision);

    public static LuaFeaturesSet Lua54() => Lua53().With(LuaFeatures.LocalAttrib);

    public static LuaFeaturesSet Lua55() =>
        Lua54().With(LuaFeatures.GlobalDeclaration).With(LuaFeatures.NamedVararg);

    public static LuaFeaturesSet LuaJitLegacy() =>
        Lua51()
            .With(LuaFeatures.ComplexNumber)
            .With(LuaFeatures.LlInteger)
            .With(LuaFeatures.BinaryInteger)
            .With(LuaFeatures.Goto);

    public static LuaFeaturesSet LuaJit()
    {
        var set = LuaJitLegacy()
            .With(LuaFeatures.BitwiseOperation)
            .With(LuaFeatures.PlusAssign)
            .With(LuaFeatures.MinusAssign)
            .With(LuaFeatures.StarAssign)
            .With(LuaFeatures.SlashAssign)
            .With(LuaFeatures.PercentAssign)
            .With(LuaFeatures.CaretAssign)
            .With(LuaFeatures.PipeAssign)
            .With(LuaFeatures.AmpAssign)
            .With(LuaFeatures.ShiftLeftAssign)
            .With(LuaFeatures.ShiftRightAssign)
            .With(LuaFeatures.XorAssign)
            .With(LuaFeatures.DoublePipeOr)
            .With(LuaFeatures.DoubleAmpAnd)
            .With(LuaFeatures.Exclamation)
            .With(LuaFeatures.NotEqual)
            .With(LuaFeatures.ShiftRightArithmetic)
            .With(LuaFeatures.ShrArithmeticAssign)
            .With(LuaFeatures.ConcatAssign)
            .With(LuaFeatures.Continue)
            .With(LuaFeatures.Ternary)
            .With(LuaFeatures.SafeNavigationOperator)
            .With(LuaFeatures.NilCoalescingOperator)
            .With(LuaFeatures.ConstDeclaration)
            .With(LuaFeatures.UnderscoreNumber)
            .With(LuaFeatures.ShortFunction);
        return set;
    }

    public static LuaFeaturesSet LuaJit3() =>
        LuaJit()
            .With(LuaFeatures.IntegerFloorDivision)
            .With(LuaFeatures.StringInterpolation)
            .With(LuaFeatures.NamedVararg);

    public static LuaFeaturesSet ForLevel(LuaLanguageLevel level) => level switch
    {
        LuaLanguageLevel.Lua51 => Lua51(),
        LuaLanguageLevel.Lua52 => Lua52(),
        LuaLanguageLevel.Lua53 => Lua53(),
        LuaLanguageLevel.Lua54 => Lua54(),
        LuaLanguageLevel.LuaJit2 => LuaJitLegacy(),
        LuaLanguageLevel.LuaJit => LuaJit(),
        LuaLanguageLevel.LuaJit3 => LuaJit3(),
        LuaLanguageLevel.Lua55 => Lua55(),
        _ => Lua55(),
    };

    public LuaFeaturesSet With(LuaFeatures feature) => new(_bits | (1UL << (int)feature));

    public LuaFeaturesSet Union(LuaFeaturesSet other) => new(_bits | other._bits);

    public bool Supports(LuaFeatures feature) => (_bits & (1UL << (int)feature)) != 0;

    public bool Equals(LuaFeaturesSet other) => _bits == other._bits;

    public override bool Equals(object? obj) => obj is LuaFeaturesSet other && Equals(other);

    public override int GetHashCode() => _bits.GetHashCode();
}
