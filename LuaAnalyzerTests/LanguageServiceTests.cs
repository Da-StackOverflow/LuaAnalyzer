using LuaAnalyzer.Analysis;

namespace LuaAnalyzer.Tests;

public class LanguageServiceTests
{
    [Theory]
    [InlineData("require 'screen'",true)]
    [InlineData("require('screen')",true)]
    [InlineData("require('missing')",false)]
    [InlineData("1",false)]
    [InlineData("wrap(require('screen'))",false)]
    public void ModuleFieldNavigation(string value,bool follow)
    {
        var ws=new Workspace(["/proj"]);
        var screen=ws.AddFile("/proj/screen.lua","local Screen={} return Screen");
        var registry=ws.AddFile("/proj/registry.lua","return {view="+value+"}");
        var use=ws.AddFile("/proj/use.lua","local ui=require('registry')\nreturn ui.view");
        ws.Analyze();
        var service=new LanguageService(ws);
        var offset=use.Text.LastIndexOf("view",StringComparison.Ordinal)+1;
        var location=service.GotoDefinition(use.Path,offset);
        Assert.Equal(follow ? screen.Path : registry.Path,location?.FilePath);
        if(follow) Assert.Equal(0,location.Range.Start);
        Assert.DoesNotContain(service.FindReferences(use.Path,offset),r=>r.FilePath==screen.Path);
    }

    [Theory]
    [InlineData("","UIItem","BindItem","UIItem")]
    [InlineData("","UIListViewItem","BindItem","UIItem")]
    [InlineData("local Base=require 'UIListViewItem'","Base","BindItem","UIItem")]
    [InlineData("","require('UIListViewItem')","SetListView","UIListViewItem")]
    [InlineData("","require(Paths.list)","BindItem","UIItem")]
    public void FactoryInheritance(string prefix,string parent,string member,string owner)
    {
        var ws=new Workspace(["/proj"]);
        var first=ws.AddFile("/proj/UIItem.lua","local UIItem=Class('UIItem',nil,true)\nfunction UIItem:BindItem(itemClass) end\nreturn UIItem");
        var second=ws.AddFile("/proj/UIListViewItem.lua","local UIItem=require 'UIItem'\nlocal UIListViewItem=Class('UIListViewItem',UIItem)\nfunction UIListViewItem:SetListView(listView) end\nreturn UIListViewItem");
        ws.AddFile("/proj/paths.lua","Paths={list='UIListViewItem'}");
        var use=ws.AddFile("/proj/Child.lua",prefix+"\nlocal Child=Class('Child',"+parent+")\nfunction Child:Init() self:"+member+"(nil) end");
        ws.Analyze();
        var service=new LanguageService(ws);
        int pos=use.Text.LastIndexOf(member,StringComparison.Ordinal)+1;
        var expected=owner=="UIItem" ? first : second;
        var loc=service.GotoDefinition(use.Path,pos);
        Assert.Equal(expected.Path,loc?.FilePath);
        Assert.Equal(expected.Text.IndexOf(member,StringComparison.Ordinal),loc.Range.Start);
        var hover=service.Hover(use.Path,pos);
        Assert.Contains(member,hover.Contents);
        Assert.DoesNotContain("unknown",hover.Contents);
    }

    [Theory]
    [InlineData("AA","AA.EagleData",true)]
    [InlineData("AA","(AA).EagleData",true)]
    [InlineData("AA","AA['EagleData']",true)]
    [InlineData("AA.Windows","AA.Windows.EagleData",true)]
    [InlineData("AA","AA.GetInstance().eagleData",true)]
    [InlineData("AA","AA.GetInstance().eagleData:Count()",true)]
    [InlineData("AA","BB.EagleData",false)]
    [InlineData("AA","AA.Other().EagleData",false)]
    [InlineData("AA","AA.EagleData",false,"require(t)")]
    [InlineData("AA","AA.EagleData",false,"require('other')")]
    [InlineData("AA","AA.EagleData",false,"require(k)","local AA={} ")]
    public void DynamicRequireIndex(string target,string expr,bool follow,string body="require(k)",string prefix="")
    {
        var ws=new Workspace(["/proj"]);
        var data=ws.AddFile("/proj/Data/EagleData.lua","--鹰系统\nlocal EagleData=Class('EagleData')\nfunction EagleData:Count() end\nreturn EagleData");
        ws.AddFile("/proj/setup.lua","local mt={__index=function(t,k) return "+body+" end}\nAA={GetInstance=function() return AA end}\n"+(target=="AA"?"":"AA.Windows={}\n")+"setmetatable("+target+",mt)");
        var use=ws.AddFile("/proj/use.lua",prefix+"return "+expr);
        ws.Analyze();
        var service=new LanguageService(ws);
        bool method=expr.Contains("Count");
        var pos=use.Text.LastIndexOf(method?"Count":"Data",StringComparison.Ordinal)+1;
        var loc=service.GotoDefinition(use.Path,pos);
        if(!follow) { Assert.NotEqual(data.Path,loc?.FilePath); return; }
        Assert.Equal(data.Path,loc?.FilePath);
        Assert.Equal(method?data.Text.IndexOf("Count",StringComparison.Ordinal):0,loc.Range.Start);
        var hover=service.Hover(use.Path,pos);
        Assert.Contains(method?"Count":"鹰系统",hover.Contents);
        Assert.DoesNotContain("unknown",hover.Contents);
    }

