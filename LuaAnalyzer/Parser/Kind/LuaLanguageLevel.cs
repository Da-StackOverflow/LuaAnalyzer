namespace LuaAnalyzer.Parser;

public enum LuaLanguageLevel
{
    Lua51,
    LuaJit2,
    LuaJit,
    LuaJit3,
    Lua52,
    Lua53,
    Lua54,
    Lua55,
}

public static class LuaLanguageLevelExtensions
{
    public static string ToDisplayString(this LuaLanguageLevel level) => level switch
    {
        LuaLanguageLevel.Lua51 => "Lua 5.1",
        LuaLanguageLevel.Lua52 => "Lua 5.2",
        LuaLanguageLevel.Lua53 => "Lua 5.3",
        LuaLanguageLevel.Lua54 => "Lua 5.4",
        LuaLanguageLevel.LuaJit2 => "LuaJIT2",
        LuaLanguageLevel.LuaJit => "LuaJIT",
        LuaLanguageLevel.LuaJit3 => "LuaJIT3",
        LuaLanguageLevel.Lua55 => "Lua 5.5",
        _ => level.ToString(),
    };
}
