using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class ApiIndexTests
{
    private const string Function="--- Read <value>\n---@param key string # input key\n---@return integer # result value\nlocal function fetch(key) return 1 end\nreturn {read=fetch}";
    [Theory][InlineData("\n")][InlineData("\r\n")]
    public void StructuredFunction(string newline)
    {
        var model=SemanticModel.Analyze(Function.ReplaceLineEndings(newline));
        var root=JsonNode.Parse(ApiDocumentation.Json([("module",model)],new Dictionary<SemanticModel,string>{{model,"src/init.lua"}}));
        var module=Assert.Single(root["modules"].AsArray());
        Assert.Equal("src/init.lua",(string)module["file"]);
        var fn=Assert.Single(module["members"].AsArray());
        Assert.Equal("fn",(string)fn["type"]);
        Assert.Equal("read",(string)fn["name"]);
        Assert.Equal(4,(int)fn["loc"]["line"]);
        Assert.Equal("Read <value>",(string)fn["description"]);
        Assert.Equal("input key",(string)fn["params"][0]["desc"]);
        Assert.Equal("string",(string)fn["params"][0]["typ"]);
        Assert.Equal("result value",(string)fn["returns"][0]["desc"]);
        Assert.Equal("integer",(string)fn["returns"][0]["typ"]);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public void ExportedComments(bool html)
    {
        var model=SemanticModel.Analyze(Function);
        var result=html?HtmlDocumentation.Render([("module",model)]):ApiDocumentation.Markdown([("module",model)]);
        Assert.Contains("Read &lt;value&gt;",result);
        Assert.Contains("input key",result);
        Assert.Contains("result value",result);
    }
    [Theory][InlineData("class")][InlineData("enum")][InlineData("alias")]
    public void TypeIndex(string kind)
    {
        var model=SemanticModel.Analyze("---@class Box<T>\n---@field private secret string\n---@field item T\nlocal Box={}\n---@alias Id integer\n---@enum Color\nlocal Color={Red=1}");
        var json=ApiDocumentation.Json([("model",model)]);
        var entry=Assert.Single(JsonNode.Parse(json)["types"].AsArray(),t=>(string)t["type"]==kind);
        Assert.DoesNotContain("secret",json);
        Assert.True((int)entry["loc"][0]["line"]>0);
        if(kind=="class") {Assert.Equal("T",(string)entry["generics"][0]["name"]);Assert.Equal("item",(string)Assert.Single(entry["members"].AsArray())["name"]);}
        if(kind=="alias") Assert.Equal("integer",(string)entry["typ"]);
        if(kind=="enum") Assert.Equal("1",(string)entry["members"][0]["literal"]);
    }
    [Theory][InlineData("md")][InlineData("html")][InlineData("json")]
    public void DuplicateEnumValuesKeepBothNames(string format)
    {
        var model=SemanticModel.Analyze("---@enum Status\nlocal Status={Success=1,Accepted=1}");
        var result=format switch {"md"=>ApiDocumentation.Markdown([("demo",model)]),"html"=>HtmlDocumentation.Render([("demo",model)]),_=>ApiDocumentation.Json([("demo",model)])};
        Assert.Contains("Success",result);
        Assert.Contains("Accepted",result);
    }
    [Fact] public void IndexOrderAndSettings()
    {
        var a=SemanticModel.Analyze("return {x=42}");var b=SemanticModel.Analyze("return {y=true}");
        var config=ProjectConfig.Parse("""{"diagnostics.diagnosticInterval":123,"strict.requirePath":true}""");
        var index=ApiDocumentation.Json([("z",a),("a",b)],config:config);
        Assert.Equal(index,ApiDocumentation.Json([("a",b),("z",a)],config:config));
        var parsed=JsonNode.Parse(index);
        Assert.Equal("a",(string)parsed["modules"][0]["name"]);
        Assert.True((bool)parsed["config"]["strict"]["requirePath"]);
        Assert.Equal(123,(int)parsed["config"]["diagnostics"]["diagnosticInterval"]);
    }
    [Theory][InlineData("a`b","``a`b``")][InlineData("a``b","```a``b```")][InlineData("`x`","`` `x` ``")]
    public void CodeFences(string module,string expected)=>Assert.Contains("## "+expected,ApiDocumentation.Markdown([(module,SemanticModel.Analyze("return 1"))]));

    [Theory][InlineData("--json")][InlineData("--html")][InlineData("--upstream")]
    public async Task ExportCommand(string format)
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            bool schema=format=="--upstream";
            var input=Path.Combine(dir.FullName,schema?"test.json":"test.lua");
            var output=Path.Combine(dir.FullName,"result.txt");
            File.WriteAllText(input,schema?"""{"title":"Demo","properties":{}}""":Function);
            async Task<int> Run()
            {
                var result=typeof(CheckCommand).Assembly.EntryPoint.Invoke(null,new object[]{new[]{schema?"--schema":"--docs",format,input,"-o",output}});
                return result is Task<int> t ? await t : (int)result;
            }
            Assert.Equal(0,await Run());
            var text=File.ReadAllText(output);
            Assert.Contains(schema?"---@class schema.Demo":format=="--json"?"\"modules\"":"<h3>read</h3>",text);
            Assert.Equal(2,await Run());
            Assert.Equal(text,File.ReadAllText(output));
        }
        finally {dir.Delete(true);}
    }
}
