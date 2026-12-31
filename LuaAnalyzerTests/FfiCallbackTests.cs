using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class FfiCallbackTests
{
    private const string Prefix = "local f=require('ffi'); f.cdef[[typedef double (*Scale)(int); typedef struct {int id; double x; Scale scale; int (*read)(double); int *data;} Point; double apply(Scale cb,int n);]]; local p=f.new('Point'); ";
    private static SemanticModel Model(string code) => SemanticModel.Analyze(Prefix+code,analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit});
    [Theory]
    [InlineData("double apply2(int (*cb)(int, double), int n);", "f.C.apply2", "cb", "integer")]
    [InlineData("double apply2(int (__stdcall *cb)(int, double), int n);", "f.C.apply2", "cb", "integer")]
    [InlineData("typedef int (*Run)(double (*cb)(int, double), int n);", "f.cast('Run',0)", "cb", "number")]
    [InlineData("typedef struct { int (*run)(double (*cb)(int, double), int n); } Ops;", "f.new('Ops').run", "cb", "number")]
    public void NestedCallback(string declaration,string expression,string name,string result)
    {
        var m=Model("f.cdef[=["+declaration+"]=] local r="+expression);
        var fn=Assert.IsType<FunctionType>(m.FindSymbol("r").Type);
        Assert.Equal(2,fn.Params.Count);
        Assert.Equal(name,fn.Params[0].Name);
        var cb=Assert.IsType<FunctionType>(fn.Params[0].Type);
        Assert.Equal(result,Assert.Single(cb.Returns).DisplayName);
        Assert.Equal(new[]{"integer","number"},cb.Params.Select(p=>p.Type.DisplayName));
        Assert.Equal("integer",fn.Params[1].Type.DisplayName);
    }

    [Theory]
    [InlineData("typedef struct { double (*ops[3])(int); } Ops;", "f.new('Ops').ops[1](2)", "number")]
    [InlineData("typedef int (__cdecl *Fn)(double);", "f.cast('Fn',0)(2)", "integer")]
    [InlineData("typedef struct { int (*matrix)[4]; } Ops;", "f.new('Ops').matrix[0][1]", "integer")]
    [InlineData("typedef double (*Row)[4];", "f.cast('Row',0)[0][2]", "number")]
    public void ComplexPointer(string declaration,string expression,string expected)
    {
        var m=Model("f.cdef[=["+declaration+"]=] local r="+expression);
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData("T().tag", "string")]
    [InlineData("T().id", "integer")]
    [InlineData("f.new(T).tag", "string")]
    [InlineData("T().scale(1)", "number")]
    [InlineData("T():describe()", "string")]
    public void Meta(string expression,string expected)
    {
        var m=Model("\n---@return string\nlocal function describe(self) return 'hi' end\nlocal T=f.metatype('Point',{__index={tag='foo',id=false,describe=describe}}); local r="+expression);
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "param-type-mismatch" or "call-non-callable");
    }
    [Theory]
    [InlineData("p.scale(2)","number")]
    [InlineData("p.read(2.5)","integer")]
    [InlineData("f.cast('Scale',function(n) return n end)(3)","number")]
    [InlineData("f.cast('int (*)(double)',function(n) return 2 end)(3)","integer")]
    [InlineData("f.C.apply(p.scale,2)","number")]
    public void Calls(string expr,string type)
    {
        var m=Model("local r="+expr);
        Assert.Equal(type,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "param-type-mismatch" or "call-non-callable");
    }
    [Theory]
    [InlineData("p.id='bad'","assign-type-mismatch","'bad'")]
    [InlineData("p.x,p.id=1,false","assign-type-mismatch","false")]
    [InlineData("p.data[0]='bad'","assign-type-mismatch","'bad'")]
    [InlineData("p.unknown=1","inject-field","unknown")]
    [InlineData("p.read('bad')","param-type-mismatch","'bad'")]
    [InlineData("p.scale()","missing-parameter",")")]
    [InlineData("p.data=nil",null,null)]
    [InlineData("p.id,p.x=1,2",null,null)]
    public void Diagnostics(string code,string expected,string text)
    {
        var ds=Model(code).Diagnostics.Where(d=>d.Code is "assign-type-mismatch" or "inject-field" or "param-type-mismatch" or "missing-parameter").ToArray();
        if(expected==null) { Assert.Empty(ds); return; }
        var d=Assert.Single(ds);
        Assert.Equal(expected,d.Code);
        Assert.Equal(text,(Prefix+code).Substring(d.Range.Start,d.Range.Length));
    }
}
