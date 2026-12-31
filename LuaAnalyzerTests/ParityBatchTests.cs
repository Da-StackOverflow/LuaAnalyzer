using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public sealed class ParityBatchTests
{
    private static readonly Lazy<SemanticModel> Model=new(()=>SemanticModel.Analyze(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"ParityProbe.lua")),analyzerConfig:ProjectConfig.Parse("{}")));
    [Theory]
    [InlineData("difference","number")]
    [InlineData("addition","string | boolean")]
    [InlineData("left","number")]
    [InlineData("right","string")]
    [InlineData("extra","boolean")]
    [InlineData("field","string")]
    [InlineData("missing","any")]
    [InlineData("observed","integer?")]
    [InlineData("beyond","string?")]
    [InlineData("checked","integer")]
    [InlineData("narrowed","string")]
    [InlineData("conflict","never")]
    [InlineData("key","string")]
    [InlineData("val","integer")]
    [InlineData("index","number")]
    [InlineData("value","string")]
    [InlineData("iterK","number")]
    [InlineData("iterV","string")]
    [InlineData("assignedA","string")]
    [InlineData("assignedB","number")]
    [InlineData("after","integer")]
    [InlineData("lookup","integer")]
    [InlineData("lookup2","integer")]
    [InlineData("raw","string")]
    [InlineData("gone","never")]
    [InlineData("mergedValue","string")]
    [InlineData("captured","string")]
    [InlineData("A","nil")]
    [InlineData("memberBottom","never")]
    [InlineData("guardedValue","string | Recursive[]")]
    [InlineData("outsideGuard","Recursive?")]
    [InlineData("eventText","string")]
    [InlineData("eventNumber","number")]
    [InlineData("byName","number")]
    [InlineData("byId","boolean")]
    [InlineData("annotatedRead","integer")]
    public void Probe(string name,string expected)=>Assert.Equal(expected,Model.Value.FindSymbol(name).Type.DisplayName);

    [Theory]
    [InlineData("A - B","string|number","number","string")]
    [InlineData("A - B","integer|boolean","integer|boolean","never")]
    [InlineData("A + B","string","string","string")]
    [InlineData("A + B","integer","number","integer | number")]
    public void Arithmetic(string op,string a,string b,string expected)
    {
        var m=SemanticModel.Analyze($"---@alias Eval<A,B> {op}\n---@type Eval<{a},{b}>\nlocal value");
        Assert.Equal(expected,m.FindSymbol("value").Type.DisplayName);
    }

    [Theory]
    [InlineData("string","integer")]
    [InlineData("integer","boolean")]
    public void RebindMergedExport(string before,string after)
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var ws=new Workspace([root]);
        var source=Path.Combine(root,"shape.lua");
        string Provider(string field)=>"---@type Merge<{value:number},{value:"+field+"}>\nlocal obj\nreturn obj";
        ws.AddFile(source,Provider(before));
        var client=ws.AddFile(Path.Combine(root,"use.lua"),"local x=require('shape')\nlocal result=x.value");
        ws.Analyze();
        Assert.Equal(before,client.Model.FindSymbol("result").Type.DisplayName);
        ws.AddFile(source,Provider(after));ws.AnalyzeFile(source);
        Assert.Equal(after,client.Model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("````","```")]
    [InlineData("~~~","```")]
    [InlineData("```","```lua")]
    public void ExampleFence(string opener,string nested)
    {
        var source=$"--- {opener}lua\n--- {nested}\n---@type string|integer\n--- {opener}\nlocal n = 1";
        var output=LuaFormatter.Format(source);
        Assert.Contains("---@type string|integer",output);
        Assert.Equal(output,LuaFormatter.Format(output));
    }

    [Theory]
    [InlineData("Box.extra=1","nil")]
    [InlineData("Box.other=1","unknown")]
    [InlineData("do local Box={} Box.extra=1 end","unknown")]
    public void ClassTableIsolation(string write,string expected)
    {
        var model=SemanticModel.Analyze("---@class Box\n---@field existing string\n\n---@type Box\nBox={}\n"+write+"\n---@type Box\nlocal instance\nlocal result=instance.extra\nlocal known=instance.existing");
        Assert.Equal(expected,model.FindSymbol("result").Type.DisplayName);
        Assert.Equal("string",model.FindSymbol("known").Type.DisplayName);
    }

    [Theory]
    [InlineData("if c and c.value then return c.value end",false)]
    [InlineData("if c then return c.value end",true)]
    public void OptionalRecursiveReturn(string branch,bool mismatch)
    {
        var source="---@alias NodeValue string | (NodeValue[])\n---@class NodeBox\n---@field value? NodeValue\nlocal api={}\n---@param c? NodeBox\n---@return NodeValue\nfunction api.get(c)\n"+branch+"\nreturn api.get(c)\nend";
        var model=SemanticModel.Analyze(source,analyzerConfig:new AnalyzerConfig());
        Assert.Equal(mismatch,model.Diagnostics.Any(d=>d.Code=="return-type-mismatch"));
    }

    [Fact]
    public void TemplateControlFlow()
    {
        var folder=Directory.CreateTempSubdirectory();
        string P(string file)=>Path.Combine(folder.FullName,file);
        try
        {
            File.WriteAllText(P("sample.lua"),"---@class Record\n---@field name string\nlocal t={}\nreturn t");
            Directory.CreateDirectory(P("tpl"));
            File.WriteAllText(P("tpl/header.html"),"{{site_name | upper | escape}}{% for g in globals %}{{g.name}}{% else %}{% include 'empty.html' %}{% endfor %}");
            File.WriteAllText(P("tpl/empty.html"),"<!--empty-->");
            File.WriteAllText(P("tpl/base.html"),"{% include 'header.html' %}{% if doc %}{{doc.name | lower}}{% else %}{% for t in types %}{{loop.index}}:{{t.name}}{% if not loop.last %},{% endif %}{% endfor %}{% endif %}<main>{% block content %}{% endblock %}</main>");
            var err=new StringWriter();
            Assert.True(DocumentationCommand.Run(["--docs","--site","--html",P("sample.lua"),"--site-name","a<b>","--override-template",P("tpl"),"-o",P("docs")],TextWriter.Null,err)==0,err.ToString());
            Assert.StartsWith("A&lt;B&gt;<!--empty-->1:Record<main>",File.ReadAllText(P("docs/index.html")));
            Assert.StartsWith("A&lt;B&gt;<!--empty-->record<main>",File.ReadAllText(P("docs/class/Record.html")));
        }
        finally { folder.Delete(true); }
    }
}
