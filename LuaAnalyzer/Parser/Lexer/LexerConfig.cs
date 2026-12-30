namespace LuaAnalyzer.Parser;

public readonly struct LexerConfig
{
	public LuaLanguageLevel LanguageLevel { get; }
	public LuaFeaturesSet   Features      { get; }

	public LexerConfig(LuaLanguageLevel languageLevel, LuaFeaturesSet extraFeatures = default)
	{
		LanguageLevel = languageLevel;
		Features      = LuaFeaturesSet.ForLevel(languageLevel).Union(extraFeatures);
	}

	public static LexerConfig Default
	{
		get => new(LuaLanguageLevel.Lua55);
	}

	public bool Supports(LuaFeatures feature)
	{
		return Features.Supports(feature);
	}
}
