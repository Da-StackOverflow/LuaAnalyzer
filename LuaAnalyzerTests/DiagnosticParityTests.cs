using LuaAnalyzer.Analysis;
using System.Text.Json;
namespace LuaAnalyzer.Tests;

public class DiagnosticParityTests
{
    [Theory]
    [InlineData("",false)]
    [InlineData("---@diagnostic enable: undefined-global\n",true)]
    [InlineData("---@meta\n",false)]
    [InlineData("---@meta\n---@diagnostic enable: undefined-global\n",true)]
    [InlineData("---@diagnostic enable: undefined-global\n---@diagnostic disable-next-line: undefined-global\n",false)]
    public void OverrideOrder(string prefix, bool expected)
    {
        var config=ProjectConfig.Parse("""{"diagnostics":{"disable":["undefined-global"],"enables":["undefined-global"]}}""");
        var model=SemanticModel.Analyze(prefix+"missing()",analyzerConfig:config);
        Assert.Equal(expected,model.Diagnostics.Any(d=>d.Code=="undefined-global"));
        Assert.False(config.IsDiagnosticEnabled("undefined-global"));
    }

    [Theory]
    [InlineData("---@meta\n")]
    [InlineData("---@meta lib\r\n")]
    public void MetaDoesNotLeak(string prefix)
    {
        var config=ProjectConfig.Parse("""{"diagnostics.enables":["undefined-global"]}""");
        Assert.Empty(SemanticModel.Analyze(prefix+"missing()",analyzerConfig:config).Diagnostics);
        Assert.Contains(SemanticModel.Analyze("missing()",analyzerConfig:config).Diagnostics,d=>d.Code=="undefined-global");
    }

    [Theory]
    [InlineData("{}",500)]
    [InlineData("{\"diagnostics.diagnosticInterval\":0}",0)]
    [InlineData("{\"diagnostics\":{\"diagnosticInterval\":125}}",125)]
    public void Interval(string json,int value) => Assert.Equal((ulong)value,ProjectConfig.Parse(json).DiagnosticInterval);

    [Theory]
    [InlineData("1")]
    [InlineData("\"1\"")]
    [InlineData("\"Error, Warning\"")]
    [InlineData("null")]
    public void RejectInvalidSeverity(string value) => Assert.Throws<JsonException>(()=>ProjectConfig.Parse("{\"diagnostics.severity\":{\"unused\":"+value+"}}"));

    [Theory]
    [InlineData("local k='a' require(k) require('a')",1)]
    [InlineData("local k='a' require('a') require((k))",1)]
    [InlineData("local k='a' require(k) k='b' require(k)",0)]
    [InlineData("local k='a' do require(k) end do require(k) end",0)]
    [InlineData("local k='a' local x=require(k).x require('a')",0)]
    public void ConstantImports(string text,int expected) => Assert.Equal(expected,SemanticModel.Analyze(text,analyzerConfig:new AnalyzerConfig()).Diagnostics.Count(d=>d.Code=="duplicate-require"));

    private static string Report(string text, DiagnosticReport.Format format, string path="a.lua",string root=null,bool chinese=false)
    {
        using var output=new StringWriter();
        DiagnosticReport.Write([(path,SemanticModel.Analyze(text,analyzerConfig:new AnalyzerConfig()))],output,format,root:root,chinese:chinese);
        return output.ToString();
    }

    [Fact]
    public void JsonUsesUpstreamTagsAndUtf16()
    {
        const string src="local x='𐐀'; missing()";
        using var doc=JsonDocument.Parse(Report(src,DiagnosticReport.Format.Json));
        var items=doc.RootElement[0].GetProperty("diagnostics");
        var unused=Assert.Single(items.EnumerateArray(),d=>d.GetProperty("code").GetString()=="unused");
        Assert.Equal(1,unused.GetProperty("tags")[0].GetInt32());
        var missing=Assert.Single(items.EnumerateArray(),d=>d.GetProperty("code").GetString()=="undefined-global");
        Assert.Equal("EmmyLua",missing.GetProperty("source").GetString());
        Assert.False(missing.TryGetProperty("tags",out _));
        Assert.Equal(src.IndexOf("missing",StringComparison.Ordinal),missing.GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
    }

    [Theory]
    [InlineData("/proj/pkg/a.lua","pkg/a.lua")]
    [InlineData("/project/a.lua","/project/a.lua")]
    [InlineData("/proj/pkg/a,b%.lua","pkg/a%2Cb%25.lua")]
    public void GithubBoundary(string path,string expected) => Assert.Contains("file="+expected+",",Report("missing()",DiagnosticReport.Format.Github,path,"/proj"));

    [Theory]
    [InlineData("return 1",0)]
    [InlineData("missing()",1)]
    public void SarifEnvelope(string src,int count)
    {
        using var doc=JsonDocument.Parse(Report(src,DiagnosticReport.Format.Sarif));
        Assert.EndsWith("sarif-schema-2.1.0.json",doc.RootElement.GetProperty("$schema").GetString());
        Assert.Equal(count,doc.RootElement.GetProperty("runs")[0].GetProperty("results").GetArrayLength());
    }

    [Theory]
    [InlineData("require('pkg') require('pkg')","模块 'pkg' 已经加载过")]
    [InlineData("local f=42 f()","不能调用类型")]
    public void LocalizedText(string src,string expected) => Assert.Contains(expected,Report(src,DiagnosticReport.Format.Text,chinese:true));
}
