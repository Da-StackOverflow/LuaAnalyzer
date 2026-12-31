using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using Xunit;
namespace LuaAnalyzer.Tests;

public class ProjectConfigTests
{
    [Theory]
    [InlineData("Lua 5.4",LuaLanguageLevel.Lua54)]
    [InlineData("Lua5.1",LuaLanguageLevel.Lua51)]
    [InlineData("LuaJIT 2",LuaLanguageLevel.LuaJit2)]
    [InlineData("LuaLatest",LuaLanguageLevel.Lua55)]
    public void Versions(string input,LuaLanguageLevel expected)
    {
        var config = ProjectConfig.Parse("{\"runtime.version\":\""+input+"\"}");
        Assert.Equal(expected,config.CreateParserConfig().Level);
        Assert.Equal(expected >= LuaLanguageLevel.Lua55,config.IsDiagnosticEnabled("iter-variable-reassign"));
    }

    [Fact]
    public void Disabled()
    {
        var config = ProjectConfig.Parse("""{"diagnostics":{"enable":false}}""");
        Assert.Empty(SemanticModel.Analyze("---@diagnostic enable: unused\nlocal x=1",analyzerConfig:config).Diagnostics);
    }

    [Theory]
    [InlineData(".emmyrc.json")]
    [InlineData(".emmyrc.jsonc")]
    [InlineData(".emmyrc")]
    public void FromDisk(string name)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllText(Path.Combine(root.FullName,name), """
                { // project
                  "runtime":{"extensions":["luax"],"version":"Lua5.4"},
                  "workspace":{"workspaceRoots":["src"],"library":[{"path":"lib"}]},
                  "diagnostics":{"disable":["unnecessary-assert"],"enables":["unknown-doc-tag"],
                    "globals":["engine"],"severity":{"unused":"Information"}},
                  "doc":{"knownTags":["custom"]},
                }
                """);
            File.WriteAllText(Path.Combine(root.CreateSubdirectory("src").FullName,"main.luax"),"---@custom\nlocal x=engine\nassert(true)");
            File.WriteAllText(Path.Combine(root.CreateSubdirectory("lib").FullName,"lib.lua"),"return {}");
            File.WriteAllText(Path.Combine(root.FullName,"excluded.lua"),"local y=1");
            var ws = Workspace.OpenProject(root.FullName);
            ws.Analyze();
            Assert.Equal(2,ws.Files.Count);
            Assert.True(ws.Config.IsDiagnosticEnabled("unknown-doc-tag"));
            Assert.Equal(LuaLanguageLevel.Lua54,ws.ParserConfig.Level);
            Assert.DoesNotContain(ws.Diagnostics,d=>d.Code is "undefined-global" or "unknown-doc-tag" or "unnecessary-assert");
            Assert.Equal(DiagnosticSeverity.Information,Assert.Single(ws.Diagnostics,d=>d.Code=="unused").Severity);
        }
        finally { root.Delete(true); }
    }
}
