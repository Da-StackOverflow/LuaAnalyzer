using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class CallContractTests
{
    [Theory]
    [InlineData("fetch()",1,1)]
    [InlineData("local x=fetch()",1,0)]
    [InlineData("print(fetch())",1,0)]
    [InlineData("local function f() return fetch() end",1,0)]
    [InlineData("---@async\nlocal function f() return fetch() end",0,0)]
    [InlineData("---@async\nlocal function f() local function g() fetch() end end",1,1)]
    [InlineData("local alias=fetch; alias()",1,1)]
    [InlineData("do local fetch=function() end; fetch() end",0,0)]
    public void Contracts(string body,int asyncCount,int discarded)
    {
        var code="---@async\n---@nodiscard check result\n---@return integer\nlocal function fetch() return 1 end\n"+body;
        var model=SemanticModel.Analyze(code,analyzerConfig:new AnalyzerConfig());
        Assert.Equal(asyncCount,model.Diagnostics.Count(d=>d.Code=="await-in-sync"));
        var hits=model.Diagnostics.Where(d=>d.Code=="discard-returns").ToArray();
        Assert.Equal(discarded,hits.Length);
        Assert.All(hits,d=>Assert.Equal("check result",d.Message));
        var muted=SemanticModel.Analyze(code,analyzerConfig:new AnalyzerConfig { DisabledDiagnostics=new HashSet<string>{"await-in-sync","discard-returns"} });
        Assert.DoesNotContain(muted.Diagnostics,d=>d.Code is "await-in-sync" or "discard-returns");
    }

    [Fact]
    public void ImportedFunction()
    {
        var ws=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        var main=ws.AddFile("/proj/main.lua","local f=require('api'); f()");
        ws.AddFile("/proj/api.lua","---@async\n---@nodiscard\nlocal function f() return 1 end\nreturn f");
        ws.Analyze();
        Assert.Contains(main.Model.Diagnostics,d=>d.Code=="await-in-sync");
        Assert.Contains(main.Model.Diagnostics,d=>d.Code=="discard-returns" && d.Message=="no discard");
    }
}
