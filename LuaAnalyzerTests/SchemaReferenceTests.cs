using System.Text.Json;
using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class SchemaReferenceTests
{
    [Theory]
    [InlineData("allOf", "true,{\"type\":\"string\"}", "string")]
    [InlineData("allOf", "{\"type\":\"number\"},false", "never")]
    [InlineData("allOf", "true,true", "any")]
    [InlineData("anyOf", "false,{\"type\":\"integer\"}", "integer")]
    [InlineData("anyOf", "true,{\"type\":\"string\"}", "any")]
    [InlineData("oneOf", "false,false", "never")]
    [InlineData("oneOf", "true,true", "never")]
    [InlineData("oneOf", "false,{\"type\":\"boolean\"}", "boolean")]
    public void BooleanBranches(string op, string options, string expected)
    {
        var result = SchemaAnnotations.Convert($"{{\"{op}\":[{options}]}}");
        Assert.Contains("---@alias Root " + expected, result.ReplaceLineEndings("\n").Split('\n'));
    }

    [Fact]
    public void TrueAllOfBranchKeepsObjectProperties()
    {
        var result = SchemaAnnotations.Convert("""{"allOf":[true,{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}]}""");
        Assert.Contains("---@field name string", result);
    }

    [Theory]
    [InlineData("true","Root any")]
    [InlineData("false","Root never")]
    [InlineData("{\"properties\":{\"x\":true},\"allOf\":[false]}","Root never")]
    [InlineData("{\"type\":[\"array\",\"null\"],\"items\":{\"type\":\"string\"}}","Root string[] | nil")]
    [InlineData("{\"allOf\":[{\"type\":[\"string\",\"null\"]},{\"type\":\"number\"}]}","Root (string | nil) & number")]
    [InlineData("{\"$ref\":\"#/$defs/a~1b~0c\",\"$defs\":{\"a/b~c\":{\"type\":\"integer\"}}}","Root a_b_c")]
    [InlineData("{\"$ref\":\"#/$defs/a%20b\",\"$defs\":{\"a b\":true}}","Root a_b")]
    [InlineData("{\"$ref\":\"#/oneOf/0\",\"oneOf\":[{\"type\":\"string\"}]}","Root_oneOf_0 string")]
    public void Forms(string schema,string output)=>Assert.Contains("---@alias "+output,SchemaAnnotations.Convert(schema));
    [Theory]
    [InlineData("#/properties/child")][InlineData("#node")]
    public void SharedNode(string pointer)
    {
        var result=SchemaAnnotations.Convert("""
        {"properties":{"alias":{"$ref":"POINTER"},"child":{"$anchor":"node","properties":{"next":{"$ref":"#node"},"count":{"type":"integer","description":"size\n---@class Injected"}}}}}
        """.Replace("POINTER",pointer));
        var m=SemanticModel.Analyze(result);
        Assert.Equal(2,m.Classes.Count);
        var root=m.FindClass("Root");
        var name=root.Fields.Single(f=>f.Name=="alias").Type.DisplayName;
        Assert.Equal(name,root.Fields.Single(f=>f.Name=="child").Type.DisplayName);
        var child=m.FindClass(name);
        Assert.Equal(name,child.Fields.Single(f=>f.Name=="next").Type.DisplayName);
        Assert.Equal("integer",child.Fields.Single(f=>f.Name=="count").Type.DisplayName);
    }
    [Fact] public void SameTitleAndLocalAnchor()
    {
        var dir=Directory.CreateTempSubdirectory("schema-scope-");
        var main=Path.Combine(dir.FullName,"main.json");
        var paths=new[]{Path.Combine(dir.FullName,"a.json"),Path.Combine(dir.FullName,"b.json")};
        try
        {
            File.WriteAllText(main,"""{"properties":{"a":{"$ref":"a.json"},"b":{"$ref":"b.json"}}}""");
            foreach(var file in paths) File.WriteAllText(file,"""{"title":"Node","$anchor":"local","properties":{"self":{"$ref":"#local"}}}""");
            var m=SemanticModel.Analyze(SchemaAnnotations.ConvertFile(main));
            var fields=m.FindClass("Root").Fields;
            Assert.Equal(2,fields.Select(f=>f.Type.DisplayName).Distinct().Count());
            foreach(var field in fields) Assert.Equal(field.Type.DisplayName,m.FindClass(field.Type.DisplayName).Fields.Single().Type.DisplayName);
        }
        finally { File.Delete(main); foreach(var file in paths) File.Delete(file); dir.Delete(); }
    }
    [Fact] public void MutualFiles()
    {
        var dir=Directory.CreateTempSubdirectory("schema-ref-");
        var main=Path.Combine(dir.FullName,"main.json");
        var a=Path.Combine(dir.FullName,"a.json");
        var b=Path.Combine(dir.FullName,"b.json");
        try
        {
            File.WriteAllText(main,"""{"title":"Home","properties":{"first":{"$ref":"a.json"},"second":{"$ref":"b.json#node"},"copy":{"$ref":"a.json#"}}}""");
            File.WriteAllText(a,"""{"title":"Node","properties":{"parent":{"$ref":"main.json"},"self":{"$ref":"#"},"child":{"$ref":"b.json#/$defs/node"}}}""");
            File.WriteAllText(b,"""{"$defs":{"node":{"$anchor":"node","properties":{"back":{"$ref":"a.json"}}}}}""");
            var m=SemanticModel.Analyze(SchemaAnnotations.ConvertFile(main));
            Assert.Equal(3,m.Classes.Count);
            string Field(string cls,string key)=>m.FindClass(cls).Fields.Single(f=>f.Name==key).Type.DisplayName;
            Assert.Equal("Node",Field("Home","copy")); Assert.Equal("Node",Field("Home","first"));
            Assert.Equal("Home",Field("Node","parent")); Assert.Equal("Node",Field("Node","self"));
            Assert.Equal(Field("Node","child"),Field("Home","second"));
            Assert.Equal("Node",Field(Field("Home","second"),"back"));
        }
        finally { File.Delete(main); File.Delete(a); File.Delete(b); dir.Delete(); }
    }
    [Theory]
    [InlineData("../outside.json")][InlineData("https://example.com/schema.json")][InlineData("file:///tmp/schema.json")][InlineData("text.lua")]
    public void RejectExternal(string target)
    {
        var dir=Directory.CreateTempSubdirectory("schema-path-");
        var main=Path.Combine(dir.FullName,"main.json");
        try { File.WriteAllText(main,"{\"$ref\":\""+target+"\"}"); Assert.Throws<JsonException>(()=>SchemaAnnotations.ConvertFile(main)); }
        finally { File.Delete(main); dir.Delete(); }
    }
    [Theory]
    [InlineData("child.json")]
    [InlineData("https://example.org/types/child.json#node")]
    [InlineData("child.json#/$defs/self")]
    public void EmbeddedResource(string reference)
    {
        var result=SchemaAnnotations.Convert("""
        {"$id":"https://example.org/types/main.json","$anchor":"node",
         "$defs":{"Child":{"$id":"child.json","$anchor":"node","$defs":{"self":{"$ref":"#"}},
          "properties":{"self":{"$ref":"#node"},"parent":{"$ref":"main.json#node"}}}},
         "properties":{"value":{"$ref":"REF"}}}
        """.Replace("REF",reference));
        Assert.Contains("---@field self? Child",result);
        Assert.Contains("---@field parent? Root",result);
        if(reference.Contains("$defs")) Assert.Contains("---@alias Child_self Child",result);
        else Assert.Contains("---@field value? Child",result);
    }
    [Theory]
    [InlineData("{\"$id\":42}")]
    [InlineData("{\"$id\":\"a.json#bad\"}")]
    [InlineData("{\"$defs\":{\"a\":{\"$id\":\"x\"},\"b\":{\"$id\":\"x\"}}}")]
    [InlineData("{\"$id\":\"https://example.org/main\",\"$ref\":\"remote.json\"}")]
    public void InvalidResource(string schema)=>Assert.Throws<JsonException>(()=>SchemaAnnotations.Convert(schema));
    [Fact] public void NullableObject()
    {
        var result=SchemaAnnotations.Convert("""{"title":"Point","type":["object","null"],"properties":{"x":{"type":"number"}}}""");
        Assert.Contains("---@alias Point Point_Object | nil",result);
        Assert.Equal("number",SemanticModel.Analyze(result).FindClass("Point_Object").Fields.Single().Type.DisplayName);
    }
    [Theory]
    [InlineData("#/oneOf/01")][InlineData("#/oneOf/3")][InlineData("#/bad~3")][InlineData("#absent")][InlineData("other.json")]
    public void Invalid(string reference)=>Assert.Throws<JsonException>(()=>SchemaAnnotations.Convert(JsonSerializer.Serialize(new Dictionary<string,object>{{"$ref",reference},{"oneOf",new[]{true,false}}})));
}
