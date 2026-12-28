using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;

public class ComposedExportTests
{
    [Fact]
    public void MergeReferencedFields()
    {
        var result=SchemaAnnotations.Convert("""
        {"title":"View","$defs":{"Base":{"properties":{"id":{"type":"integer"},"label":{"type":"string"}}}},
         "allOf":[{"$ref":"#/$defs/Base"},{"required":["id"],"properties":{"label":{"type":"string"}}}],
         "properties":{"active":{"type":"boolean","default":false,"deprecated":true}}}
        """);
        var view=result.Split("---@class Base")[0];
        Assert.Contains("---@class View",view);
        Assert.Contains("---@field id integer",view);
        Assert.Single(view.Split('\n'),l=>l.Contains("---@field label? string"));
        Assert.Contains("---@field active? boolean # Default: false; Deprecated",view);
    }

    [Theory]
    [InlineData("{\"type\":\"array\",\"prefixItems\":[{\"type\":\"string\"},{\"type\":\"integer\"}],\"items\":false,\"minItems\":2}","[string, integer]")]
    [InlineData("{\"type\":\"array\",\"items\":[{\"type\":\"string\"}],\"additionalItems\":{\"type\":\"number\"}}","(string | number)[]")]
    [InlineData("{\"type\":[\"array\",\"null\"],\"prefixItems\":[{\"type\":\"integer\"}],\"items\":false}","integer[] | nil")]
    [InlineData("{\"type\":\"array\",\"prefixItems\":[{\"type\":\"integer\"}]}","any[]")]
    public void ArrayProjection(string json,string expected)
    {
        var result=SchemaAnnotations.Convert(json);
        Assert.Contains("---@alias Root "+expected,result);
        Assert.Empty(LuaParser.Parse(result).Errors);
    }

    [Fact]
    public void RecursiveCombination()
    {
        var result=SchemaAnnotations.Convert("""{"allOf":[{"$ref":"#"},{"properties":{"next":{"$ref":"#"}}}]}""");
        Assert.Contains("---@field next? Root",result);
        Assert.Single(result.Split('\n'),l=>l.StartsWith("---@class"));
    }

    [Fact]
    public void PreserveIntersection()
    {
        var result=SchemaAnnotations.Convert("""{"allOf":[{"properties":{"value":{"type":["integer","null"]}}},{"properties":{"value":{"type":"number"}}}]}""");
        Assert.Contains("---@field value? (integer | nil) & number",result);
    }

    [Fact]
    public void ObjectWithAdditionalFields()
    {
        var result=SchemaAnnotations.Convert("""{"properties":{"n":{"type":"number","markdownDescription":"size"}},"additionalProperties":{"type":"number"}}""");
        Assert.Contains("---@field n? number # size",result);
        Assert.Contains("---@field [string] number",result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FunctionDetails(bool html)
    {
        var model=SemanticModel.Analyze("---@param key string\n---@return integer\nlocal function read(key) return 1 end\nreturn {read=read}");
        var result=html ? HtmlDocumentation.Render([("demo",model)]) : ApiDocumentation.Markdown([("demo",model)]);
        Assert.Contains("Parameter",result);
        Assert.Contains("key: string",result);
        Assert.Contains("Return 1",result);
        Assert.Contains("integer",result);
    }
}
