using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class FfiDeclarationTests
{
    private const string Prefix = "local f=require('ffi'); f.cdef[[typedef struct Node {double x; struct Node *next; int **rows;} Node; typedef Node *Ptr;]]; ";
    [Theory]
    [InlineData("f.cast('Node*',0).x", "number")]
    [InlineData("f.new('Node[3]')[0].x", "number")]
    [InlineData("f.new('Node').next.x", "number")]
    [InlineData("f.new('Node').rows[0][1]", "integer")]
    [InlineData("f.cast('Ptr',0)[0].x", "number")]
    [InlineData("f.typeof('Node')().x", "number")]
    [InlineData("f.new(T).x", "number")]
    [InlineData("T().x", "number")]
    [InlineData("f.new('int[3]')[0]", "integer")]
    public void Indirect(string expr, string expected)
    {
        var m=SemanticModel.Analyze(Prefix+"local T=f.typeof('Node'); local r="+expr, emmyrc:new Emmyrc {RuntimeVersion=LuaLanguageLevel.LuaJit});
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "param-type-mismatch" or "call-non-callable");
    }
    [Theory]
    [InlineData("f.new('Node')")]
    [InlineData("f.cast('Node*',0)")]
    public void Complete(string expr)
    {
        var service=new LanguageService(new Workspace(emmyrc:new Emmyrc {RuntimeVersion=LuaLanguageLevel.LuaJit}));
        var src=Prefix+"local p="+expr+"; p.";
        var items=service.CompleteInText(src,src.Length);
        Assert.Equal("number",Assert.Single(items,x=>x.Label=="x").Detail);
        Assert.Contains(items,x=>x.Label=="next");
    }
    [Fact]
    public void LoadedPrototype()
    {
        var src=Prefix+"f.cdef[[Node *make(void);]]; local lib=f.load('example'); local r=lib.make().x";
        var cfg=new Emmyrc {RuntimeVersion=LuaLanguageLevel.LuaJit};
        Assert.Equal("number",SemanticModel.Analyze(src,emmyrc:cfg).FindSymbol("r").Type.DisplayName);
        var service=new LanguageService(new Workspace(emmyrc:cfg));
        src+="; lib.";
        Assert.Contains(service.CompleteInText(src,src.Length),x=>x.Label=="make" && x.Type is FunctionType);
    }
    [Fact]
    public void PointerHover()
    {
        var service=new LanguageService(new Workspace(emmyrc:new Emmyrc {RuntimeVersion=LuaLanguageLevel.LuaJit}));
        var src=Prefix+"local p=f.cast('Node*',0); local v=p.x";
        Assert.Equal("number",service.HoverInText(src,src.Length-1).Type.DisplayName);
    }
    [Fact]
    public void Parenthesized()
    {
        var m=SemanticModel.Analyze("local f=require('ffi'); f.cdef('struct P { int x; };'); local p=f.new('struct P'); local r=p.x", emmyrc:new Emmyrc { RuntimeVersion=LuaLanguageLevel.LuaJit });
        Assert.Equal("ffi.cdata<struct P>",m.FindSymbol("p").Type.DisplayName);
        Assert.Equal("integer",m.FindSymbol("r").Type.DisplayName);
    }
    [Fact]
    public void PrototypeChecksArguments()
    {
        var m = SemanticModel.Analyze("local f=require('ffi'); f.cdef[[double scale(int n);]]; local r=f.C.scale('bad')", emmyrc:new Emmyrc {RuntimeVersion=LuaLanguageLevel.LuaJit});
        Assert.Single(m.Diagnostics,d=>d.Code=="param-type-mismatch");
    }
    [Theory]
    [InlineData("double scale(int n);", "f.C.scale(2)", "number")]
    [InlineData("int count(void);", "f.C.count()", "integer")]
    [InlineData("typedef struct {double y;} P; P make(int);", "f.C.make(2).y", "number")]
    [InlineData("struct P {double x,y;};", "f.new('struct P').y", "number")]
    [InlineData("typedef struct { int x; } P;", "f.new('P').x", "integer")]
    [InlineData("typedef unsigned long Count; typedef struct { Count n; } P;", "f.new('P').n", "integer")]
    [InlineData("typedef union {bool b; int i;} U;", "f.new('U')['b']", "boolean")]
    [InlineData("typedef struct { float a[4]; } B;", "f.new('B').a[0]", "number")]
    [InlineData("enum E {A=1,B};", "f.C.B", "integer")]
    [InlineData("struct A { int n; }; struct B { struct A a; };", "f.new('struct B').a.n", "integer")]
    [InlineData("struct A { /* note */ int n; };", "f.sizeof(f.new('struct A'))", "integer?")]
    public void Read(string def, string expr, string expected)
    {
        var m = SemanticModel.Analyze("local f=require('ffi'); f.cdef[["+def+"]]; local r="+expr, emmyrc:new Emmyrc {RuntimeVersion=LuaLanguageLevel.LuaJit});
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code=="param-type-mismatch");
    }
}