    [Theory]
    [InlineData("Hub={Get=function() local a=Hub local b=a return (b) end}","Hub.Get()",true)]
    [InlineData("Hub={} function Hub:Get() return self end","Hub:Get()",true)]
    [InlineData("Hub={} Hub.Get=function() return Hub end","Hub.Get().Get()",true)]
    [InlineData("Hub={['Get']=function() return Hub end}","Hub.Get()",true)]
    [InlineData("Hub={} function Hub.Get() return Hub.Next() end function Hub.Next() return Hub end","Hub.Get()",true)]
    [InlineData("Hub={} function Hub.Get() return Hub.Get() end","Hub.Get()",false)]
    [InlineData("Hub={Get=function(Hub) return Hub end}","Hub.Get()",false)]
    [InlineData("Hub={Get=function() return Hub end} Hub.Get=function() return {} end","Hub.Get()",false)]
    public void GetterForwarding(string setup,string receiver,bool follow)
    {
        var ws=new Workspace(["/proj"]);
        var impl=ws.AddFile("/proj/impl.lua","local M={}\nfunction M:Run(arg) end\nreturn M");
        ws.AddFile("/proj/proxy.lua","local a=require 'impl' local b=a return b");
        var facade=ws.AddFile("/proj/Facade.lua","return require('proxy')");
        ws.AddFile("/proj/init.lua",setup+"\nsetmetatable(Hub,{__index=function(_,key) local v=require(key) return v end})");
        var use=ws.AddFile("/proj/use.lua","return "+receiver+".Facade:Run(1)");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("Facade",StringComparison.Ordinal)+1;
        var location=service.GotoDefinition(use.Path,pos);
        if(!follow) { Assert.NotEqual(facade.Path,location?.FilePath); return; }
        Assert.Equal(facade.Path,location?.FilePath);
        pos=use.Text.IndexOf("Run",StringComparison.Ordinal)+1;
        Assert.Equal(impl.Path,service.GotoDefinition(use.Path,pos)?.FilePath);
        Assert.Contains("Run(arg)",service.Hover(use.Path,pos).Contents);
    }

