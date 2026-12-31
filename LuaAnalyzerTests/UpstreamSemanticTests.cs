using LuaAnalyzer.Analysis;
using System.Text.Json.Nodes;
namespace LuaAnalyzer.Tests;

public sealed class UpstreamSemanticTests
{
    static readonly JsonArray Corpus=JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"SemanticUpstream.json"))).AsArray();
    public static IEnumerable<object[]> Cases()=>Corpus.SelectMany(c=>c["expected"].AsArray().Select(a=>new object[]{(string)c["id"],(string)a[0],(string)a[1]}));

    [Theory,MemberData(nameof(Cases))]
    public void VirtualExpression(string id,string expression,string expected)
    {
        var source=(string)Corpus.Single(c=>(string)c["id"]==id)["source"];
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var ws=new Workspace([root],analyzerConfig:ProjectConfig.Parse("{}"));
        var definitions=ws.AddFile(Path.Combine(root,"definitions.lua"),source);
        var query=ws.AddFile(Path.Combine(root,"query.lua"),"local t = "+expression);
        var annotation=ws.AddFile(Path.Combine(root,"type.lua"),"---@type "+expected+"\nlocal t");
        ws.Analyze();
        var rootName=expression.Split('.', '[', '(', ':')[0];
        Assert.Contains(definitions.Model.RootScope.Symbols,s=>s.Kind==SymbolKind.Global && s.Name==rootName);
        if(expected.EndsWith('?')) expected=expected[..^1]+"|nil";
        var want=annotation.Model.FindSymbol("t").Type;
        var actual=query.Model.FindSymbol("t").Type;
        if (!expected.Contains('|') && !expected.Contains('['))
        {
            Assert.Equal(expected,want.DisplayName);
            Assert.Equal(want,actual);
            return;
        }
        var branches=expected.Split('|',StringSplitOptions.TrimEntries).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(branches,Branches(want).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(branches,Branches(actual).Order(StringComparer.Ordinal).ToArray());
    }

    static IEnumerable<string> Branches(LuaType value) => value switch
    {
        UnionType union => union.Types.SelectMany(Branches),
        NullableType optional => Branches(optional.Inner).Append("nil"),
        ArrayType array => new[]{Branches(array.Element).Single()+"[]"},
        NamedType named => new[]{named.Name},
        PrimitiveType primitive => new[]{primitive.DisplayName},
        _ => throw new InvalidOperationException($"Unexpected type: {value.GetType().Name} {value.DisplayName}")
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GlobalReferencesRespectScope(bool fromUse)
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var ws=new Workspace([root]);
        var provider=ws.AddFile(Path.Combine(root,"a.lua"),"      Shared=1");
        var consumer=ws.AddFile(Path.Combine(root,"b.lua"),"local x=Shared\nlocal Shared=Shared\nprint(Shared)");
        ws.AddFile(Path.Combine(root,"c.lua"),"local Shared=2\nprint(Shared)\nlocal t={}\nt.Shared=3\n-- Shared\nprint('Shared')");
        ws.AddFile(Path.Combine(root,"d.lua"),"local function f(Shared) return Shared end");
        ws.Analyze();
        var service=new LanguageService(ws);
        var file=fromUse?consumer:provider;
        var pos=file.Text.IndexOf("Shared",StringComparison.Ordinal);
        var refs=service.FindReferences(file.Path,pos);
        Assert.Equal(3,refs.Count);
        Assert.Single(refs,r=>r.FilePath==provider.Path && r.Range.Start==6);
        int[] positions=[8,consumer.Text.IndexOf("=Shared\nprint",StringComparison.Ordinal)+1];
        Assert.Equal(positions,refs.Where(r=>r.FilePath==consumer.Path).Select(r=>r.Range.Start).Order().ToArray());
        var edits=service.Rename(file.Path,pos,"Updated").Changes;
        Assert.Equal(2,edits.Count);
        Assert.Single(edits[provider.Path]);
        Assert.Equal(positions,edits[consumer.Path].Select(e=>e.Range.Start).Order().ToArray());
    }
}

public sealed class SiteAndScopeTests : IDisposable
{
    readonly string root=Directory.CreateTempSubdirectory("lua-site-").FullName;
    string P(string name)=>Path.Combine(root,name);
    public void Dispose()=>Directory.Delete(root,true);

    [Theory]
    [InlineData("First")]
    [InlineData("Second")]
    public void ImportedNavigation(string space)
    {
        var ws=new Workspace([root]);
        foreach(var n in new[]{"First","Second"}) ws.AddFile(P(n+".lua"),"---@namespace "+n+"\n---@class Item\n---@field count integer\nlocal o={}");
        var text="---@using "+space+"\n---@type Item\nlocal v\nlocal result=v.count";
        ws.AddFile(P("use.lua"),text);ws.Analyze();var service=new LanguageService(ws);
        Assert.Equal(ws.FindFile(P(space+".lua")).Path,service.GotoDefinition(P("use.lua"),text.IndexOf("Item",StringComparison.Ordinal)).FilePath);
        Assert.Equal(ws.FindFile(P(space+".lua")).Path,service.GotoDefinition(P("use.lua"),text.LastIndexOf("count",StringComparison.Ordinal)).FilePath);
    }

    [Theory]
    [InlineData(true,true)] [InlineData(false,true)] [InlineData(true,false)] [InlineData(false,false)]
    public void MetaFields(bool metaFirst,bool prefer)
    {
        var ws=new Workspace([root],analyzerConfig:new AnalyzerConfig { MetaOverrideFileDefine=prefer });
        foreach(var meta in new[]{metaFirst,!metaFirst})
            ws.AddFile(P(meta?"m.lua":"f.lua"),(meta?"---@meta\n":"")+"---@class Shared\n---@field data "+(meta?"integer":"string")+"\nlocal o={}");
        ws.Analyze();
        foreach(var index in new[]{ws.Symbols,new LanguageService(ws).Symbols})
        {
            var type=index.FindField("Shared","data").Type;
            if(prefer) Assert.Equal(LuaType.Integer,type);
            else Assert.Equal(new[]{"integer","string"},Assert.IsType<UnionType>(type).Types.Select(t=>t.DisplayName).Order().ToArray());
        }
    }

