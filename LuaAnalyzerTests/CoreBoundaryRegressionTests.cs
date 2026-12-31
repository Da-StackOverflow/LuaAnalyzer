using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class CoreBoundaryRegressionTests
{
    [Fact]
    public void LocalPackAndPublishedPackHaveDistinctPrecision()
    {
        var ws=new Workspace(["/app"]);
        var file=ws.AddFile("/app/main.lua","---@generic T\n---@param ... T...\n---@return T...\nlocal function pack(...) end\nlocal first,second=pack(false,true)\nPublishedA,PublishedB=pack(false,true)");
        var query=ws.AddFile("/app/use.lua","local a=PublishedA local b=PublishedB");
        ws.Analyze();
        Assert.Equal(LuaType.False,file.Model.FindSymbol("first").Type);
        Assert.Equal(LuaType.True,file.Model.FindSymbol("second").Type);
        Assert.Equal(LuaType.Boolean,query.Model.FindSymbol("a").Type);
        Assert.Equal(LuaType.Boolean,query.Model.FindSymbol("b").Type);
    }

    [Fact]
    public void ModuleExtensionRewriteDoesNotAddWorkspaceFolder()
    {
        var ws=new Workspace(["/vendor"],analyzerConfig:new AnalyzerConfig {ModuleMap=[new(@"^(.*)\.lua$","$1")]});
        var file=ws.AddFile("/vendor/pkg/feature.lua","return 1");
        Assert.Equal("pkg.feature",file.ModuleName);
        Assert.Same(file,ws.FindModule("pkg/feature.lua"));
    }

    [Fact]
    public void AliasWriteReplacesEarlierFieldValue()
    {
        var model=SemanticModel.Analyze("local a={} a.name='old' local b=a b['name']=2 local result=a.name");
        Assert.Equal(LuaType.Integer,model.FindSymbol("result").Type);
    }

    [Fact]
    public void ResultPayloadDoesNotBecomeADiscriminant()
    {
        var model=SemanticModel.Analyze("local function read() return false,'failure' end local ok,reason=read()");
        Assert.Equal(LuaType.False,model.FindSymbol("ok").Type);
        Assert.Equal(LuaType.String,model.FindSymbol("reason").Type);
    }
}
