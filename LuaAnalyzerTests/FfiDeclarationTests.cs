using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class FfiDeclarationTests
{
    [Theory]
    [InlineData("ffi.sizeof('int')", true)]
    [InlineData("ffi.errno()", true)]
    [InlineData("local size = ffi.sizeof('int')", false)]
    [InlineData("ffi.cdef('typedef int Number;')", false)]
    public void FfiDiscardDiagnosticFollowsUpstreamAnnotations(string statement, bool expected)
    {
        var model = SemanticModel.Analyze("---@diagnostic enable: discard-returns\nlocal ffi = require('ffi')\n" + statement,
            analyzerConfig: new AnalyzerConfig { RuntimeVersion = LuaLanguageLevel.LuaJit });
        Assert.Equal(expected, model.Diagnostics.Any(diagnostic => diagnostic.Code == "discard-returns"));
    }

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
        var m=SemanticModel.Analyze(Prefix+"local T=f.typeof('Node'); local r="+expr, analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit});
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "param-type-mismatch" or "call-non-callable");
    }
    [Theory]
    [InlineData("f.new('Node')")]
    [InlineData("f.cast('Node*',0)")]
    public void Complete(string expr)
    {
        var service=new LanguageService(new Workspace(analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit}));
        var src=Prefix+"local p="+expr+"; p.";
        var items=service.CompleteInText(src,src.Length);
        Assert.Equal("number",Assert.Single(items,x=>x.Label=="x").Detail);
        Assert.Contains(items,x=>x.Label=="next");
    }
    [Theory]
    [InlineData("typedef struct Node Node; struct Node { double x; Node *next; };", "f.new('Node').next.x", "number")]
    [InlineData("struct A; typedef struct A *Handle; struct A { int n; };", "f.cast('Handle',0).n", "integer")]
    [InlineData("struct B; struct A { struct B *b; }; struct B { struct A *a; double x; };", "f.new('struct A').b.a.b.x", "number")]
    [InlineData("typedef struct { struct { double x; } point; int id; } T;", "f.new('T').point.x", "number")]
    [InlineData("typedef struct { union { double real; int bits; }; } T;", "f.new('T').bits", "integer")]
    [InlineData("typedef struct { union { double real; int bits; }; } T;", "f.new('T').real", "number")]
    [InlineData("typedef struct { struct { union { int x; double y; }; } p[4]; } T;", "f.new('T').p[0].y", "number")]
    [InlineData("typedef struct { struct { int n; } *ptr; bool ok; } T;", "f.new('T').ptr.n", "integer")]
    [InlineData("typedef struct { struct { int n; } *ptr; bool ok; } T;", "f.new('T').ok", "boolean")]
    [InlineData("typedef struct { int n; } T, *Ptr;", "f.cast('Ptr',0).n", "integer")]
    [InlineData("typedef struct { unsigned int ready:1, mode:3; } T;", "f.new('T').ready", "integer")]
    [InlineData("typedef struct { unsigned int ready:1, mode:3; } T;", "f.new('T').mode", "integer")]
    [InlineData("typedef struct { unsigned :0; bool valid:1; } T;", "f.new('T').valid", "boolean")]
    [InlineData("typedef struct { int * const ptr; } T;", "f.new('T').ptr[0]", "integer")]
    [InlineData("typedef struct { const double * volatile * restrict ptr; } T;", "f.new('T').ptr[0][1]", "number")]
    [InlineData("typedef struct { int n; double values[?]; } T;", "f.new('T',3).values[2]", "number")]
    [InlineData("typedef struct { int n; unsigned char values[]; } T;", "f.new('T',3).values[2]", "integer")]
    [InlineData("extern const double temperature;", "f.C.temperature", "number")]
    [InlineData("extern int *counter;", "f.C.counter[0]", "integer")]
    [InlineData("extern unsigned int flags[4];", "f.C.flags[1]", "integer")]
    [InlineData("extern double first, second;", "f.load('demo').second", "number")]
    [InlineData("extern int (*handler)(double);", "f.C.handler(1)", "integer")]
    public void ComplexRecord(string declarations,string expression,string expected)
    {
        var text="local f=require('ffi') f.cdef[=["+declarations+"]=] local r="+expression;
        Assert.Equal(expected,SemanticModel.Analyze(text,analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit}).FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData("p.","bits","integer")]
    [InlineData("p.","real","number")]
    [InlineData("p.point.","x","number")]
    [InlineData("p.next.","active","boolean")]
    public void ForwardCompletion(string access,string member,string expected)
    {
        var service=new LanguageService(new Workspace(analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit}));
        var text="local f=require('ffi') f.cdef[[typedef struct T T;]] f.cdef[[struct T { T *next; bool active; union {int bits; double real;}; struct {double x;} point; };]] local p=f.new('T') "+access;
        var items=service.CompleteInText(text,text.Length);
        Assert.Equal(expected,Assert.Single(items,i=>i.Label==member).Detail);
        if (access=="p.") Assert.DoesNotContain(items,i=>i.Label=="x");
    }

    [Fact]
    public void LoadedPrototype()
    {
        var src=Prefix+"f.cdef[[Node *make(void);]]; local lib=f.load('example'); local r=lib.make().x";
        var cfg=new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit};
        Assert.Equal("number",SemanticModel.Analyze(src,analyzerConfig:cfg).FindSymbol("r").Type.DisplayName);
        var service=new LanguageService(new Workspace(analyzerConfig:cfg));
        src+="; lib.";
        Assert.Contains(service.CompleteInText(src,src.Length),x=>x.Label=="make" && x.Type is FunctionType);
    }
    [Fact]
    public void PointerHover()
    {
        var service=new LanguageService(new Workspace(analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit}));
        var src=Prefix+"local p=f.cast('Node*',0); local v=p.x";
        Assert.Equal("number",service.HoverInText(src,src.Length-1).Type.DisplayName);
    }
    [Fact]
    public void Parenthesized()
    {
        var m=SemanticModel.Analyze("local f=require('ffi'); f.cdef('struct P { int x; };'); local p=f.new('struct P'); local r=p.x", analyzerConfig:new AnalyzerConfig { RuntimeVersion=LuaLanguageLevel.LuaJit });
        Assert.Equal("ffi.cdata<struct P>",m.FindSymbol("p").Type.DisplayName);
        Assert.Equal("integer",m.FindSymbol("r").Type.DisplayName);
    }
    [Fact]
    public void PrototypeChecksArguments()
    {
        var m = SemanticModel.Analyze("local f=require('ffi'); f.cdef[[double scale(int n);]]; local r=f.C.scale('bad')", analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit});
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
        var m = SemanticModel.Analyze("local f=require('ffi'); f.cdef[["+def+"]]; local r="+expr, analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit});
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code=="param-type-mismatch");
    }
}
