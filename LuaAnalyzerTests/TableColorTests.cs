using LuaAnalyzer.Analysis;
using static LuaAnalyzer.Analysis.SemanticTokenType;

namespace LuaAnalyzer.Tests;

public class TableColorTests
{
	[Theory]
	[InlineData("EntityResWindow:RefreshLeftInfo", Method)]
	[InlineData("EntityResWindow.RefreshLeftInfo", Method)]
	[InlineData("RefreshLeftInfo", Function)]
	public void FunctionDeclarationColors(string name, SemanticTokenType expected)
	{
		var ws = new Workspace(["/proj"]);
		var file = ws.AddFile("/proj/view.lua", $"EntityResWindow = {{}}\nfunction {name}() end\nprint(self.RefreshLeftInfo)");
		ws.Analyze();
		var tokens = new LanguageService(ws).SemanticTokens(file.Path);
		var declaration = tokens.Single(t => t.Range.Start == file.Text.IndexOf("RefreshLeftInfo", StringComparison.Ordinal));
		Assert.Equal(expected, declaration.Type);
		Assert.Equal(SemanticTokenModifier.Declaration, declaration.Modifier);
		Assert.Equal(Property, tokens.Single(t => t.Range.Start == file.Text.LastIndexOf("RefreshLeftInfo", StringComparison.Ordinal)).Type);
	}

	[Fact]
	public void GlobalAndLocalFunctionColors()
	{
		var ws = new Workspace(["/proj"]);
		ws.AddFile("/proj/core.lua", "function IsNil(obj) return obj == nil end");
		var file = ws.AddFile("/proj/view.lua", "local function check(x) return IsNil(x) end\nlocal cb = function() end\nRun = function() end\ncheck(cb)\ncb()\nRun()\nlocal ref = IsNil\nlocal obj = {}\nprint(obj.IsNil)");
		ws.Analyze();
		var tokens = new LanguageService(ws).SemanticTokens(file.Path);
		foreach (var token in tokens)
		{
			var name = file.Text[token.Range.Start..token.Range.End];
			if (name is "check" or "cb" or "Run" or "IsNil")
			{
				Assert.Equal(token.Range.Start == file.Text.LastIndexOf("IsNil", StringComparison.Ordinal) ? Property : Function, token.Type);
			}
		}
		Assert.Equal(9, tokens.Count(t => t.Type == Function && file.Text[t.Range.Start..t.Range.End] != "print" && file.Text[t.Range.Start..t.Range.End] != "ref"));
	}

	[Fact]
	public void TableColorsAcrossGlobalRequire()
	{
		var ws = new Workspace(["/proj"]);
		var data = ws.AddFile("/proj/types.lua", "local const = {}\nconst.Mode = {A=1,B='s',C=-1}\nconst.Mixed={A=1,B=true}\nreturn const", "types");
		ws.AddFile("/proj/init.lua", "ServerConst = require 'types'\nManorConst = {}");
		var use = ws.AddFile("/proj/use.lua", "local M = {}\nlocal hidden = {}\nlocal E={A=1}\nprint(ManorConst, ServerConst.Mode.A, ServerConst.Mixed)\nfunction M.run(ManorConst) print(ManorConst) end\nreturn M");
		ws.Analyze();
		var service = new LanguageService(ws);
		SemanticTokenType At(LuaFile file, string name, bool last = false)
		{
			var start = last ? file.Text.LastIndexOf(name, StringComparison.Ordinal) : file.Text.IndexOf(name, StringComparison.Ordinal);
			return service.SemanticTokens(file.Path).Single(t => t.Range.Start == start).Type;
		}
		Assert.Equal(Class, At(data, "const"));
		Assert.Equal(Class, At(data, "const", true));
		Assert.Equal(SemanticTokenType.Enum, At(data, "Mode"));
		Assert.Equal(Class, At(data, "Mixed"));
		Assert.Equal(Class, At(use, "M"));
		Assert.Equal(Class, At(use, "M", true));
		Assert.Equal(Variable, At(use, "hidden"));
		Assert.Equal(SemanticTokenType.Enum, At(use, "E"));
		Assert.Equal(Class, At(use, "ManorConst"));
		Assert.Equal(Parameter, At(use, "ManorConst", true));
		Assert.Equal(Class, At(use, "ServerConst"));
		Assert.Equal(SemanticTokenType.Enum, At(use, "Mode"));
		Assert.Equal(Class, At(use, "Mixed"));
		Assert.Equal(EnumMember, At(data, "A=1"));
		Assert.Equal(EnumMember, At(use, "A,"));
	}
}
