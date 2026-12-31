using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class AnalysisErrorTests
{
    [Theory]
    [InlineData("return ...",0)]
    [InlineData("local function f() return ... end",1)]
    [InlineData("local function f(a,...) return ... end",0)]
    [InlineData("local function f(...) return function() return ... end end",1)]
    [InlineData("return '\\xGG'",1)]
    [InlineData("return '\\x01'",0)]
    [InlineData("return '\\\\xGG'",0)]
    [InlineData("return [[\\xGG]]",0)]
    [InlineData("return '\\u{110000}'",1)]
    [InlineData("return '\\u{d800}'",1)]
    [InlineData("return '\\u{10ffff}'",0)]
    [InlineData("return 0xFFFFFFFFFFFFFFFF, 0x1.8p3, 1e-2",0)]
    [InlineData("return 0x",1)]
    [InlineData("return 1e+",1)]
    public void Syntax(string src,int count)
    {
        Assert.Equal(count,SemanticModel.Analyze(src).Diagnostics.Count(d=>d.Code=="syntax-error"));
        var config=new AnalyzerConfig{DisabledDiagnostics=new HashSet<string>{"syntax-error"}};
        Assert.DoesNotContain(SemanticModel.Analyze(src,analyzerConfig:config).Diagnostics,d=>d.Code=="syntax-error");
    }

    [Theory]
    [InlineData("Pair",1)]
    [InlineData("Pair<number>",1)]
    [InlineData("Pair<number,string>",0)]
    [InlineData("table<string,Pair>",1)]
    [InlineData("Box",0)]
    [InlineData("Holder",1)]
    [InlineData("Holder<string>",0)]
    public void Generic(string name,int count)
    {
        var ws=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        var f=ws.AddFile("/proj/f.lua",$"---@type {name}\nlocal x");
        ws.AddFile("/proj/t.lua","---@class Pair<T,U>\nlocal P={}\n---@class Box<T=string>\nlocal B={}\n---@class Holder<T,U=string>\nlocal H={}");
        ws.Analyze();
        Assert.Equal(count,f.Model.Diagnostics.Count(d=>d.Code=="missing-type-argument"));
    }

    [Theory]
    [InlineData("---@field x string\nlocal t={}",1)]
    [InlineData("---@class X\n---@field x string\nlocal t={}",0)]
    public void Fields(string src,int count) => Assert.Equal(count,SemanticModel.Analyze(src,analyzerConfig:new AnalyzerConfig()).Diagnostics.Count(d=>d.Code=="annotation-usage-error"));

    [Theory]
    [InlineData("local = 1", "syntax-error")]
    [InlineData("---@class\nlocal x={}", "doc-syntax-error")]
    public void ParserErrorsArePublishedOnce(string src, string code)
    {
        var ws = new Workspace(["/proj"], analyzerConfig:new AnalyzerConfig());
        var file = ws.AddFile("/proj/error.lua", src);
        ws.Analyze();
        var errors = file.Model.SyntaxTree.Errors;
        Assert.NotEmpty(errors);
        var diagnostics = new LanguageService(ws).DiagnosticsInText(src, file.Path);
        Assert.Equal(errors.Count, diagnostics.Count(d => d.Code == code));
        Assert.Equal(errors.Count, ws.Diagnostics.Count(d => d.Code == code));
        Assert.Contains(diagnostics, d => d.Code == code && d.Range.Equals(errors.First().Range));
    }

    [Fact]
    public void DiagnosticsBelongOnlyToCurrentText()
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/a.lua","return '\\xGG'");
        ws.AddFile("/proj/b.lua","return '\\u{d800}'");
        ws.Analyze();
        var service=new LanguageService(ws);
        Assert.Equal(2,ws.Diagnostics.Count(d=>d.Code=="syntax-error"));
        Assert.Single(service.DiagnosticsInText("return '\\xGG'","/proj/a.lua"),d=>d.Code=="syntax-error");
        Assert.DoesNotContain(service.DiagnosticsInText("return 'fixed text'","/proj/a.lua"),d=>d.Code=="syntax-error");
    }
}