    [Theory]
    [InlineData("#a >= 2",2,"string")]
    [InlineData("#a > 1",2,"string")]
    [InlineData("2 <= #a",2,"string")]
    [InlineData("#a == 2",3,"string?")]
    [InlineData("#a == 2",0,"string?")]
    [InlineData("#a < 2",1,"string?")]
    public void ArrayGuards(string condition,int index,string expected)
    {
        var text=$"---@type string[]\nlocal a\nif {condition} then\nlocal inner=a[{index}]\nend\nlocal outside=a[1]";
        var model=SemanticModel.Analyze(text,analyzerConfig:ProjectConfig.Parse("{}"));
        Assert.Equal(expected,model.RootScope.InnermostAt(text.IndexOf("inner",StringComparison.Ordinal)).Lookup("inner").Type.DisplayName);
        Assert.Equal("string?",model.FindSymbol("outside").Type.DisplayName);
    }

    [Theory]
    [InlineData("integer","1|2",true,false)]
    [InlineData("integer","1|2",false,true)]
    [InlineData("string","'foo'|'bar'",true,false)]
    [InlineData("string","1|2",true,true)]
    public void LiteralContracts(string input,string options,bool enabled,bool mismatch)
    {
        var config=ProjectConfig.Parse("{\"strict.docBaseConstMatchBaseType\":"+(enabled?"true":"false")+",\"diagnostics.enables\":[\"param-type-mismatch\"]}");
        var m=SemanticModel.Analyze($"---@alias Id {options}\n---@param id Id\nlocal function f(id) end\n---@type {input}\nlocal a\nf(a)",analyzerConfig:config);
        Assert.Equal(mismatch,m.Diagnostics.Any(d=>d.Code=="param-type-mismatch"));
    }

    [Theory]
    [InlineData("z.lua","a.lua")]
    [InlineData("a.lua","z.lua")]
    public void TransitiveGlobal(string provider,string consumer)
    {
        var ws=new Workspace([root]);
        var use=ws.AddFile(P(consumer),"local result=SharedValue");
        ws.AddFile(P(provider),"SharedValue=require('data').value");
        ws.AddFile(P("data.lua"),"return {value=42}");ws.Analyze();
        Assert.Equal("integer",use.Model.FindSymbol("result").Type.DisplayName);
        ws.AddFile(P("data.lua"),"return {value='changed'}");ws.AnalyzeFile(P("data.lua"));
        Assert.Equal("string",use.Model.FindSymbol("result").Type.DisplayName);
    }

    [Fact]
    public void GlobalChangeAndRemoval()
    {
        var ws=new Workspace([root]);var query=ws.AddFile(P("use.lua"),"local t=SharedValue");
        ws.AddFile(P("def.lua"),"---@type integer\nSharedValue=1");ws.Analyze();
        Assert.Equal("integer",query.Model.FindSymbol("t").Type.DisplayName);
        ws.AddFile(P("def.lua"),"---@type string\nSharedValue='x'");ws.AnalyzeFile(P("def.lua"));
        Assert.Equal("string",query.Model.FindSymbol("t").Type.DisplayName);
        ws.RemoveFile(P("def.lua"));ws.AnalyzeFile(P("def.lua"));
        Assert.Equal("unknown",query.Model.FindSymbol("t").Type.DisplayName);
    }

    [Theory]
    [InlineData("default")] [InlineData("mixin")] [InlineData("custom")]
    public void HtmlTree(string variant)
    {
        File.WriteAllText(P("lib.lua"),"---@class Box\n---@field count integer\nlocal box={}\n---@alias Key string\nreturn box");
        var args=new List<string>{"--docs","--site","--html",P("lib.lua"),"--site-name","A <B>","-o",P("output")};
        if(variant=="mixin") { Directory.CreateDirectory(P("extra"));File.WriteAllText(P("extra/about.txt"),"notes");args.AddRange(["--mixin",P("extra")]); }
        if(variant=="custom") { Directory.CreateDirectory(P("tpl"));File.WriteAllText(P("tpl/base.html"),"<title>{{ site_name }}</title><main>{% block content %}{% endblock content %}</main>");args.AddRange(["--override-template",P("tpl")]); }
        var err=new StringWriter();Assert.True(DocumentationCommand.Run(args.ToArray(),TextWriter.Null,err)==0,err.ToString());
        var index=File.ReadAllText(P("output/index.html"));Assert.Contains("A &lt;B&gt;",index);
        Assert.Contains("class/Box.html",index);Assert.Contains("alias/Key.html",index);
        var box=File.ReadAllText(P("output/class/Box.html"));Assert.Contains("count",box);Assert.Contains("integer",box);
        Assert.Contains("window.SEARCH_INDEX",File.ReadAllText(P("output/static/search-index.js")));
        Assert.True(File.Exists(P("output/static/main.js")));Assert.NotEmpty(Directory.GetFiles(P("output/static/fonts")));
        if(variant=="mixin") Assert.Equal("notes",File.ReadAllText(P("output/about.txt")));
        if(variant=="custom") Assert.StartsWith("<title>",box);else Assert.Contains("../static/rustdoc.css",box);
        Assert.Equal(2,DocumentationCommand.Run(args.ToArray(),TextWriter.Null,err));
    }
}
