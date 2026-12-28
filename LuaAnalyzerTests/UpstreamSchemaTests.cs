using LuaAnalyzer.Analysis;
using System.Text.Json.Nodes;
namespace LuaAnalyzer.Tests;

public class UpstreamSchemaTests
{
    // Ported from schema_to_emmylua/src/converter.rs. Check every original substring.
    [Fact] public void SimpleObject()
    {
        var output=SchemaAnnotations.ConvertUpstream("""{"title":"Config","type":"object","properties":{"name":{"type":"string","description":"The name"},"count":{"type":"integer","description":"Item count"}},"required":["name"]}""");
        Assert.Contains("---@class schema.Config",output);
        Assert.Contains("--- The name\n---@field name string",output);
        Assert.Contains("--- Item count\n---@field count integer?",output);
    }
    [Fact] public void EnumAlias()
    {
        var output=SchemaAnnotations.ConvertUpstream("""{"title":"Root","type":"object","properties":{},"$defs":{"Color":{"type":"string","enum":["red","green","blue"]}}}""");
        Assert.Contains("---@alias schema.Color",output);
        foreach(var color in new[]{"red","green","blue"}) Assert.Contains("---| \""+color+"\"",output);
    }
    [Fact] public void OneOfWithConst()
    {
        var output=SchemaAnnotations.ConvertUpstream("""{"title":"Root","type":"object","properties":{},"$defs":{"Level":{"oneOf":[{"type":"string","const":"error","description":"Error level"},{"type":"string","const":"warning","description":"Warning level"}]}}}""");
        Assert.Contains("---@alias schema.Level",output);
        Assert.Contains("---| \"error\" # Error level",output);
        Assert.Contains("---| \"warning\" # Warning level",output);
    }
    [Fact] public void RefField()=>Assert.Contains("---@field level schema.Level?",SchemaAnnotations.ConvertUpstream("""{"title":"Root","type":"object","properties":{"level":{"$ref":"#/$defs/Level","default":"info"}},"$defs":{"Level":{"oneOf":[{"type":"string","const":"info"},{"type":"string","const":"error"}]}}}"""));
    [Fact] public void NullableType()=>Assert.Contains("---@field name string?",SchemaAnnotations.ConvertUpstream("""{"title":"Config","type":"object","properties":{"name":{"type":["string","null"]}}}"""));
    [Fact] public void ArrayField()=>Assert.Contains("---@field items string[]?",SchemaAnnotations.ConvertUpstream("""{"title":"Config","type":"object","properties":{"items":{"type":"array","items":{"type":"string"}}}}"""));
    [Fact] public void AdditionalPropertiesMap()=>Assert.Contains("---@field settings table<string, schema.Level>?",SchemaAnnotations.ConvertUpstream("""{"title":"Config","type":"object","properties":{"settings":{"type":"object","additionalProperties":{"$ref":"#/$defs/Level"}}},"$defs":{"Level":{"oneOf":[{"type":"string","const":"info"},{"type":"string","const":"error"}]}}}"""));
    [Fact] public void AnyOfAlias()
    {
        var output=SchemaAnnotations.ConvertUpstream("""{"title":"Root","type":"object","properties":{},"$defs":{"Item":{"anyOf":[{"type":"string","description":"Simple string path"},{"$ref":"#/$defs/ItemConfig","description":"Config object"}]},"ItemConfig":{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}}}""");
        Assert.Contains("---@alias schema.Item",output);
        Assert.Contains("---| string # Simple string path",output);
        Assert.Contains("---| schema.ItemConfig # Config object",output);
    }
    [Fact] public void SpecialFieldName()=>Assert.Contains("---@field [\"$schema\"] string?",SchemaAnnotations.ConvertUpstream("""{"title":"Config","type":"object","properties":{"$schema":{"type":["string","null"]}}}"""));
    [Fact] public void DescriptionAboveField()=>Assert.Contains("--- The name of the config\n---@field name string\n",SchemaAnnotations.ConvertUpstream("""{"title":"Config","type":"object","properties":{"name":{"type":"string","description":"The name of the config"}},"required":["name"]}"""));

    [Theory]
    [InlineData("{\"patternProperties\":{\"^x\":{\"type\":\"integer\"}},\"additionalProperties\":false}","table<string, integer>")]
    [InlineData("{\"type\":[\"object\",\"null\"],\"additionalProperties\":{\"type\":\"string\"}}","table<string, string> | nil")]
    [InlineData("{\"properties\":{},\"patternProperties\":{\"x\":{\"type\":\"number\"}},\"additionalProperties\":{\"type\":\"string\"}}","---@field [string] number | string")]
    [InlineData("{\"allOf\":[{\"properties\":{},\"additionalProperties\":{\"type\":\"number\"}},{\"properties\":{}}]}","---@field [string] number")]
    [InlineData("{\"markdownDescription\":\"First\\nSecond\",\"type\":\"number\"}","--- First\n--- Second")]
    public void MapProjection(string json,string expected)=>Assert.Contains(expected,SchemaAnnotations.Convert(json).ReplaceLineEndings("\n"));

    [Theory]
    [InlineData("{\"type\":\"array\",\"minItems\":2,\"maxItems\":2,\"items\":{\"type\":\"integer\"}}","[integer, integer]")]
    [InlineData("{\"type\":\"array\",\"minItems\":1,\"items\":false}","never")]
    [InlineData("{\"type\":\"array\",\"minItems\":2,\"maxItems\":1}","never")]
    [InlineData("{\"type\":\"array\",\"prefixItems\":[false],\"minItems\":1}","never")]
    [InlineData("{\"type\":\"array\",\"maxItems\":0}","never[]")]
    [InlineData("{\"type\":\"array\",\"prefixItems\":[{\"type\":\"string\"}],\"minItems\":2,\"maxItems\":2,\"items\":{\"type\":\"integer\"}}","[string, integer]")]
    public void BoundedArrays(string schema,string expected)=>Assert.Equal("---@alias Root "+expected,SchemaAnnotations.Convert(schema).Trim().Split('\n').Last());

    [Theory][InlineData(true)][InlineData(false)]
    public void FileLocal(bool local)
    {
        var output=SchemaAnnotations.ConvertUpstream("""{"title":"Tree","properties":{"next":{"$ref":"#"}},"$defs":{"Kind":{"enum":[1,2]}}}""",local);
        var flag=local?"(file)":"";
        Assert.Contains("---@class"+flag+" schema.Tree",output);
        Assert.Contains("---@alias"+flag+" schema.Kind",output);
        Assert.Contains("---@field next schema.Tree?",output);
        Assert.DoesNotContain("\r",output);
    }
    [Theory]
    [InlineData("completion","autoRequireSeparator",".")][InlineData("completion","callSnippet","false")]
    [InlineData("diagnostics","enable","true")][InlineData("hint","enumParamHint","false")]
    [InlineData("workspace","encoding","utf-8")][InlineData("semanticTokens","renderDocumentationMarkup","true")]
    public void ConfigurationDefaults(string group,string key,string expected)
    {
        var props=JsonNode.Parse(MaintenanceCommand.ConfigurationSchema())["properties"];
        Assert.Equal(expected,props[group]["properties"][key]["default"].ToJsonString().Trim('"'));
        Assert.Equal($"#/properties/{group}/properties/{key}",(string)props[group+"."+key]["$ref"]);
    }
}
