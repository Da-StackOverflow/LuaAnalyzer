namespace LuaAnalyzer.Parser;

public enum UnaryOperator
{
	OpNot,
	OpLen,
	OpUnm,
	OpBNot,
	OpNop,
}

public enum BinaryOperator
{
	OpAdd,
	OpSub,
	OpMul,
	OpDiv,
	OpIDiv,
	OpMod,
	OpPow,
	OpBAnd,
	OpBOr,
	OpBXor,
	OpShl,
	OpShr,
	OpShrArithmetic,
	OpConcat,
	OpLt,
	OpLe,
	OpGt,
	OpGe,
	OpEq,
	OpNe,
	OpAnd,
	OpOr,
	OpNilCoalescing,
	OpNop,
}

public readonly struct PriorityTable
{
	public readonly int Left;
	public readonly int Right;

	public PriorityTable(int left, int right)
	{
		Left  = left;
		Right = right;
	}
}

public static class LuaOperators
{
	public const int UnaryPriority = 12;

	private static readonly PriorityTable[] BinaryPriority =
	[
		new(10, 10), // Add
		new(10, 10), // Sub
		new(11, 11), // Mul
		new(11, 11), // Div
		new(11, 11), // IDiv
		new(11, 11), // Mod
		new(14, 13), // Pow
		new(6, 6),   // BAnd
		new(4, 4),   // BOr
		new(5, 5),   // BXor
		new(7, 7),   // Shl
		new(7, 7),   // Shr
		new(7, 7),   // ShrArithmetic
		new(9, 8),   // Concat
		new(3, 3),   // Lt
		new(3, 3),   // Le
		new(3, 3),   // Gt
		new(3, 3),   // Ge
		new(3, 3),   // Eq
		new(3, 3),   // Ne
		new(2, 2),   // And
		new(1, 1),   // Or
		new(1, 1),   // NilCoalescing
		new(0, 0),   // Nop
	];

	public static PriorityTable GetPriority(this BinaryOperator op)
	{
		return BinaryPriority[(int)op];
	}

	public static UnaryOperator ToUnaryOperator(LuaTokenKind kind)
	{
		return kind switch
		{
			LuaTokenKind.TkNot or LuaTokenKind.TkToggle => UnaryOperator.OpNot,
			LuaTokenKind.TkLen                          => UnaryOperator.OpLen,
			LuaTokenKind.TkMinus                        => UnaryOperator.OpUnm,
			LuaTokenKind.TkBitXor                       => UnaryOperator.OpBNot,
			_                                           => UnaryOperator.OpNop,
		};
	}

	public static BinaryOperator ToBinaryOperator(LuaTokenKind kind)
	{
		return kind switch
		{
			LuaTokenKind.TkPlus                             => BinaryOperator.OpAdd,
			LuaTokenKind.TkMinus                            => BinaryOperator.OpSub,
			LuaTokenKind.TkMul                              => BinaryOperator.OpMul,
			LuaTokenKind.TkMod                              => BinaryOperator.OpMod,
			LuaTokenKind.TkPow                              => BinaryOperator.OpPow,
			LuaTokenKind.TkDiv                              => BinaryOperator.OpDiv,
			LuaTokenKind.TkIDiv                             => BinaryOperator.OpIDiv,
			LuaTokenKind.TkBitAnd                           => BinaryOperator.OpBAnd,
			LuaTokenKind.TkBitOr                            => BinaryOperator.OpBOr,
			LuaTokenKind.TkBitXor                           => BinaryOperator.OpBXor,
			LuaTokenKind.TkShl                              => BinaryOperator.OpShl,
			LuaTokenKind.TkShr                              => BinaryOperator.OpShr,
			LuaTokenKind.TkConcat                           => BinaryOperator.OpConcat,
			LuaTokenKind.TkLt                               => BinaryOperator.OpLt,
			LuaTokenKind.TkLe                               => BinaryOperator.OpLe,
			LuaTokenKind.TkGt                               => BinaryOperator.OpGt,
			LuaTokenKind.TkGe                               => BinaryOperator.OpGe,
			LuaTokenKind.TkEq                               => BinaryOperator.OpEq,
			LuaTokenKind.TkNe                               => BinaryOperator.OpNe,
			LuaTokenKind.TkAnd or LuaTokenKind.TkLogicalAnd => BinaryOperator.OpAnd,
			LuaTokenKind.TkOr or LuaTokenKind.TkLogicalOr   => BinaryOperator.OpOr,
			LuaTokenKind.TkShrArithmetic                    => BinaryOperator.OpShrArithmetic,
			LuaTokenKind.TkNilCoalescing                    => BinaryOperator.OpNilCoalescing,
			_                                               => BinaryOperator.OpNop,
		};
	}
}

public enum LuaTypeUnaryOperator
{
	None,
	Keyof,
	Neg,
}

public enum LuaTypeBinaryOperator
{
	None,
	Union,
	Intersection,
	In,
	Extends,
	Add,
	Sub,
}

public static class LuaTypeOperators
{
	public const int UnaryPriority = 7;

	private static readonly PriorityTable[] BinaryPriority =
	[
		new(0, 0),
		new(1, 1),
		new(2, 2),
		new(3, 3),
		new(4, 4),
		new(6, 6),
		new(6, 6),
	];

	public static PriorityTable GetPriority(this LuaTypeBinaryOperator op)
	{
		return BinaryPriority[(int)op];
	}

	public static LuaTypeUnaryOperator ToUnaryOperator(LuaTokenKind kind)
	{
		return kind switch
		{
			LuaTokenKind.TkDocKeyOf => LuaTypeUnaryOperator.Keyof,
			LuaTokenKind.TkMinus    => LuaTypeUnaryOperator.Neg,
			_                       => LuaTypeUnaryOperator.None,
		};
	}

	public static LuaTypeBinaryOperator ToParseBinaryOperator(LuaTokenKind kind)
	{
		return kind switch
		{
			LuaTokenKind.TkDocOr      => LuaTypeBinaryOperator.Union,
			LuaTokenKind.TkDocAnd     => LuaTypeBinaryOperator.Intersection,
			LuaTokenKind.TkIn         => LuaTypeBinaryOperator.In,
			LuaTokenKind.TkDocExtends => LuaTypeBinaryOperator.Extends,
			LuaTokenKind.TkPlus       => LuaTypeBinaryOperator.Add,
			LuaTokenKind.TkMinus      => LuaTypeBinaryOperator.Sub,
			_                         => LuaTypeBinaryOperator.None,
		};
	}
}
