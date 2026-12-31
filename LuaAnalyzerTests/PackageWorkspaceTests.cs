using LuaAnalyzer.Analysis;
using Xunit;
namespace LuaAnalyzer.Tests;

public class PackageWorkspaceTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    public void Dispose() => root.Delete(true);
    private void Put(string name, string text = "return {}")
    {
        var path = Path.Combine(root.FullName,name);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path,text);
    }
    [Fact] public void IgnoredParentOfRoot()
    {
        Put("ignored/project/main.lua"); Put("ignored/project/ignored/skip.lua");
        var ws=Workspace.OpenProject(Path.Combine(root.FullName,"ignored/project"),new AnalyzerConfig {IgnoreDir=["ignored"]});
        Assert.Equal("main.lua",Assert.Single(ws.Files).FileName);
    }
    private Workspace Open(string json)
    {
        Put(".emmyrc.json", json);
        return Workspace.OpenProject(root.FullName);
    }

    [Theory]
    [InlineData("library")]
    [InlineData("packages")]
    [InlineData("workspaceRoots")]
    public void RootIgnoreBoundary(string section)
    {
        Put("deps/game/main.lua");Put("deps/game/test/skip.lua");Put("deps/game/a.skip.lua");Put("deps/other/no.lua");
        var cfg=new Dictionary<string,object>{["workspace."+section]=new[]{"deps/game"},["workspace.ignoreDir"]=new[]{"deps","test"},["workspace.ignoreGlobs"]=new[]{"**/*.skip.lua"}};
        var ws=Open(System.Text.Json.JsonSerializer.Serialize(cfg));
        Assert.Equal("main.lua",Assert.Single(ws.Files).FileName);
    }
    // lib.rs: sibling_package_workspace_folders_keep_distinct_workspace_ids
    [Fact] public void DistinctSiblingPackages()
    {
        Put("module/socket/init.lua", "return true\n");
        Put("module/net/init.lua", "return true\n");
        var ws=Open("""{"workspace":{"packages":["module/socket","module/net"]}}""");
        ws.Analyze();
        var socket=ws.FindModule("socket");
        var net=ws.FindModule("net");
        Assert.NotNull(socket);
        Assert.NotNull(net);
        Assert.NotEqual(socket.FileId,net.FileId);
        Assert.EndsWith("/module/socket", ws.LibraryOf(socket.Path));
        Assert.EndsWith("/module/net", ws.LibraryOf(net.Path));
        Assert.EndsWith("/socket/init.lua",socket.Path);
        Assert.EndsWith("/net/init.lua",net.Path);
    }
    [Theory]
    [InlineData("socket",false)]
    [InlineData("net",true)]
    public void SiblingPackageBoundary(string source,bool hidden)
    {
        Put("deps/socket/init.lua","---@internal\nreturn {}");
        Put("deps/"+source+"/caller.lua","local s=require('socket')");
        Put("deps/net/init.lua");
        var ws=Open("""{"workspace":{"packages":["deps/socket","deps/net"]},"diagnostics.enables":["require-module-not-visible"]}""");
        ws.Analyze();
        Assert.Equal(hidden,ws.FindModule(source+".caller").Model.Diagnostics.Any(d=>d.Code=="require-module-not-visible"));
    }

    [Theory]
    [InlineData("luau")]
    [InlineData(".luau")]
    [InlineData("*.luau")]
    public void ExtensionDiscoveryAndInitUseSamePatterns(string extension)
    {
        Put("lib/data/init.luau", "return {x=42}");
        Put("main.lua", "local m=require('lib.data') local x=m.x");
        Put("skip.txt");
        var ws = Workspace.OpenProject(root.FullName, new AnalyzerConfig { Extensions = [extension] });
        ws.Analyze();
        Assert.Equal(2, ws.Files.Count);
        Assert.Equal("integer", ws.FindModule("main").Model.FindSymbol("x").Type.DisplayName);
    }

    [Theory]
    [InlineData("deps/game")]
    [InlineData("${workspaceFolder}/deps/game")]
    [InlineData("{workspaceFolder}/deps/game")]
    public void PackagePrefix(string package)
    {
        Put("src/main.lua", "local run=require('game.player').run");
        Put("deps/game/player.lua", "return {run=function() end}");
        Put("deps/other/skip.lua");
        var ws=Open("{\"workspace\":{\"workspaceRoots\":[\"${workspaceFolder}/src\"],\"packages\":[\""+package+"\"]}}");
        ws.Analyze();
        Assert.Equal(2, ws.Files.Count);
        Assert.NotNull(ws.FindModule("game.player"));
        Assert.Null(ws.FindModule("player"));
        Assert.IsType<FunctionType>(ws.FindModule("main").Model.FindSymbol("run").Type);
    }

    [Theory]
    [InlineData("library", "")]
    [InlineData("packages", "game.")]
    public void ScopedFilters(string section, string prefix)
    {
        Put("src/test/ok.lua"); Put("src/main.lua"); Put("deps/game/test/skip.lua");
        Put("deps/game/a.spec.lua"); Put("deps/game/nested/b.spec.lua"); Put("deps/game/play.lua");
        var ws=Open("{\"workspace."+section+"\":[{\"path\":\"deps/game\",\"ignoreDir\":[\"test\"],\"ignoreGlobs\":[\"**/*.spec.lua\"]}]}");
        Assert.Equal(3,ws.Files.Count);
        Assert.NotNull(ws.FindModule(prefix+"play"));
        Assert.NotNull(ws.FindModule("src.test.ok"));
    }

    [Theory]
    [InlineData("{\"runtime.special\":{\"newFn\":\"type\",\"oldFn\":\"error\"},\"workspace.packages\":[\"new\"]}")]
    [InlineData("{\"runtime\":{\"special\":{\"newFn\":\"type\",\"oldFn\":\"error\"}},\"workspace\":{\"packages\":[\"new\"]}}")]
    public void MergeOverrides(string json)
    {
        Put(".emmyrc.json", """{"runtime":{"special":{"oldFn":"require","other":"assert"}},"workspace.packages":["old"]}""");
        var settings=System.Text.Json.Nodes.JsonNode.Parse(json).AsObject();
        var snapshot=settings.ToJsonString();
        var config=ProjectConfig.Load(root.FullName,settings);
        Assert.Equal(Parser.SpecialFunction.Assert,config.Special["other"]);
        Assert.Equal(Parser.SpecialFunction.Error,config.Special["oldFn"]);
        Assert.Equal(Parser.SpecialFunction.Type,config.Special["newFn"]);
        Assert.Equal("new",Assert.Single(config.Packages).Path);
        Assert.Equal(snapshot,settings.ToJsonString());
        Assert.Equal("old",Assert.Single(ProjectConfig.Load(root.FullName).Packages).Path);
    }

    [Fact]
    public void FileNameBoundary()
    {
        Put("src/myplayer.lua");
        var ws=Open("{}");
        Assert.Null(ws.FindModule("player"));
    }

    [Fact]
    public void EnvironmentPath()
    {
        var key="LUA_TEST_"+Guid.NewGuid().ToString("N");
        Put("src/main.lua"); Put("external/api.lua");
        Environment.SetEnvironmentVariable(key,Path.Combine(root.FullName,"external"));
        try
        {
            var ws=Open("{\"workspace.workspaceRoots\":[\"src\"],\"workspace.library\":[\"${env:"+key+"}\",\"${env:"+key+"_MISSING}\"]}");
            Assert.NotNull(ws.FindModule("api"));
            Assert.Equal(2,ws.Files.Count);
        }
        finally { Environment.SetEnvironmentVariable(key,null); }
    }

    [Fact]
    public void PackageAndSiblingLibrary()
    {
        Put("src/main.lua"); Put("deps/game/init.lua"); Put("deps/shared/util.lua"); Put("deps/other/a.lua");
        var ws=Open("""{"workspace":{"workspaceRoots":["src"],"packages":["deps/game"],"library":["deps/shared"]}}""");
        Assert.Equal(3,ws.Files.Count);
        Assert.NotNull(ws.FindModule("game"));
        Assert.NotNull(ws.FindModule("util"));
        Assert.Null(ws.FindModule("other.a"));
    }
}
