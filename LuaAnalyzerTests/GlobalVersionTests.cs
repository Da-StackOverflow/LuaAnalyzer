using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;

public class GlobalVersionTests
{
    [Theory]
    [InlineData(LuaLanguageLevel.Lua51, "loadstring", true)]
    [InlineData(LuaLanguageLevel.Lua54, "loadstring", false)]
    [InlineData(LuaLanguageLevel.Lua53, "warn", false)]
    [InlineData(LuaLanguageLevel.Lua54, "warn", true)]
    [InlineData(LuaLanguageLevel.Lua52, "rawlen", true)]
    [InlineData(LuaLanguageLevel.LuaJit, "rawlen", false)]
    public void LanguageServiceVisibility(LuaLanguageLevel level, string name, bool available)
    {
        var service = new LanguageService(new Workspace(analyzerConfig: new AnalyzerConfig { RuntimeVersion = level }));
        var hover = service.HoverInText(name + "()", 1);
        Assert.Equal(available, hover.Type is FunctionType);
        var signature = service.SignatureHelpInText(name + "(", name.Length + 1);
        Assert.Equal(available, signature != null);
        if (available) Assert.Equal(hover.Type.DisplayName, signature.Label);
    }

    [Theory]
    [InlineData("loadstring", 51, 51)]
    [InlineData("getfenv", 51, 51)]
    [InlineData("setfenv", 51, 51)]
    [InlineData("newproxy", 51, 51)]
    [InlineData("module", 51, 51)]
    [InlineData("unpack", 51, 51)]
    [InlineData("rawlen", 52, 55)]
    [InlineData("warn", 54, 55)]
    [InlineData("utf8", 53, 55)]
    public void Visibility(string name, int first, int last)
    {
        foreach (var level in Enum.GetValues<LuaLanguageLevel>())
        {
            int number = level switch { LuaLanguageLevel.Lua52 => 52, LuaLanguageLevel.Lua53 => 53,
                LuaLanguageLevel.Lua54 => 54, LuaLanguageLevel.Lua55 => 55, _ => 51 };
            bool expected = number >= first && number <= last;
            var config = new AnalyzerConfig { RuntimeVersion = level };
            var model = SemanticModel.Analyze("local x=" + name, analyzerConfig: config);
            Assert.Equal(!expected, model.Diagnostics.Any(d => d.Code == "undefined-global"));
            var service = new LanguageService(new Workspace(analyzerConfig: config));
            Assert.Equal(expected, service.CompleteInText(name, name.Length).Any(x => x.Label == name));
        }
    }

    [Theory]
    [InlineData("local r=rawlen('x')", "integer")]
    [InlineData("local r=_VERSION", "string")]
    [InlineData("local r=load('x')", "function?")]
    [InlineData("local f,r=loadfile()", "string?")]
    [InlineData("local rawlen=function() return 's' end; local r=rawlen()", "string")]
    public void Result(string src, string expected) => Assert.Equal(expected,
        SemanticModel.Analyze(src, analyzerConfig: new AnalyzerConfig { RuntimeVersion = LuaLanguageLevel.Lua54 }).FindSymbol("r").Type.DisplayName);
}
