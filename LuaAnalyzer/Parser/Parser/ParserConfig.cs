namespace LuaAnalyzer.Parser;

public enum SpecialFunction
{
	None,
	Require,
	Error,
	Assert,
	Type,
	Setmetatable,
}

public sealed class ParserConfig
{
	public LuaLanguageLevel                             Level            { get; }
	public LuaFeaturesSet                               ExtraFeatures    { get; }
	public LexerConfig                                  LexerConfig      { get; }
	public bool                                         EnableEmmyLuaDoc { get; }
	public IReadOnlyDictionary<string, SpecialFunction> SpecialLike      { get; }

	public ParserConfig
	(
		LuaLanguageLevel                             level            = LuaLanguageLevel.Lua55,
		LuaFeaturesSet                               extraFeatures    = default,
		bool                                         enableEmmyLuaDoc = true,
		IReadOnlyDictionary<string, SpecialFunction> specialLike      = null
	)
	{
		ExtraFeatures    = extraFeatures;
		Level            = level;
		LexerConfig      = new(level, extraFeatures);
		EnableEmmyLuaDoc = enableEmmyLuaDoc;
		SpecialLike      = specialLike ?? new Dictionary<string, SpecialFunction>();
	}

	public static ParserConfig Default { get; } = new();

	public bool Supports(LuaFeatures feature)
	{
		return LexerConfig.Supports(feature);
	}

	public SpecialFunction GetSpecialFunction(string name)
	{
		return name switch
		{
			"require"      => SpecialFunction.Require,
			"error"        => SpecialFunction.Error,
			"assert"       => SpecialFunction.Assert,
			"type"         => SpecialFunction.Type,
			"setmetatable" => SpecialFunction.Setmetatable,
			_              => SpecialLike.GetValueOrDefault(name, SpecialFunction.None),
		};
	}
}
