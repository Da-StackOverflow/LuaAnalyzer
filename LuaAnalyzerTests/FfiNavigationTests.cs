using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class FfiNavigationTests
{
    private const string Prefix = "local f=require('ffi')\nf.cdef[=[/* 中文𐐀 value */ typedef struct Item {\r\n double x, value; struct Item *next; int (*read)(int); } Entry; typedef struct {int value;} Other; Entry *make(void); enum Mode { LOW, HIGH };]=]\n";
    private static LanguageService Service() => new(new Workspace(analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit}));
    [Theory]
    [InlineData("f.new('Entry').value","value",", value",2)]
    [InlineData("f.cast('Entry*',0).next.value","value",", value",2)]
    [InlineData("f.new('Entry')['value']","value",", value",2)]
    [InlineData("f.typeof('Entry')().read","read","*read",1)]
    [InlineData("f.new('Other').value","value","int value",4)]
    [InlineData("f.new('Entry')","Entry","} Entry",2)]
    [InlineData("f.sizeof('Entry')","Entry","} Entry",2)]
    [InlineData("f.alignof(('Entry'))","Entry","} Entry",2)]
    [InlineData("f.istype('Entry',nil)","Entry","} Entry",2)]
    [InlineData("f.offsetof('Entry','value')","Entry","} Entry",2)]
    [InlineData("f.offsetof('Entry','value')","value",", value",2)]
    [InlineData("f.offsetof('Other','value')","value","int value",4)]
    [InlineData("f.typeof('Entry')","Entry","} Entry",2)]
    [InlineData("f.cast('const struct Item*',0)","Item","struct Item",7)]
    [InlineData("f.C.make()","make","*make",1)]
    [InlineData("f.load('demo').make()","make","*make",1)]
    [InlineData("f.load('demo').make().value","value",", value",2)]
    [InlineData("f.metatype('Entry',{})","Entry","} Entry",2)]
    [InlineData("f.new('Entry[2]')[1].value","value",", value",2)]
    [InlineData("f.C.HIGH","HIGH",", HIGH",2)]
    public void Definition(string expr,string name,string marker,int delta)
    {
        var text=Prefix+"local r="+expr;
        var loc=Service().GotoDefinitionInText(text,text.LastIndexOf(name,StringComparison.Ordinal)+1,"a.lua");
        Assert.NotNull(loc);
        Assert.Equal(text.IndexOf(marker,StringComparison.Ordinal)+delta,loc.Range.Start);
        Assert.Equal(name.Length,loc.Range.Length);
    }
    [Theory]
    [InlineData("f.C.level()", "level")]
    [InlineData("f.C.aa", "aa")]
    [InlineData("f.C['aa']", "aa")]
    public void MatchingIdentifierEnds(string expression,string name)
    {
        var text="local f=require('ffi')\nf.cdef[[int level(void); enum E { aa };]]\nlocal r="+expression;
        var location=Service().GotoDefinitionInText(text,text.LastIndexOf(name,StringComparison.Ordinal)+1,"a.lua");
        Assert.NotNull(location);
        Assert.Equal(new SourceRange(text.IndexOf(name,StringComparison.Ordinal),name.Length),location.Range);
    }
    [Theory]
    [InlineData("[=[\r\nint answer(void);]=]","answer")]
    [InlineData("'int ans\\u{77}er(void);'","ans\\u{77}er")]
    [InlineData("'int ans\\x77er(void);'","ans\\x77er")]
    public void RawDeclarationSpan(string literal,string spelling)
    {
        var text="local f=require('ffi')\nf.cdef("+literal+")\nlocal r=f.C.answer()";
        var location=Service().GotoDefinitionInText(text,text.LastIndexOf("answer",StringComparison.Ordinal)+1,"a.lua");
        Assert.NotNull(location);Assert.Equal(new SourceRange(text.IndexOf(spelling,StringComparison.Ordinal),spelling.Length),location.Range);
    }
    [Theory]
    [InlineData("p.x","double x",7)]
    [InlineData("bits","int bits",4)]
    [InlineData("next.id","int id",4)]
    public void NestedDefinition(string access,string marker,int delta)
    {
        var text="local f=require('ffi') f.cdef[[typedef struct T T;]]\nf.cdef[=[/* 中文𐐀 */ struct T { struct { double x; } p; union {int bits; double real;}; T *next; int id; };]=]\nlocal r=f.new('T')."+access;
        var loc=Service().GotoDefinitionInText(text,text.LastIndexOf('.')+1,"a.lua");
        Assert.NotNull(loc);
        Assert.Equal(text.IndexOf(marker,StringComparison.Ordinal)+delta,loc.Range.Start);
        Assert.Equal(access.Split('.').Last().Length,loc.Range.Length);
    }
    [Theory]
    [InlineData("f.new('Flags').active", "active")]
    [InlineData("f.new('Flags').mode", "mode")]
    [InlineData("f.new('Flags').data", "data")]
    [InlineData("f.C.total", "total")]
    [InlineData("f.load('demo').rate", "rate")]
    public void QualifiedFieldDefinition(string expression,string name)
    {
        var text="local f=require('ffi') f.cdef[=[typedef struct {unsigned int active:1, mode:3; const int * volatile data;} Flags; extern double total, rate;]=] local r="+expression;
        var loc=Service().GotoDefinitionInText(text,text.LastIndexOf(name,StringComparison.Ordinal)+1,"a.lua");
        Assert.NotNull(loc);
        Assert.Equal(text.IndexOf(name,StringComparison.Ordinal),loc.Range.Start);
        Assert.Equal(name.Length,loc.Range.Length);
    }
    [Theory]
    [InlineData(@"\n", "value")]
    [InlineData(@"\t", @"v\x61lue")]
    [InlineData(@"\032", @"\118alue")]
    [InlineData(@"\x20", @"va\z  lue")]
    [InlineData(@"\n/* 中文𐐀 */", @"valu\101")]
    public void EscapedDeclaration(string gap,string field)
    {
        var text="local f=require('ffi') f.cdef('typedef struct {"+gap+"double "+field+";} Data;') local r=f.new('D\\x61ta').value";
        var model=SemanticModel.Analyze(text,analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit});
        Assert.Equal("number",model.FindSymbol("r").Type.DisplayName);
        var service=Service();
        int pos=text.LastIndexOf("value",StringComparison.Ordinal);
        var loc=service.GotoDefinitionInText(text,pos,"a.lua");
        Assert.NotNull(loc);
        Assert.Equal(text.IndexOf(field,StringComparison.Ordinal),loc.Range.Start);
        Assert.Equal(field.Length,loc.Range.Length);
        var edits=service.RenameInText(text,pos,"price","a.lua").Changes["a.lua"];
        var changed=text;
        foreach(var e in edits.OrderByDescending(e=>e.Range.Start)) changed=changed.Remove(e.Range.Start,e.Range.Length).Insert(e.Range.Start,e.NewText);
        Assert.Equal(text.Replace("double "+field,"double price").Replace(".value",".price"),changed);
    }
    [Theory]
    [InlineData(@"\x44ata")][InlineData(@"D\097ta")][InlineData(@"Da\z  ta")]
    public void EscapedAlias(string spelling)
    {
        var text="local f=require('ffi') f.cdef('\\ntypedef struct {int x;} Data;') local t=f.typeof('const "+spelling+"*')";
        var service=Service();
        var edit=service.RenameInText(text,text.LastIndexOf(spelling,StringComparison.Ordinal)+1,"Row","a.lua");
        Assert.NotNull(edit);
        var changed=text;
        foreach(var e in edit.Changes["a.lua"].OrderByDescending(e=>e.Range.Start)) changed=changed.Remove(e.Range.Start,e.Range.Length).Insert(e.Range.Start,e.NewText);
        Assert.Equal(text.Replace("Data;","Row;").Replace(spelling,"Row"),changed);
    }
    [Theory]
    [InlineData("struct")][InlineData("union")]
    public void TagRename(string kind)
    {
        var text="local f=require('ffi') f.cdef[[typedef "+kind+" Node Node;]] f.cdef[["+kind+" Node { int Node; "+kind+" Node *next; }; /* Node */]] local a=f.new('Node') local b=f.cast('"+kind+" Node*',0) local r=a.Node";
        var service=Service();
        int first=text.IndexOf("Node",StringComparison.Ordinal);
        var loc=service.GotoDefinitionInText(text,first,"a.lua");
        Assert.NotNull(loc);
        Assert.Equal(text.IndexOf("Node {",StringComparison.Ordinal),loc.Range.Start);
        var edit=service.RenameInText(text,first,"Cell","a.lua");
        Assert.NotNull(edit);
        var changed=text;
        foreach(var e in edit.Changes["a.lua"].OrderByDescending(e=>e.Range.Start)) changed=changed.Remove(e.Range.Start,e.Range.Length).Insert(e.Range.Start,e.NewText);
        Assert.Equal(text.Replace(kind+" Node",kind+" Cell"),changed);
    }
    [Theory]
    [InlineData("struct")][InlineData("union")][InlineData("enum")]
    public void TagConflict(string kind)
    {
        var text="local f=require('ffi') f.cdef[[struct Old {int x;}; "+kind+" Used { "+(kind=="enum"?"A":"int y;")+" };]] local a=f.new('struct Old')";
        Assert.Null(Service().RenameInText(text,text.LastIndexOf("Old",StringComparison.Ordinal),"Used","a.lua"));
    }
    [Theory]
    [InlineData(@"v\x61lue")][InlineData(@"\118alue")][InlineData(@"val\z  ue")]
    public void EscapedKey(string spelling)
    {
        var text=Prefix+"local r=f.new('Entry')['"+spelling+"']";
        var model=SemanticModel.Analyze(text,analyzerConfig:new AnalyzerConfig {RuntimeVersion=LuaLanguageLevel.LuaJit});
        Assert.Equal("number",model.FindSymbol("r").Type.DisplayName);
        var edit=Service().RenameInText(text,text.LastIndexOf(spelling,StringComparison.Ordinal)+1,"cost","a.lua");
        Assert.NotNull(edit);
        var changed=text;
        foreach(var e in edit.Changes["a.lua"].OrderByDescending(e=>e.Range.Start)) changed=changed.Remove(e.Range.Start,e.Range.Length).Insert(e.Range.Start,e.NewText);
        Assert.Equal(text.Replace(", value;",", cost;").Replace(spelling,"cost"),changed);
    }
    private const string AliasText="local f=require('ffi') f.cdef[=[typedef struct Node { int Node; } Node; /* Node */ typedef Node *Ptr;]=] f.cdef[[Node *make(const Node *arg); typedef struct { Node value; } Box;]] local a=f.new('Node') local b=f.cast('const Node*',0) local c=a.Node local s='Node'";
    [Fact]
    public void AliasReferences()
    {
        var service=Service();
        int usage=AliasText.IndexOf("Node *arg",StringComparison.Ordinal);
        var location=service.GotoDefinitionInText(AliasText,usage+1,"a.lua");
        Assert.NotNull(location);
        Assert.Equal(AliasText.IndexOf("} Node",StringComparison.Ordinal)+2,location.Range.Start);
        Assert.Equal(7,service.FindReferencesInText(AliasText,usage,"a.lua").Count);
    }
    [Fact]
    public void AliasRename()
    {
        var edits=Service().RenameInText(AliasText,AliasText.IndexOf("Node*'",StringComparison.Ordinal),"Entry","a.lua");
        Assert.NotNull(edits);
        var changed=AliasText;
        foreach(var e in edits.Changes["a.lua"].OrderByDescending(e=>e.Range.Start)) changed=changed.Remove(e.Range.Start,e.Range.Length).Insert(e.Range.Start,e.NewText);
        Assert.Equal("local f=require('ffi') f.cdef[=[typedef struct Node { int Node; } Entry; /* Node */ typedef Entry *Ptr;]=] f.cdef[[Entry *make(const Entry *arg); typedef struct { Entry value; } Box;]] local a=f.new('Entry') local b=f.cast('const Entry*',0) local c=a.Node local s='Node'",changed);
    }
    [Theory]
    [InlineData("Ptr")][InlineData("Box")][InlineData("make")][InlineData("int")][InlineData("size_t")]
    public void AliasCollision(string next) => Assert.Null(Service().RenameInText(AliasText,AliasText.IndexOf("Node*'",StringComparison.Ordinal),next,"a.lua"));
    [Fact]
    public void CallbackAliasRename()
    {
        var text="local f=require('ffi') f.cdef[[typedef int Item; typedef void (*Func)(Item, Item*);]] local t=f.typeof('void (*)(Item, const Item*)')";
        var edits=Service().RenameInText(text,text.LastIndexOf("Item",StringComparison.Ordinal),"Data","a.lua");
        Assert.NotNull(edits);
        var changed=text;
        foreach (var e in edits.Changes["a.lua"].OrderByDescending(e=>e.Range.Start)) changed=changed.Remove(e.Range.Start,e.Range.Length).Insert(e.Range.Start,e.NewText);
        Assert.Equal(text.Replace("Item","Data"),changed);
    }
    [Theory]
    [InlineData("typedef int Item; typedef double Item;")]
    [InlineData("typedef int Item; typedef int (*Func)(int Item);")]
    public void AmbiguousAlias(string declarations)
    {
        var text="local f=require('ffi') f.cdef[["+declarations+"]] local t=f.typeof('Item')";
        Assert.Null(Service().RenameInText(text,text.LastIndexOf("Item",StringComparison.Ordinal),"Data","a.lua"));
    }
    private const string Usage=Prefix+"local a=f.new('Entry'); local b=f.new('Other'); a.value=3; b.value=2; local v=a.next.value; print(a['value'])";
    [Fact] public void ReferencesAndRename()
    {
        var s=Service(); int start=Usage.IndexOf(", value",StringComparison.Ordinal)+2;
        var refs=s.FindReferencesInText(Usage,start,"a.lua");
        Assert.Equal(4,refs.Count);
        var edits=s.RenameInText(Usage,Usage.LastIndexOf("value",StringComparison.Ordinal),"amount","a.lua").Changes["a.lua"];
        Assert.Equal(4,edits.Count);
        var changed=Usage;
        foreach(var edit in edits.OrderByDescending(e=>e.Range.Start)) changed=changed.Remove(edit.Range.Start,edit.Range.Length).Insert(edit.Range.Start,edit.NewText);
        Assert.Equal(Usage.Replace(", value;",", amount;").Replace("a.value","a.amount").Replace("next.value","next.amount").Replace("['value']","['amount']"),changed);
    }
    [Theory]
    [InlineData("x")][InlineData("int")][InlineData("1abc")][InlineData("end")]
    public void InvalidRename(string name)=>Assert.Null(Service().RenameInText(Usage,Usage.LastIndexOf("value",StringComparison.Ordinal),name,"a.lua"));
}
