using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class ExportToolTests
{
    [Theory]
    [InlineData("{\"type\":\"integer\"}","---@alias Root integer")]
    [InlineData("{\"type\":[\"string\",\"null\"]}","---@alias Root string | nil")]
    [InlineData("{\"enum\":[\"a\",\"b\"]}","---@alias Root \"a\" | \"b\"")]
    [InlineData("{\"type\":\"array\",\"items\":{\"type\":\"boolean\"}}","---@alias Root boolean[]")]
    [InlineData("{\"additionalProperties\":{\"type\":\"number\"}}","---@alias Root table<string, number>")]
    [InlineData("{\"oneOf\":[{\"type\":\"string\"},{\"type\":\"number\"}]}","---@alias Root string | number")]
    public void Schema(string json,string expected) => Assert.Contains(expected,SchemaAnnotations.Convert(json));
    [Fact]
    public void Recursive()
    {
        var src=SchemaAnnotations.Convert("""
        {"title":"Tree","properties":{"name":{"type":"string"},"items":{"type":"array","items":{"$ref":"#"}},"info":{"properties":{"size":{"type":"integer"}}}},"required":["name"]}
        """);
        var model=SemanticModel.Analyze(src);
        var tree=Assert.Single(model.Classes,c=>c.Name=="Tree");
        Assert.False(Assert.Single(tree.Fields,f=>f.Name=="name").Optional);
        var items=Assert.Single(tree.Fields,f=>f.Name=="items");
        Assert.True(items.Optional);
        Assert.Equal("Tree[]",items.Type.DisplayName);
        Assert.Equal("integer",model.FindClass("Tree_info").Fields.Single().Type.DisplayName);
    }
    [Fact]
    public void UnknownReference() => Assert.Throws<System.Text.Json.JsonException>(()=>SchemaAnnotations.Convert("{\"$ref\":\"#/missing\"}"));
    [Fact]
    public void Documentation()
    {
        var m=SemanticModel.Analyze("---@class Box<T>\n---@field value T\n---@field private secret string\nlocal Box={}\n---@param x integer\n---@return string\nlocal function show(x) return 'a' end");
        var doc=ApiDocumentation.Markdown([("main",m)]);
        Assert.Contains("Box<T>",doc); Assert.Contains("value: T",doc); Assert.DoesNotContain("secret",doc);
        Assert.Contains("show",doc); Assert.Contains("x: integer",doc);
    }
}
