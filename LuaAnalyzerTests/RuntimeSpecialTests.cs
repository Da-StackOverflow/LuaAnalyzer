using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using Xunit;

namespace LuaAnalyzer.Tests;

public class RuntimeSpecialTests
{
    [Theory]
    [InlineData("require", LuaSyntaxKind.RequireCallExpr)]
    [InlineData("assert", LuaSyntaxKind.AssertCallExpr)]
    [InlineData("error", LuaSyntaxKind.ErrorCallExpr)]
    [InlineData("type", LuaSyntaxKind.TypeCallExpr)]
    [InlineData("setmetatable", LuaSyntaxKind.SetmetatableCallExpr)]
    [InlineData("none", LuaSyntaxKind.CallExpr)]
    [InlineData("Require", LuaSyntaxKind.CallExpr)]
    public void Alias(string kind, LuaSyntaxKind expected)
    {
        var config = ProjectConfig.Parse("{\"runtime.special\":{\"custom\":\"" + kind + "\"}}");
        var model = SemanticModel.Analyze("local x=custom('dep')", analyzerConfig: config);
        Assert.Contains(model.SyntaxTree.Root.DescendantsAndSelf(), n => n.SyntaxKind == expected);
    }

    [Theory]
    [InlineData("!=", "return !a")]
    [InlineData("!", "return a != b")]
    public void IndependentOperators(string symbol, string rejected)
    {
        var config = ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\"" + symbol + "\"]}");
        Assert.True(LuaParser.Parse(rejected, config.CreateParserConfig()).HasSyntaxErrors);
    }

    [Theory]
    [InlineData("+=")][InlineData("-=")][InlineData("*=")][InlineData("/=")]
    [InlineData("%=")][InlineData("^=")][InlineData("//=")][InlineData("&=")]
    [InlineData("|=")][InlineData("<<=")][InlineData(">>=")]
    public void CompoundFlow(string op)
    {
        var config = ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\"" + op + "\"]}");
        var operand = op is "&=" or "|=" or "<<=" or ">>=" or "//=" ? "2" : "2.5";
        var model = SemanticModel.Analyze($"local x=1\nlocal t={{n=1}}\nlocal a=t\nx {op} {operand}\na.n {op} {operand}\nlocal y=x\nlocal z=t.n", analyzerConfig:config);
        var expected = op is "&=" or "|=" or "<<=" or ">>=" or "//=" ? LuaType.Integer : LuaType.Number;
        Assert.Equal(expected, model.FindSymbol("y").Type);
        Assert.Equal(expected, model.FindSymbol("z").Type);
    }

    [Theory]
    [InlineData("/", "2")][InlineData("^", "2")][InlineData("//", "2.5")]
    public void NumericResult(string op, string right)
    {
        var config = ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\"" + op + "=\"]}");
        var m = SemanticModel.Analyze($"local x=3\nlocal y=x {op} {right}\nx {op}= {right}\nlocal z=x", analyzerConfig:config);
        Assert.Equal(LuaType.Number, m.FindSymbol("y").Type);
        Assert.Equal(LuaType.Number, m.FindSymbol("z").Type);
    }

    [Theory]
    [InlineData("ensure(x)")]
    [InlineData("if x == nil then fail('missing') end")]
    [InlineData("if kind(x) ~= 'string' then return end")]
    public void AliasFlow(string guard)
    {
        var config = ProjectConfig.Parse("""{"runtime.special":{"ensure":"assert","fail":"error","kind":"type"}}""");
        var m = SemanticModel.Analyze($"---@type string?\nlocal x\n{guard}\nlocal y=x", analyzerConfig:config);
        Assert.Equal(LuaType.String, m.FindSymbol("y").Type);
    }

    [Theory]
    [InlineData("ensure", "ensure(x)")]
    [InlineData("assert", "assert(x)")]
    [InlineData("fail", "if x == nil then fail('missing') end")]
    [InlineData("error", "if x == nil then error('missing') end")]
    [InlineData("kind", "if kind(x) ~= 'string' then return end")]
    [InlineData("type", "if type(x) ~= 'string' then return end")]
    public void ShadowedFlow(string name,string guard)
    {
        var config = ProjectConfig.Parse("""{"runtime.special":{"ensure":"assert","fail":"error","kind":"type"}}""");
        var m = SemanticModel.Analyze($"local function {name}(arg) return 'string' end\n---@type string?\nlocal x\n{guard}\nlocal y=x", analyzerConfig:config);
        // Joining both branches expands the nullable annotation into an explicit union.
        Assert.Equal(name is "error" or "fail" ? "string | nil" : "string?",m.FindSymbol("y").Type.DisplayName);
    }

    [Fact]
    public void CompoundConstTargetOnly()
    {
        var config = ProjectConfig.Parse("""{"runtime":{"version":"Lua5.4","nonstandardSymbol":["+="]}}""");
        const string source = "local x <const> = 1\nlocal y <const> = 2\nx += y";
        var m = SemanticModel.Analyze(source, analyzerConfig:config);
        var issue = Assert.Single(m.Diagnostics, d => d.Code == "local-const-reassign");
        Assert.Equal(source.LastIndexOf('x'), issue.Range.Start);
    }

    [Fact]
    public void ModuleAndPrecedence()
    {
        var config = ProjectConfig.Parse("""{"runtime":{"special":{"import":"assert"},"requireLikeFunction":["import"]}}""");
        var ws = new Workspace(analyzerConfig: config);
        ws.AddFile("dep.lua", "return {run=function() end}", "game.dep");
        const string source = "local run=import('game/dep').run";
        var file = ws.AddFile("main.lua", source);
        ws.Analyze();
        Assert.IsType<FunctionType>(file.Model.FindSymbol("run").Type);
        var plain = SemanticModel.Analyze(source, new ParserConfig(), config);
        Assert.DoesNotContain(plain.SyntaxTree.Root.DescendantsAndSelf(), n => n.SyntaxKind == LuaSyntaxKind.RequireCallExpr);
    }

    [Theory]
    [InlineData("+=")][InlineData("-=")][InlineData("*=")][InlineData("/=")]
    [InlineData("%=")][InlineData("^=")][InlineData("//=")][InlineData("&=")]
    [InlineData("|=")][InlineData("<<=")][InlineData(">>=")]
    [InlineData("&&", "return a && b")][InlineData("||", "return a || b")]
    [InlineData("!=", "return a != b")][InlineData("!", "return !a")]
    [InlineData("/**/", "/* test */ return 1")][InlineData("//", "// comment\nreturn 1")]
    [InlineData("continue", "while true do continue end")][InlineData("`", "return `test`")]
    public void Extension(string symbol, string text = null)
    {
        text ??= $"x {symbol} 1";
        var config = ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\"" + symbol + "\"]}");
        Assert.False(LuaParser.Parse(text, config.CreateParserConfig()).HasSyntaxErrors);
        Assert.True(LuaParser.Parse(text, new AnalyzerConfig().CreateParserConfig()).HasSyntaxErrors);
    }
}
