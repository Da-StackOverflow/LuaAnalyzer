using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class AttributeAndGlobalTests
{
    [Theory]
    [InlineData("local function name() bbbb=123 end",1)]
    [InlineData("local function f() if ok then x=1 end end",1)]
    [InlineData("if ok then x=1 end",0)]
    [InlineData("x=0 function f() x=1 end",0)]
    [InlineData("local x function f(a) x,a=1,2 end",0)]
    [InlineData("function f() t.x=other end",0)]
    [InlineData("function f() t.x,x,y=1,2,3 x=4 end",2)]
    [InlineData("local f=function() x=1 end",1)]
    public void Globals(string source,int count)
    {
        var m=SemanticModel.Analyze(source,analyzerConfig:new AnalyzerConfig());
        Assert.Equal(count,m.Diagnostics.Count(d=>d.Code=="global-in-non-module"));
        Assert.DoesNotContain(m.RootScope.Symbols,s=>s.Name=="other");
    }

    [Theory]
    [InlineData("Many('a','b')",null)]
    [InlineData("Many('a',2)","attribute-param-type-mismatch")]
    [InlineData("deprecated",null)]
    [InlineData("deprecated(3)","attribute-param-type-mismatch")]
    [InlineData("index_alias","attribute-missing-parameter")]
    [InlineData("index_alias('a',1)","attribute-redundant-parameter")]
    [InlineData("lsp_optimization('delayed_definition')",null)]
    [InlineData("lsp_optimization('wrong')","attribute-param-type-mismatch")]
    [InlineData("deprecated, index_alias(false)","attribute-param-type-mismatch")]
    [InlineData("Mark(1)",null)]
    [InlineData("Mark('str')",null)]
    [InlineData("Mark(true)","attribute-param-type-mismatch")]
    [InlineData("Mark()","attribute-missing-parameter")]
    [InlineData("Mark(1,'hi')",null)]
    [InlineData("Mark(1,2)","attribute-param-type-mismatch")]
    [InlineData("Empty(1)","attribute-redundant-parameter")]
    [InlineData("Other(1)",null)]
    public void Attributes(string use,string code)
    {
        var ws=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        ws.AddFile("/proj/defs.lua","---@class Mark: Attribute\n---@overload fun(id: integer, msg?: string)\n---@overload fun(text: string)\nlocal M={}\n---@class Empty: Attribute\nlocal E={}\n---@class Other\nlocal O={}\n---@class Many: Empty\n---@overload fun(...: string)\nlocal V={}\nshared=1");
        var file=ws.AddFile("/proj/app.lua",$"---@[{use}]\nlocal function f() shared=2 end");
        ws.Analyze();
        Assert.DoesNotContain(file.Model.Diagnostics,d=>d.Code is "global-in-non-module" or "type-not-found");
        var issues=file.Model.Diagnostics.Where(d=>d.Code.StartsWith("attribute-")).ToArray();
        if(code==null) Assert.Empty(issues); else Assert.Equal(code,Assert.Single(issues).Code);
    }
}
