using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;

public class FfiLibraryParityTests
{
    private const string Prefix="local f=require('ffi') ";
    private static SemanticModel Model(string code) => SemanticModel.Analyze(Prefix+code,analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit});

    [Theory]
    [InlineData("uintptr_t")]
    [InlineData("intptr_t")]
    [InlineData("uintmax_t")]
    [InlineData("ssize_t")]
    [InlineData("wchar_t")]
    [InlineData("unsigned __int64")]
    [InlineData("int_fast16_t")]
    [InlineData("uint_least32_t")]
    public void IntegerAliases(string type)
    {
        var m=Model("f.cdef[[typedef struct { "+type+" id; } Item;]] local r=f.new('Item').id");
        Assert.Equal("integer",m.FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData("static const int CAP=16;","f.C.CAP","integer")]
    [InlineData("enum {CAP=4}; typedef struct { double values[CAP]; } T;","f.new('T').values[0]","number")]
    [InlineData("#pragma pack(1)\ntypedef struct { int x; } P;","f.new('P').x","integer")]
    [InlineData("typedef struct __attribute__((packed)) { int x; } P;","f.new('P').x","integer")]
    [InlineData("__declspec(dllexport) double __stdcall run(int n);","f.C.run(1)","number")]
    [InlineData("int __cdecl run(double n);","f.load('lib').run(1)","integer")]
    [InlineData("int answer(void);","f.C['ans\\x77er']()","integer")]
    [InlineData("extern void *handle;","f.C.handle","void*")]
    [InlineData("typedef struct {double x;} P;","f.gc(f.new('P'),nil).x","number")]
    [InlineData("typedef struct {double x;} P;","f.gc(f.cast('P*',0),function() end)[0].x","number")]
    [InlineData("typedef struct {double x;} P;","f.typeof(f.new('P'))().x","number")]
    [InlineData("typedef struct {double x;} P;","f.typeof('$ *',f.typeof('P'))()[0].x","number")]
    [InlineData("typedef struct {double x;} P;","f.typeof('$[3]',f.typeof('P'))()[1].x","number")]
    [InlineData("typedef struct {double x;} P;","f.new('P[ 3 ]')[0].x","number")]
    [InlineData("typedef double (*Fn)(int);","f.gc(f.cast('Fn',0),nil)(1)","number")]
    public void DeclarationAndLifetime(string declaration,string expression,string expected)
    {
        var m=Model("f.cdef[=["+declaration+"]=] local r="+expression);
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "missing-parameter" or "redundant-parameter" or "param-type-mismatch" or "call-non-callable");
    }

    [Theory]
    [InlineData("cb:free()",null)]
    [InlineData("cb:set(function(n) return n end)",null)]
    [InlineData("cb:set()","missing-parameter")]
    [InlineData("cb:set(42)","param-type-mismatch")]
    [InlineData("cb:free(1)","redundant-parameter")]
    public void CallbackLifecycle(string code,string expected)
    {
        var m=Model("f.cdef[[typedef int (*Fn)(int);]] local cb=f.cast('Fn',0) "+code);
        var diagnostics=m.Diagnostics.Where(d=>d.Code is "missing-parameter" or "redundant-parameter" or "param-type-mismatch" or "call-non-callable").ToArray();
        if (expected==null) Assert.Empty(diagnostics); else Assert.Contains(diagnostics,d=>d.Code==expected);
    }

    [Fact]
    public void CallbackCompletion()
    {
        var service=new LanguageService(new Workspace(analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit}));
        var text=Prefix+"f.cdef[[typedef int (*Fn)(int);]] local cb=f.cast('Fn',0) cb.";
        var items=service.CompleteInText(text,text.Length);
        Assert.Contains(items,i=>i.Label=="set" && i.Type is FunctionType);
        Assert.Contains(items,i=>i.Label=="free" && i.Type is FunctionType);
    }

    [Fact]
    public void LaterDeclarationsDoNotRewriteEarlierTypes()
    {
        var m=Model("f.cdef(('typedef struct P P;')) local before=f.typeof('P') f.cdef[[struct P {double x;};]] local a=before().x local b=f.new('P').x");
        Assert.Equal("unknown",m.FindSymbol("a").Type.DisplayName);
        Assert.Equal("number",m.FindSymbol("b").Type.DisplayName);
    }
}
