using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class OverloadTests
{
    [Theory]
    [InlineData("fun<T>(x:T):T[]","3","integer[]")]
    [InlineData("fun<T>(x:T):T[]","'x'","string[]")]
    [InlineData("fun<T=string>():T","","string")]
    [InlineData("fun<T,U>(x:T,y:U):U","1,'x'","string")]
    [InlineData("fun<T>(cb:fun():T):T","function() return 2 end","integer")]
    public void LocalSlots(string signature,string args,string expected)
    {
        var m=SemanticModel.Analyze("---@overload "+signature+"\nlocal function f(...) end\nlocal r=f("+args+")",analyzerConfig:new AnalyzerConfig());
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "param-type-mismatch" or "generic-constraint-mismatch");
    }
    [Theory]
    [InlineData("1","integer[]")]
    [InlineData("2.5","number[]")]
    [InlineData("'x'","string")]
    [InlineData("true","boolean")]
    public void BoundRanking(string arg,string expected)
    {
        var m=SemanticModel.Analyze("---@overload fun<T:number>(x:T):T[]\n---@overload fun<T:string>(x:T):T\n---@overload fun(x:any):boolean\nlocal function f(...) end\nlocal r=f("+arg+")",analyzerConfig:new AnalyzerConfig());
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "generic-constraint-mismatch" or "param-type-mismatch");
    }
    [Theory]
    [InlineData("1", "integer")]
    [InlineData("1.5", "number")]
    [InlineData("'abc'", "boolean")]
    [InlineData("'abc',2", "string")]
    [InlineData("", "table")]
    public void SelectByTypeAndArity(string arguments, string result)
    {
        var code = """
            ---@overload fun(n: number): number
            ---@overload fun(n: integer): integer
            ---@overload fun(s: string): boolean
            ---@overload fun(s: string, count: integer): string
            ---@overload fun(): table
            local function f(...) end
            """ + $"\nlocal answer=f({arguments})";
        var m = SemanticModel.Analyze(code, analyzerConfig: new AnalyzerConfig());
        Assert.Equal(result, m.FindSymbol("answer").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics, d => d.Code is "missing-parameter" or "param-type-mismatch" or "redundant-parameter");
    }

    [Theory]
    [InlineData("fun<T>(x:T):T[]","1","integer[]",0)]
    [InlineData("fun<T:number>(x:T):T","'a'","string",1)]
    [InlineData("fun<T:number>(x:T):T","1","integer",0)]
    [InlineData("fun<T=string>():T","","string",0)]
    [InlineData("fun<T,U=T[]> (x:T):U","1","integer[]",0)]
    public void FunctionTypeSlots(string signature,string args,string expected,int errors)
    {
        var m=SemanticModel.Analyze("---@type "+signature+"\nlocal fn\nlocal r=fn("+args+")",analyzerConfig:new AnalyzerConfig());
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.Equal(errors,m.Diagnostics.Count(d=>d.Code=="generic-constraint-mismatch"));
    }
    [Theory]
    [InlineData("Factory<integer>","'abc'","string[]")]
    [InlineData("Factory<string>","2","integer[]")]
    [InlineData("PairFn<integer>","'abc'","integer")]
    [InlineData("PairFn<string>","2","string")]
    public void WorkspaceFunctionAlias(string type,string arg,string expected)
    {
        var ws=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        var main=ws.AddFile("/proj/main.lua","---@type "+type+"\nlocal fn\nlocal r=fn("+arg+")");
        ws.AddFile("/proj/lib.lua","---@alias Factory<T> fun<T>(x:T):T[]\n---@alias PairFn<T> fun<U>(x:U):T");
        ws.Analyze();
        Assert.Equal(expected,main.Model.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(main.Model.Diagnostics,d=>d.Code=="param-type-mismatch");
    }
    [Theory]
    [InlineData("integer","1","integer",0)]
    [InlineData("number","1","integer",0)]
    [InlineData("string","1","integer",1)]
    [InlineData("string","","string",0)]
    [InlineData("integer","","integer",0)]
    public void OuterBound(string type,string arg,string result,int errors)
    {
        var m=SemanticModel.Analyze("---@alias Pick<T> fun<U:T=T>(x?:U):U\n---@type Pick<"+type+">\nlocal f\nlocal r=f("+arg+")",analyzerConfig:new AnalyzerConfig());
        Assert.Equal(result,m.FindSymbol("r").Type.DisplayName);
        Assert.Equal(errors,m.Diagnostics.Count(d=>d.Code=="generic-constraint-mismatch"));
    }
    [Theory]
    [InlineData("'x',42")]
    [InlineData("'x',42,{}")]
    [InlineData("'x',{}")]
    public void ImportedDecode(string args)
    {
        var ws=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        var main=ws.AddFile("/proj/main.lua","local m=require('mylib')\nlocal r=m.decode("+args+")");
        ws.AddFile("/proj/mylib.lua","local M={}\n---@generic T:table\n---@overload fun(a:string,b:T?):T\n---@overload fun(a:string,b:integer,c:T?):T\nfunction M.decode(a,b_or_c,c) end\nreturn M");
        ws.Analyze();
        Assert.Equal("table",main.Model.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(main.Model.Diagnostics,d=>d.Code is "generic-constraint-mismatch" or "param-type-mismatch" or "missing-parameter");
    }
    [Theory]
    [InlineData("(1)","string")]
    [InlineData("0x2","boolean")]
    [InlineData("1","string")]
    [InlineData("2","boolean")]
    [InlineData("3","integer")]
    [InlineData("true","number")]
    [InlineData("false","string[]")]
    [InlineData("'1'","boolean[]")]
    public void LiteralSelection(string arg,string expected)
    {
        var m=SemanticModel.Analyze("---@overload fun(x:integer):integer\n---@overload fun(x:1):string\n---@overload fun(x:2):boolean\n---@overload fun(x:true):number\n---@overload fun(x:false):string[]\n---@overload fun(x:'1'):boolean[]\nlocal function f(...) end\nlocal r=f("+arg+")",analyzerConfig:new AnalyzerConfig());
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code=="param-type-mismatch");
    }
    [Fact]
    public void GenericAndSpecific()
    {
        var m = SemanticModel.Analyze("---@generic T\n---@overload fun(x:T): T[]\n---@overload fun(x:string): boolean\nlocal function f(...) end\nlocal a=f(1)\nlocal b=f('abc')");
        Assert.Equal("integer[]", m.FindSymbol("a").Type.DisplayName);
        Assert.Equal("boolean", m.FindSymbol("b").Type.DisplayName);
    }

    [Fact]
    public void OptionalAndMultipleReturns()
    {
        var m = SemanticModel.Analyze("---@overload fun(s:string, n?:integer): integer, string\nlocal function f(...) end\nlocal a,b=f('x')");
        Assert.Equal("integer", m.FindSymbol("a").Type.DisplayName);
        Assert.Equal("string", m.FindSymbol("b").Type.DisplayName);
    }
}
