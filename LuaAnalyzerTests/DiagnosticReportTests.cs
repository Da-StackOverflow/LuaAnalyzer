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
        var model=SemanticModel.Analyze("-- note\n  missing()",emmyrc:new Emmyrc());
        using var writer=new StringWriter();
        DiagnosticReport.Write([("demo.lua",model)],writer,json);
        if (!json) { Assert.Contains("demo.lua:2:3:",writer.ToString()); return; }
        using var doc=JsonDocument.Parse(writer.ToString());
        var d=Assert.Single(doc.RootElement.EnumerateArray(),x=>x.GetProperty("code").GetString()=="undefined-global");
        Assert.Equal(2,d.GetProperty("line").GetInt32());
        Assert.Equal(3,d.GetProperty("column").GetInt32());
    }
    [Fact]
    public void Clean()
    {
        using var writer=new StringWriter();
        Assert.Equal(0,DiagnosticReport.Write([("clean.lua",SemanticModel.Analyze("return 1"))],writer,true));
        Assert.Equal("[]",writer.ToString().Trim());
    }
}
