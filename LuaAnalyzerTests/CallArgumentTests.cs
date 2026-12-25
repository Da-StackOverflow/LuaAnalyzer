using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class CallArgumentTests
{
    [Theory]
    [InlineData("NumberBox<T:number>", "NumberBox<string>", 1)]
    [InlineData("NumberBox<T:number>", "NumberBox<integer>", 0)]
    [InlineData("NumberBox<T:number=string>", "NumberBox", 1)]
    [InlineData("Pair<T,U:T>", "Pair<string,integer>", 1)]
    [InlineData("Pair<T,U:T>", "Pair<string,string>", 0)]
    public void Bounds(string declaration,string use,int count)
    {
        var ws=new Workspace(["/proj"],emmyrc:new Emmyrc());
        ws.AddFile("/proj/use.lua",$"---@type {use}\nlocal v");
        ws.AddFile("/proj/def.lua",$"---@class {declaration}\nlocal C={{}}");
        ws.Analyze();
        Assert.Equal(count,ws.Diagnostics.Count(d=>d.Code=="generic-constraint-mismatch"));
    }

    [Theory]
    [InlineData("Box", "string[]")]
    [InlineData("Box<integer>", "integer[]")]
    [InlineData("Box<integer,boolean>", "boolean")]
    [InlineData("Child", "number[]")]
    public void Defaults(string type,string expected)
    {
        var ws=new Workspace(["/proj"]);
        var main=ws.AddFile("/proj/main.lua",$"---@type {type}\nlocal b\nlocal result=b.value");
        ws.AddFile("/proj/lib.lua","---@class Box<T=string,U=T[]>\n---@field value U\nlocal B={}\n---@class Child: Box<number>\nlocal C={}");
        ws.Analyze();
        Assert.Equal(expected,main.Model.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(main.Model.Diagnostics,d=>d.Code=="missing-type-argument");
    }

    [Theory]
    [InlineData("", "string[]")]
    [InlineData("1", "integer[]")]
    public void FunctionDefaults(string args,string expected)
    {
        var m=SemanticModel.Analyze("---@generic T=string,U=T[]\n---@param x? T\n---@return U\nlocal function f(x) error() end\nlocal result=f("+args+")",emmyrc:new Emmyrc());
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "generic-constraint-mismatch" or "missing-parameter");
    }

    [Theory]
    [InlineData("f(pair())",0,0,0)]
    [InlineData("f((pair()))",1,0,0)]
    [InlineData("f(pair(),'x')",0,0,0)]
    [InlineData("f(1,pair())",0,1,1)]
    [InlineData("f(1,2,3,4)",0,2,1)]
    [InlineData("f(...)",0,0,0)]
    [InlineData("f('oops',...)",0,0,1)]
    [InlineData("local x=f('oops')",1,0,1)]
    public void Slots(string call,int missing,int extra,int mismatch)
    {
        var m=SemanticModel.Analyze("---@return integer,string\nlocal function pair() return 1,'x' end\n---@param a integer\n---@param b string\nlocal function f(a,b) end\n"+call,emmyrc:new Emmyrc());
        Assert.Equal(missing,m.Diagnostics.Count(d=>d.Code=="missing-parameter"));
        Assert.Equal(extra,m.Diagnostics.Count(d=>d.Code=="redundant-parameter"));
        Assert.Equal(mismatch,m.Diagnostics.Count(d=>d.Code=="param-type-mismatch"));
    }

    [Theory]
    [InlineData("1,2,3",0)]
    [InlineData("1,'a','b'",2)]
    [InlineData("",0)]
    public void Rest(string args,int errors)
    {
        var m=SemanticModel.Analyze("---@param ... number\nlocal function f(...) end\nf("+args+")",emmyrc:new Emmyrc());
        Assert.Equal(errors,m.Diagnostics.Count(d=>d.Code=="param-type-mismatch"));
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "missing-parameter" or "redundant-parameter");
    }
}
