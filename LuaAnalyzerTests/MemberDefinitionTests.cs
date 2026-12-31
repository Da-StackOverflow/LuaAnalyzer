using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class MemberDefinitionTests
{
    const string Class = "---@class Example\nlocal A={}\n";
    [Theory]
    [InlineData("function A.a() end function A.a() end", 2)]
    [InlineData("function A:a() end A.a=function() end", 2)]
    [InlineData("A['a']=function() end function A.a() end", 2)]
    [InlineData("A.a=1 A.a=2", 0)]
    [InlineData("A.a=function() end function A:init() self.a=function() end end", 0)]
    [InlineData("A.a=function() end function A:init(a) self.a=a end", 0)]
    [InlineData("function A:stop() end local a=A.new() a.stop=function() end", 0)]
    [InlineData("function A.a() end do local A={} function A.a() end end", 0)]
    [InlineData("function A.a() end function A.b() end", 0)]
    [InlineData("function A.a() end local function reset() A={} end function A.a() end", 2)]
    [InlineData("function A.a() end A={} function A.a() end", 0)]
    [InlineData("function A.a() end A.x,A.a=1,function() end", 2)]
    public void Methods(string body, int count)
    {
        var model = SemanticModel.Analyze(Class + body);
        Assert.Equal(count, model.Diagnostics.Count(d => d.Code == "duplicate-set-field"));
        var config = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string> { "duplicate-set-field" } };
        Assert.DoesNotContain(SemanticModel.Analyze(Class + body, analyzerConfig: config).Diagnostics, d => d.Code == "duplicate-set-field");
    }

    [Theory]
    [InlineData("A.execute=function() end", 1)]
    [InlineData("A.execute=nil", 1)]
    [InlineData("function A:execute() end", 1)]
    [InlineData("local f=A.execute", 0)]
    [InlineData("A.other=function() end", 0)]
    [InlineData("require('m').execute=nil", 1)]
    public void Imports(string body, int count)
    {
        var ws = new Workspace(["/proj"]);
        var file = ws.AddFile("/proj/main.lua", "local A=require('m')\n" + body);
        ws.AddFile("/proj/m.lua", Class + "function A:execute(...) end return A");
        ws.Analyze();
        Assert.Equal(count, file.Model.Diagnostics.Count(d => d.Code == "duplicate-set-field"));
    }

    [Theory]
    [InlineData("fun(x: number)", 0)]
    [InlineData("string", 2)]
    public void DocOverloads(string second, int count)
    {
        var model = SemanticModel.Analyze("---@class A\n---@field a fun()\n---@field a " + second + "\nlocal A={}");
        Assert.Equal(count, model.Diagnostics.Count(d => d.Code == "duplicate-doc-field"));
    }
}
