using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public sealed class OverloadSiteTests
{
    private static string Provider(string result,bool reverse)
    {
        var first="---@field event fun(text:string): string\n";
        var second="---@field event fun(id:number): "+result+"\n";
        return "---@class Router\n"+(reverse?second+first:first+second)+"---@field count integer\nrouter={}\n";
    }

    [Theory]
    [InlineData(false,"'a'","string")]
    [InlineData(false,"12","number")]
    [InlineData(true,"'b'","string")]
    [InlineData(true,"42","number")]
    public void IndexedCalls(bool reverse,string arg,string expected)
    {
        var ws=new Workspace(["/proj"]);
        var use=ws.AddFile("/proj/use.lua","local result=router.event("+arg+")");
        var provider=ws.AddFile("/proj/lib.lua",Provider("number",reverse));
        ws.Analyze();
        Assert.Equal(expected,use.Model.FindSymbol("result").Type.DisplayName);
        var help=new LanguageService(ws).SignatureHelp(use.Path,use.Text.Length-1);
        Assert.NotNull(help);
        Assert.Equal(2,help.Candidates.Count());
        Assert.Contains(expected,help.Label);
        ws.AddFile(provider.Path,Provider("boolean",!reverse));
        ws.AnalyzeFile(provider.Path);
        Assert.Equal(expected=="number"?"boolean":"string",use.Model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("'a'","string")]
    [InlineData("1","number")]
    public void InheritedLookup(string arg,string expected)
    {
        var source=Provider("number",false)+"---@class Child: Router\nlocal child={}\n---@type Child\nlocal instance\nlocal result=instance.event("+arg+")";
        Assert.Equal(expected,SemanticModel.Analyze(source).FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("index.html","class=\"hero-title\"")]
    [InlineData("index.html","id=\"types-R\"")]
    [InlineData("index.html","class/Router.html")]
    [InlineData("class/Router.html","class=\"breadcrumb\"")]
    [InlineData("class/Router.html","id=\"methods\"")]
    [InlineData("class/Router.html","id=\"fields\"")]
    [InlineData("class/Router.html","href=\"#event\"")]
    [InlineData("class/Router.html","Overloads")]
    [InlineData("class/Router.html","Parameters")]
    [InlineData("class/Router.html","Returns")]
    [InlineData("class/Router.html","count: integer")]
    [InlineData("class/Router.html","fun(id: number): number")]
    public void BundledTemplates(string page,string expected)
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var input=Path.Combine(root.FullName,"router.lua");var output=Path.Combine(root.FullName,"out");
            File.WriteAllText(input,Provider("number",false));
            var error=new StringWriter();
            Assert.True(DocumentationCommand.Run(["--docs","--site","--html",input,"--site-name","A <B>","-o",output],TextWriter.Null,error)==0,error.ToString());
            var text=File.ReadAllText(Path.Combine(output,page));
            Assert.Contains(expected,text);Assert.Contains("A &lt;B&gt;",text);
            Assert.DoesNotContain("{%",text);Assert.DoesNotContain("{{",text);
            Assert.DoesNotContain("A <B>",text);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void CustomBlockAndMacro()
    {
        var root=Directory.CreateTempSubdirectory();
        string P(string name)=>Path.Combine(root.FullName,name);
        try
        {
            File.WriteAllText(P("router.lua"),Provider("number",false));
            File.WriteAllText(P("base.html"),"<main>{% block content %}parent{% endblock %}</main>");
            File.WriteAllText(P("macros.html"),"{% macro label(v) %}<b>{{ v | upper }}</b>{% endmacro %}");
            File.WriteAllText(P("item.html"),"{% extends 'base.html' %}{% import 'macros.html' as ui %}{% block content %}{{ super() }}{% if doc.methods and doc.fields %}{{ ui::label(v=doc.name) }}{% endif %}{% endblock %}");
            var err=new StringWriter();
            Assert.True(DocumentationCommand.Run(["--docs","--site","--html",P("router.lua"),"--override-template",root.FullName,"-o",P("out")],TextWriter.Null,err)==0,err.ToString());
            Assert.Equal("<main>parent<b>ROUTER</b></main>",File.ReadAllText(P("out/class/Router.html")));
        }
        finally { root.Delete(true); }
    }
}
