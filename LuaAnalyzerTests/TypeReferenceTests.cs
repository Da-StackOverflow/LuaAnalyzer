using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class TypeReferenceTests
{
    [Theory]
    [InlineData("---@type Missing\nlocal x", 1)]
    [InlineData("---@type table<string, Missing[]>\nlocal x", 1)]
    [InlineData("---@type number|string|boolean|nil\nlocal x", 0)]
    [InlineData("---@class Child: Missing\nlocal C={}", 1)]
    [InlineData("---@class Box<T>\n---@field value T\nlocal B={}\n---@type Box<number>\nlocal x", 0)]
    [InlineData("---@generic T\n---@param x T\n---@return T\nlocal function f(x) return x end\n---@type T\nlocal y", 1)]
    [InlineData("---@alias A B\n---@class B\nlocal B={}", 0)]
    [InlineData("---@return Missing\nlocal function f() end", 1)]
    public void Names(string source, int expected)
    {
        var model = SemanticModel.Analyze(source, analyzerConfig: new AnalyzerConfig());
        Assert.Equal(expected, model.Diagnostics.Count(d => d.Code == "type-not-found"));
        Assert.DoesNotContain(SemanticModel.Analyze(source).Diagnostics, d => d.Code == "type-not-found");
    }

    [Theory]
    [InlineData("inject-field", 0, 1)]
    [InlineData("undefined-field", 1, 0)]
    public void IndependentReadWriteDiagnostics(string disabled, int writes, int reads)
    {
        var config = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string> { disabled } };
        var model = SemanticModel.Analyze("---@class A\nlocal A={}\n---@type A\nlocal obj\nobj.newKey=1\nlocal v=obj.missing", analyzerConfig: config);
        Assert.Equal(writes, model.Diagnostics.Count(d => d.Code == "inject-field"));
        Assert.Equal(reads, model.Diagnostics.Count(d => d.Code == "undefined-field"));
    }

    [Theory]
    [InlineData("Child", "obj.extra=1", 1)]
    [InlineData("Child", "obj['extra']=1", 1)]
    [InlineData("Child", "obj.value=1", 0)]
    [InlineData("Child", "obj.value,obj.extra=1,2", 1)]
    [InlineData("Child", "obj[k]=1", 0)]
    [InlineData("Base<string>", "obj.other=1", 1)]
    [InlineData("Alias", "obj.value=1", 0)]
    [InlineData("Alias", "obj.extra=1", 1)]
    [InlineData("table<string,number>", "obj.extra=1", 0)]
    [InlineData("{ [number]: number }", "obj.extra=1", 1)]
    [InlineData("{ [string]: number }", "obj.extra=1", 0)]
    [InlineData("string[]", "obj[#obj+1]='a'", 0)]
    [InlineData("any", "obj.extra=1", 0)]
    public void Writes(string type, string body, int expected)
    {
        var ws = new Workspace(["/proj"], analyzerConfig: new AnalyzerConfig());
        var source = $"---@type {type}\nlocal obj\n{body}";
        var file = ws.AddFile("/proj/main.lua", source);
        ws.AddFile("/proj/types.lua", "---@class Base<T>\n---@field value T\nlocal B={}\n---@class Child: Base<number>\nlocal C={}\n---@alias Alias Child");
        ws.Analyze();
        var ds = file.Model.Diagnostics;
        Assert.DoesNotContain(ds, d => d.Code is "type-not-found" or "undefined-field");
        Assert.Equal(expected, ds.Count(d => d.Code == "inject-field"));
        if (expected == 1) Assert.Equal(source.IndexOf(body.Contains("other") ? "other" : body.Contains("'") ? "'extra'" : "extra", StringComparison.Ordinal), Assert.Single(ds, d => d.Code == "inject-field").Range.Start);
    }
}
