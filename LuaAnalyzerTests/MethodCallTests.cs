using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class MethodCallTests
{
    const string Def="local obj={}\n---@param x integer\nfunction obj:f(x) end\n";
    [Theory]
    [InlineData("obj:f(1)",0,0,0)]
    [InlineData("obj.f(obj,1)",0,0,0)]
    [InlineData("obj:f()",1,0,0)]
    [InlineData("obj.f(obj)",1,0,0)]
    [InlineData("obj:f('s')",0,1,0)]
    [InlineData("obj.f(1,2)",0,1,0)]
    [InlineData("obj:f(1,2)",0,0,1)]
    public void Arguments(string call,int missing,int mismatch,int extra)
    {
        var ds=SemanticModel.Analyze(Def+call,analyzerConfig:new AnalyzerConfig()).Diagnostics;
        Assert.Equal(missing,ds.Count(d=>d.Code=="missing-parameter"));
        Assert.Equal(mismatch,ds.Count(d=>d.Code=="param-type-mismatch"));
        Assert.Equal(extra,ds.Count(d=>d.Code=="redundant-parameter"));
    }
    [Fact]
    public void DotDefinition()
    {
        var m=SemanticModel.Analyze("local o={}\n---@param x integer\nfunction o.f(self,x) end\no:f(1)\no:f('bad')",analyzerConfig:new AnalyzerConfig());
        Assert.Single(m.Diagnostics,d=>d.Code=="param-type-mismatch");
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code=="missing-parameter");
    }
    [Fact]
    public void Generic()
    {
        var m=SemanticModel.Analyze("local o={}\n---@generic T\n---@param x T\n---@return T\nfunction o:id(x) return x end\nlocal y=o:id(1)");
        Assert.Equal("integer",m.FindSymbol("y").Type.DisplayName);
    }
    [Fact]
    public void Import()
    {
        var ws=new Workspace(analyzerConfig:new AnalyzerConfig());
        ws.AddFile("/p/m.lua",Def+"return obj");
        ws.AddFile("/p/main.lua","local o=require('m')\no:f(1)\no:f('bad')");
        ws.Analyze();
        var ds=ws.FindFile("/p/main.lua").Model.Diagnostics;
        Assert.Single(ds,d=>d.Code=="param-type-mismatch");
        Assert.DoesNotContain(ds,d=>d.Code=="missing-parameter");
    }
}
