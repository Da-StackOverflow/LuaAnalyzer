using LuaAnalyzer.Analysis;
using V = LuaAnalyzer.Analysis.ModuleVisibility;
namespace LuaAnalyzer.Tests;

public class CoreModuleIndexTests
{
    [Theory, InlineData(false), InlineData(true)]
    public void Paths(bool multiple)
    {
        var ws = new Workspace(multiple ? ["/src", "/lib"] : ["/src"]);
        foreach (var (path, name) in new[] { ("/src/test.lua", "test"), ((multiple ? "/lib" : "/src") + "/test2/init.lua", "test2"), ("/src/test3/hhhhiii.lua", "test3.hhhhiii") })
        {
            var file = ws.AddFile(path, "");
            Assert.Same(file, ws.FileById(file.FileId));
            Assert.Same(file, ws.FindModule(name));
            Assert.Equal(name, file.ModuleName);
            Assert.Equal(name.Split('.').Last(), file.ModuleLeaf);
            Assert.Equal(V.Default, file.Visibility);
        }
        Assert.Null(ws.FindModule("test3.hhhhiii.notfound"));
    }
    [Fact]
    public void Nodes()
    {
        var ws = new Workspace(["/src"]);
        var root = ws.AddFile("/src/test.lua", "");
        ws.AddFile("/src/test/aaa.lua", "");
        ws.AddFile("/src/test/hhhhiii.lua", "");
        var node = ws.FindModuleNode("test");
        Assert.Same(root,node.File);
        Assert.True(node.Children.SetEquals(["aaa","hhhhiii"]));
        ws.RemoveFile(root.Path);
        Assert.Null(ws.FindModuleNode("test").File);
        ws.RemoveFile("/src/test/aaa.lua");
        ws.RemoveFile("/src/test/hhhhiii.lua");
        Assert.Null(ws.FindModuleNode("test"));
    }
    [Fact]
    public void Factorio()
    {
        var ws = new Workspace(["/mods"],analyzerConfig:new AnalyzerConfig { ModuleMap=[new("^__(.*)__(.*)$","$1$2"),new(@"^(.*)\.lua$","$1")] });
        var file = ws.AddFile("/mods/signalstrings/signalstrings.lua", "");
        Assert.Equal("signalstrings.signalstrings",file.ModuleName);
        foreach(var path in new[]{"__signalstrings__/signalstrings.lua","__signalstrings__.signalstrings","__signalstrings__/signalstrings"}) Assert.Same(file,ws.FindModule(path));
    }
    [Fact]
    public void Merge()
    {
        foreach(var a in Enum.GetValues<V>())
        foreach(var b in Enum.GetValues<V>())
            Assert.Equal(a==V.Hide || b==V.Hide ? V.Hide : b==V.Default ? a : b,a.Merge(b));
        Assert.True(V.Default.Allows(false)); Assert.True(V.Default.Allows(true));
        Assert.True(V.Public.Allows(false)); Assert.False(V.Internal.Allows(false));
        Assert.True(V.Internal.Allows(true)); Assert.False(V.Hide.Allows(true));
    }
    [Theory]
    [InlineData("A={}\nreturn A",V.Default)]
    [InlineData("---@internal\nA={}\nreturn A",V.Internal)]
    [InlineData("B={}\n---@internal\nreturn B",V.Default)]
    [InlineData("---@internal\nreturn {}",V.Internal)]
    [InlineData("---@public\nreturn {}",V.Public)]
    [InlineData("---@meta no-require\n\n---@public\nA={}\nreturn A",V.Hide)]
    public void Source(string text,V expected)
    {
        var ws=new Workspace(["/src"]);
        var f=ws.AddFile("/src/a.lua",text); ws.Analyze();
        Assert.Equal(expected,f.Visibility);
        Assert.True(ws.SetModuleVisibility(f.FileId,V.Hide));
        ws.Analyze(); Assert.Equal(V.Hide,f.Visibility);
        Assert.True(ws.SetModuleVisibility(f.FileId,V.Default));
        Assert.Equal(expected,f.Visibility);
    }
    [Fact]
    public void Annotation()
    {
        var ws=new Workspace(["/src"]);
        ws.AddFile("/src/a.lua","local a={} return a");
        ws.AddFile("/src/db.lua","---@module \"a\"\naaa={}");
        var query=ws.AddFile("/src/query.lua","local t=aaa"); ws.Analyze();
        Assert.IsType<ModuleType>(query.Model.FindSymbol("t").Type);
    }
}