    [Theory]
    [InlineData("Hub.Widget","a/Widget")]
    [InlineData("Hub.widget","a/Widget")]
    [InlineData("Hub['ui.widget']","deep/ui/Widget")]
    [InlineData("Hub[ [=[ui.Widget]=] ]","deep/ui/Widget")]
    [InlineData("Hub.idget",null)]
    public void RankedDynamicModule(string access,string expected)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/setup.lua","Hub={} setmetatable(Hub,{__index=function(t,k) return require(k) end})");
        foreach(var module in new[]{"deep/ui/Widget","z/Widget","a/Widget"}) ws.AddFile("/proj/"+module+".lua","return {}");
        var use=ws.AddFile("/proj/use.lua","return "+access);
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("idget",StringComparison.Ordinal)+1;
        string Destination()=>service.GotoDefinition(use.Path,pos)?.FilePath;
        Assert.Equal(expected==null ? null : "/proj/"+expected+".lua",Destination());
        if(expected!="a/Widget") return;
        ws.RemoveFile("/proj/a/Widget.lua");
        ws.AnalyzeFile(use.Path);
        Assert.Equal("/proj/z/Widget.lua",Destination());
    }

    private static LanguageService NewService()
    {
        var emmyrc = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string>() };
        var ws = new Workspace(["/proj"], analyzerConfig: emmyrc);
        ws.AddFile("/proj/point.lua", """
            ---@class Point
            ---@field x number
            ---@field y number
            local Point = {}
            return Point
            """);
        ws.AddFile("/proj/main.lua", """
            ---@type Point
            local p
            local M = require("point")
            """);
        ws.Analyze();
        return new LanguageService(ws);
    }

    [Fact]
    public void RequireGetsNamedClassNotPlainTable()
    {
        var ls = NewService();
        var main = ls.Workspace.FindFile("/proj/main.lua")!;
        Assert.Equal("Point", main.Model.FindSymbol("M")!.Type.DisplayName);
    }

    [Fact]
    public void CompletesClassFieldsOnDot()
    {
        var ls = NewService();
        const string text = """
            ---@type Point
            local p
            p.
            """;
        var items = ls.CompleteInText(text, text.Length);
        Assert.Contains(items, i => i.Label == "x");
        Assert.Contains(items, i => i.Label == "y");
    }

    [Fact]
    public void CompletesLocalsAndKeywords()
    {
        var ls = NewService();
        const string text = "local foo = 1\nfo";
        var items = ls.CompleteInText(text, text.Length);
        Assert.Contains(items, i => i.Label == "foo");
        Assert.Contains(items, i => i.Label == "for");
    }

    [Fact]
    public void CompletesCrossFileClassName()
    {
        var ls = NewService();
        const string text = "---@type Po";
        var items = ls.CompleteInText(text, text.Length);
        Assert.Contains(items, i => i.Label == "Point");
    }

    [Fact]
    public void GotoLocalDefinition()
    {
        var ls = NewService();
        const string text = """
            local foo = 1
            print(foo)
            """;
        var loc = ls.GotoDefinitionInText(text, text.LastIndexOf("foo", StringComparison.Ordinal));
        Assert.NotNull(loc);
        Assert.Equal("foo", loc!.Name);
        Assert.True(loc.Range.Start < text.LastIndexOf("foo", StringComparison.Ordinal));
    }

    [Fact]
    public void GotoClassDefinitionAcrossFiles()
    {
        var ls = NewService();
        const string text = "---@type Point\nlocal p";
        var loc = ls.GotoDefinitionInText(text, text.IndexOf("Point", StringComparison.Ordinal));
        Assert.NotNull(loc);
        Assert.Equal("Point", loc!.Name);
        Assert.Contains("point.lua", loc.FilePath.Replace('\\', '/'));
    }

    [Fact]
    public void GotoFieldDefinition()
    {
        var ls = NewService();
        const string text = """
            ---@type Point
            local p
            print(p.x)
            """;
        var loc = ls.GotoDefinitionInText(text, text.LastIndexOf('x'));
        Assert.NotNull(loc);
        Assert.Equal("x", loc!.Name);
    }

    [Fact]
    public void FuzzySubstringCompletion()
    {
        var ls = NewService();
        const string text = "---@type nt";
        var items = ls.CompleteInText(text, text.Length);
        Assert.Contains(items, i => i.Label == "Point");
    }

    [Fact]
    public void SelfCompletesClassFields()
    {
        var emmyrc = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string>() };
        var ws = new Workspace(["/proj"], analyzerConfig: emmyrc);
        ws.AddFile("/proj/point.lua", """
            ---@class Point
            ---@field x number
            ---@field y number
            local Point = {}
            function Point:Move()
            end
            return Point
            """);
        ws.Analyze();
        var ls = new LanguageService(ws);
        const string text = """
            ---@class Point
            ---@field x number
            function Point:Move()
                self.
            end
            """;
        var items = ls.CompleteInText(text, text.LastIndexOf('.') + 1);
        Assert.Contains(items, i => i.Label == "x");
    }

    [Fact]
    public void SignatureHelpOnCall()
    {
        var ls = NewService();
        const string text = """
            ---@param a string
            ---@param b integer
            local function foo(a, b) end
            foo(
            """;
        var help = ls.SignatureHelpInText(text, text.Length);
        Assert.NotNull(help);
        Assert.Contains("a: string", help!.Label);
        Assert.Equal(0, help.ActiveParameter);
    }

    [Fact]
    public void MergesClassFieldsFromTwoFiles()
    {
        var emmyrc = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string>() };
        var ws = new Workspace(["/proj"], analyzerConfig: emmyrc);
        ws.AddFile("/proj/a.lua", """
            ---@class User
            ---@field id integer
            """);
        ws.AddFile("/proj/b.lua", """
            ---@class User
            ---@field name string
            """);
        ws.Analyze();
        var ls = new LanguageService(ws);
        var fields = ls.Symbols.GetFields("User").Select(f => f.Name).ToHashSet();
        Assert.Contains("id", fields);
        Assert.Contains("name", fields);
    }
}
