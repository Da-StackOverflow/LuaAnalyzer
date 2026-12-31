using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Tests;

public class AnalyzerEditorConfigTests
{
	[Fact]
	public void EditorDefaultsPreserveWorkspaceAndDiagnosticRules()
	{
		var config = AnalyzerConfig.Editor.WithStandardLibrary(false);
		Assert.True(AnalyzerConfig.Editor.LoadStandardLibrary);
		Assert.Equal("NetProtoID", config.LuaJumpProtoId);
		Assert.Equal(LuaLanguageLevel.Lua53, config.RuntimeVersion);
		Assert.False(config.LocalHint);
		Assert.True(config.ParamHint);
		Assert.Equal("/", config.AutoRequireSeparator);
		Assert.Equal("Net/A", config.ApplyModuleMap("GameScripts/Net/A"));
		Assert.Equal("NetConst", config.ApplyModuleMap("Protos/NetConst"));
		Assert.True(config.ShouldIgnore("D:/Lua/Configs_CN/A.lua"));
		Assert.True(config.ShouldIgnore("D:/Lua/Cfg.lua"));
		Assert.True(config.IsGlobal("CS"));
		Assert.False(config.IsDiagnosticEnabled("undefined-global"));
		Assert.False(config.IsDiagnosticEnabled("iter-variable-reassign"));
		Assert.True(config.IsDiagnosticEnabled("preferred-local-alias"));
		Assert.False(AnalyzerConfig.Default.IsDiagnosticEnabled("preferred-local-alias"));
	}
}
