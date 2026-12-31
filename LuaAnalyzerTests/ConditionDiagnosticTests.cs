using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class ConditionDiagnosticTests
{
    [Theory]
    [InlineData("assert(0)", "unnecessary-assert", 1)]
    [InlineData("assert('')", "unnecessary-assert", 1)]
    [InlineData("assert(false)", "unnecessary-assert", 1)]
    [InlineData("assert(nil)", "unnecessary-assert", 1)]
    [InlineData("assert(get())", "unnecessary-assert", 0)]
    [InlineData("local function assert(x) end assert(true)", "unnecessary-assert", 0)]
    [InlineData("if false then end", "unnecessary-if", 1)]
    [InlineData("if flag then elseif 0 then end", "unnecessary-if", 1)]
    [InlineData("---@type boolean\nlocal x\nif x then end", "unnecessary-if", 0)]
    [InlineData("---@type string?\nlocal x\nif x then end", "unnecessary-if", 0)]
    [InlineData("---@type string|number\nlocal x\nif x then end", "unnecessary-if", 1)]
    public void Conditions(string src,string code,int count)
    {
        var model=SemanticModel.Analyze(src,analyzerConfig:new AnalyzerConfig());
        Assert.Equal(count,model.Diagnostics.Count(d=>d.Code==code));
        Assert.DoesNotContain(SemanticModel.Analyze(src,analyzerConfig:new AnalyzerConfig{DisabledDiagnostics=new HashSet<string>{code}}).Diagnostics,d=>d.Code==code);
    }

    [Theory]
    [InlineData("x == 3",1)]
    [InlineData("2 ~= x",0)]
    [InlineData("'1' == x",1)]
    [InlineData("x == get()",0)]
    public void EnumComparison(string comparison,int count)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/e.lua","---@enum E\nlocal E={A=1,B=2}");
        var main=ws.AddFile("/proj/main.lua","---@type E\nlocal x\nif "+comparison+" then end");
        ws.Analyze();
        Assert.Equal(count,main.Model.Diagnostics.Count(d=>d.Code=="enum-value-mismatch"));
    }
}
