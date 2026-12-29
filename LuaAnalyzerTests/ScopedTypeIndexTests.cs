using LuaAnalyzer.Analysis;
using System.Text.Json;
namespace LuaAnalyzer.Tests;
public sealed class ScopedTypeIndexTests
{
    [Fact] public void Namespaces()
    {
        var ws=new Workspace(["/src"]);
        var a=ws.AddFile("/src/a.lua","---@namespace pkg\n---@alias new_type string\n---@class Shared\n---@class nested.X");
        var b=ws.AddFile("/src/b.lua","---@namespace util\n---@alias new_type number\n---@class Other");
        var c=ws.AddFile("/src/c.lua","---@namespace pkg\n---@using util");
        var bare=ws.AddFile("/src/d.lua","---@class Bare");
        ws.Analyze();var index=ws.Symbols.ScopeFor(c);
        Assert.Same(index.FindAlias("pkg.new_type"),index.FindAlias("new_type"));
        Assert.Equal(LuaType.String,index.FindAlias("new_type").Type);
        Assert.Equal(LuaType.Number,ws.Symbols.ScopeFor(b).FindAlias("new_type").Type);
        Assert.Null(ws.Symbols.ScopeFor(bare).FindAlias("new_type"));
        Assert.Equal("pkg.Shared",index.FindClass("Shared").Name);
        var visible=index.VisibleTypes();
        Assert.Equal("pkg.new_type",visible["new_type"].Value.Name);
        Assert.Equal("util.Other",visible["Other"].Value.Name);
        Assert.Equal("Bare",visible["Bare"].Value.Name);
        foreach(var k in new[]{"pkg","nested","util"}) Assert.Null(visible[k]);
        ws.RemoveFile(a.Path); ws.AnalyzeFile(a.Path);
        Assert.Null(ws.Symbols.FindAlias("pkg.new_type"));
        Assert.Equal(LuaType.Number,ws.Symbols.ScopeFor(c).FindAlias("new_type").Type);
    }
    [Fact] public void MergedRemoval()
    {
        var ws=new Workspace(["/src"]);
        var a=ws.AddFile("/src/a.lua","---@class (partial) Shared\n---@field a number");
        var b=ws.AddFile("/src/b.lua","---@class (partial) Shared\n---@field b string");
        ws.Analyze();Assert.NotNull(ws.Symbols.FindClass("Shared"));
        ws.RemoveFile(a.Path);ws.AnalyzeFile(a.Path);Assert.NotNull(ws.Symbols.FindClass("Shared"));
        ws.RemoveFile(b.Path);ws.AnalyzeFile(b.Path);Assert.Null(ws.Symbols.FindClass("Shared"));
    }
    [Fact] public void Scopes()
    {
        var ws=new Workspace(["/src"],libraryRoots:["/a","/b"]);
        var g=ws.AddFile("/src/g.lua","---@alias T boolean\n---@class PublicOnly");
        var a=ws.AddFile("/a/a.lua","---@alias (internal) T integer\n---@class (internal) VisibleInternal");
        var b=ws.AddFile("/b/b.lua","---@alias (internal) T string\n---@class (internal) HiddenInternal");
        var f=ws.AddFile("/a/f.lua","---@alias (file) T number");ws.Analyze();
        var x=ws.Symbols.ScopeFor(a);var y=ws.Symbols.ScopeFor(b);
        Assert.Equal(LuaType.Number,ws.Symbols.ScopeFor(f).FindAlias("T").Type);
        Assert.Equal(LuaType.Integer,x.FindAlias("T").Type);Assert.Equal(LuaType.String,y.FindAlias("T").Type);
        Assert.Equal(LuaType.Boolean,ws.Symbols.ScopeFor(g).FindAlias("T").Type);
        Assert.NotEqual(x.VisibleTypes()["T"],y.VisibleTypes()["T"]);
        foreach(var view in new[]{x,y}) { var list=view.VisibleTypes(); Assert.True(list.ContainsKey("PublicOnly"));Assert.Equal(view==x,list.ContainsKey("VisibleInternal"));Assert.Equal(view==y,list.ContainsKey("HiddenInternal")); }
    }
    [Fact] public void Identity()
    {
        var key=new TypeDeclarationId("Foo.Bar",42);var text=JsonSerializer.Serialize(key);
        Assert.Equal("\"ws:42|Foo.Bar\"",text);Assert.Equal(key,JsonSerializer.Deserialize<TypeDeclarationId>(text));
    }
}
