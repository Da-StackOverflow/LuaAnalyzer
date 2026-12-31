using LuaAnalyzer.Analysis;
using System.Text.Json;
namespace LuaAnalyzer.Tests;

public class CoreUriTests
{
    [Theory]
    [InlineData("test.lua")]
    [InlineData("新建文件夹/test main.lua")]
    [InlineData("nested/%20#test.lua")]
    public void RoundTrip(string relative)
    {
        var root=Path.GetFullPath("/engine");
        var path=Path.GetFullPath(relative,root);
        var uri=FileUriCodec.FromPath(path);
        Assert.Equal(path,FileUriCodec.ToPath(uri));
        Assert.Equal(relative,Path.GetRelativePath(root,FileUriCodec.ToPath(uri)).Replace('\\','/'));
        var ws=new Workspace([root]);
        Assert.Equal(0,ws.GetOrCreateFileId(path));
        Assert.Equal(1,ws.GetOrCreateFileId(path+"2"));
        Assert.Equal(0,ws.SetFileContent(uri,"return 1"));
        Assert.Equal("return 1",ws.FileById(0).Text);
        Assert.Null(ws.FileById(1));
        Assert.Equal(0,ws.SetFileContent(uri,null));
        Assert.Null(ws.FileById(0));
        Assert.Equal(0,ws.FindFileId(path));
    }
    [Theory]
    [InlineData("file:///c%3a/%E6%96%B0%E5%BB%BA%E6%96%87%E4%BB%B6%E5%A4%B9","新建文件夹")]
    [InlineData("file:///c%3A/Users//username/Desktop/learn/test%20main/test.lua","Users//username/Desktop/learn/test main/test.lua")]
    public void EncodedDrive(string text,string tail)
    {
        Assert.Equal((OperatingSystem.IsWindows()?"C:/":"/c:/")+tail,FileUriCodec.ToPath(new Uri(text)).Replace('\\','/'));
    }
    [Theory]
    [InlineData("file:///C:/%FF.lua")]
    [InlineData("file:///C:/%C3%28.lua")]
    [InlineData("file:///C:/%00.lua")]
    [InlineData("https://example.org/main.lua")]
    public void RejectInvalid(string input)
    {
        var uri=new Uri(input);
        Assert.Null(FileUriCodec.ToPath(uri));
        var ws=new Workspace(["/engine"]);
        Assert.Throws<ArgumentException>(()=>ws.SetFileContent(uri,"return 1"));
        Assert.Null(ws.GetFilePath(0));
    }
    public static IEnumerable<object[]> Contracts()
    {
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"CoreDiagnosticContracts.json")));
        foreach(var item in doc.RootElement.EnumerateArray())
            yield return [item.GetProperty("id").GetString(),item.GetProperty("checks").GetRawText()];
    }
    [Theory,MemberData(nameof(Contracts))]
    public void CoreDiagnosticContracts(string id,string json)
    {
        using var checks=JsonDocument.Parse(json);
        var prior=new List<string>();
        foreach(var check in checks.RootElement.EnumerateArray())
        {
            var code=check[0].GetString();
            var ws=new Workspace(["/engine"],analyzerConfig:ProjectConfig.Parse(JsonSerializer.Serialize(new { diagnostics=new { enables=new[]{code} } })));
            for(int i=0;i<prior.Count;i++) ws.AddFile($"/engine/prior{i}.lua",prior[i]);
            var file=ws.AddFile("/engine/main.lua",check[1].GetString());
            ws.Analyze();
            Assert.True(check[2].GetBoolean()==file.Model.Diagnostics.Any(d=>d.Code==code),$"{id}: {code} expected={check[2]}\n{file.Text}");
            prior.Add(file.Text);
        }
    }
}
