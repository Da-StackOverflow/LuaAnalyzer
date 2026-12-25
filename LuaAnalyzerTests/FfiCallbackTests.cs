using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class FfiCallbackTests
{
    private const string Prefix = "local f=require('ffi'); f.cdef[[typedef double (*Scale)(int); typedef struct {int id; double x; Scale scale; int (*read)(double); int *data;} Point; double apply(Scale cb,int n);]]; local p=f.new('Point'); ";
    private static SemanticModel Model(string code) => SemanticModel.Analyze(Prefix+code,emmyrc:new Emmyrc {RuntimeVersion=LuaLanguageLevel.LuaJit});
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
