using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class FfiNavigationTests
{
    private const string Prefix = "local f=require('ffi')\nf.cdef[=[/* 中文𐐀 value */ typedef struct Item {\r\n double x, value; struct Item *next; int (*read)(int); } Entry; typedef struct {int value;} Other; Entry *make(void); enum Mode { LOW, HIGH };]=]\n";
    private static LanguageService Service() => new(new Workspace(emmyrc:new Emmyrc {RuntimeVersion=LuaLanguageLevel.LuaJit}));
    [Theory]
    [InlineData("f.new('Entry').value","value",", value",2)]
    [InlineData("f.cast('Entry*',0).next.value","value",", value",2)]
    [InlineData("f.new('Entry')['value']","value",", value",2)]
    [InlineData("f.typeof('Entry')().read","read","*read",1)]
    [InlineData("f.new('Other').value","value","int value",4)]
    [InlineData("f.new('Entry')","Entry","} Entry",2)]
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
