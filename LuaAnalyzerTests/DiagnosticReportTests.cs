using LuaAnalyzer.Analysis;
using System.Text.Json;
namespace LuaAnalyzer.Tests;
public class DiagnosticReportTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FilePosition(bool json)
    {
        var model=SemanticModel.Analyze("-- note\n  missing()",analyzerConfig:new AnalyzerConfig());
        using var writer=new StringWriter();
        DiagnosticReport.Write([("demo.lua",model)],writer,json);
        if (!json) { Assert.Contains("demo.lua:2:3:",writer.ToString()); return; }
        using var doc=JsonDocument.Parse(writer.ToString());
        var d=Assert.Single(doc.RootElement.EnumerateArray(),x=>x.GetProperty("code").GetString()=="undefined-global");
        Assert.Equal(2,d.GetProperty("line").GetInt32());
        Assert.Equal(3,d.GetProperty("column").GetInt32());
    }
    [Theory]
    [InlineData("--severity","invalid")]
    [InlineData("-f","xml")]
    [InlineData("--output","report.txt")]
    [InlineData("--ignore","[")]
    public void InvalidOption(string option,string value)
    {
        using var output=new StringWriter();
        using var error=new StringWriter();
        Assert.Equal(2,CheckCommand.Run(["--check",option,value,"."],output,error));
        Assert.Empty(output.ToString());
        Assert.NotEmpty(error.ToString());
    }
    [Theory]
    [InlineData(DiagnosticReport.Format.Github)]
    [InlineData(DiagnosticReport.Format.Json)]
    [InlineData(DiagnosticReport.Format.Sarif)]
    public void StructuredReport(DiagnosticReport.Format format)
    {
        var model=SemanticModel.Analyze("-- note\r\n  missing()",analyzerConfig:new AnalyzerConfig());
        using var output=new StringWriter();
        DiagnosticReport.Write([("a,b%.lua",model)],output,format);
        if(format==DiagnosticReport.Format.Github)
        {
            Assert.Contains("file=a%2Cb%25.lua,line=2,col=3,endLine=2,",output.ToString());
            return;
        }
        using var json=JsonDocument.Parse(output.ToString());
        if(format==DiagnosticReport.Format.Json)
        {
            var diagnostic=json.RootElement[0].GetProperty("diagnostics")[0];
            Assert.Equal(1,diagnostic.GetProperty("range").GetProperty("start").GetProperty("line").GetInt32());
            Assert.Equal(JsonValueKind.Number,diagnostic.GetProperty("severity").ValueKind);
            return;
        }
        var result=json.RootElement.GetProperty("runs")[0].GetProperty("results")[0];
        var region=result.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("region");
        Assert.Equal(2,region.GetProperty("startLine").GetInt32());
        Assert.Equal(3,region.GetProperty("startColumn").GetInt32());
    }
    [Fact]
    public void Clean()
    {
        using var writer=new StringWriter();
        Assert.Equal(0,DiagnosticReport.Write([("clean.lua",SemanticModel.Analyze("return 1"))],writer,true));
        Assert.Equal("[]",writer.ToString().Trim());
    }
}
