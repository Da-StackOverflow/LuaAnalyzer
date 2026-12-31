using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class FieldReadParityTests
{
    private const string Prefix = "---@class Box<T>\n---@field value T\nlocal Box={}\n---@class Item\n---@field name string\nlocal Item={}\n";
    private static SemanticModel Model(string type, string body) => SemanticModel.Analyze(Prefix + "---@type " + type + "\nlocal obj\n" + body, analyzerConfig: new AnalyzerConfig());
    [Theory]
    [InlineData("Item?", "obj.name", "string")]
    [InlineData("Item|nil", "obj['name']", "string")]
    [InlineData("Item|Box<integer>", "obj.name", "string")]
    [InlineData("Item|Box<integer>", "obj['value']", "integer")]
    [InlineData("Box<string>|Box<integer>", "obj.value", "string | integer")]
    [InlineData("Item|table<string,integer>", "obj.name", "string | integer")]
    [InlineData("Item", "obj['name']", "string")]
    [InlineData("Box<integer>", "obj['value']", "integer")]
    [InlineData("string[]", "obj[2]", "string")]
    [InlineData("table<string,integer>", "obj.x", "integer")]
    [InlineData("table<integer,string>", "obj[1]", "string")]
    [InlineData("table<string,Item>", "obj['a'].name", "string")]
    public void Read(string type, string expr, string expected)
    {
        var m = Model(type, "local r=" + expr);
        Assert.Equal(expected, m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics, d => d.Code == "undefined-field");
    }
    [Theory]
    [InlineData("Item?", "local x=obj.bad", "bad")]
    [InlineData("Item|Box<string>", "local x=obj['bad']", "'bad'")]
    [InlineData("Item|Box<string>", "if obj.bad then end", "bad")]
    [InlineData("Item", "local x=obj.missing", "missing")]
    [InlineData("Item", "local x=obj['missing']", "'missing'")]
    [InlineData("Box<string>", "local x=obj.other", "other")]
    [InlineData("string[]", "local x=obj.bad", "bad")]
    [InlineData("table<integer,string>", "local x=obj['bad']", "'bad'")]
    [InlineData("table<string,integer>", "local x=obj[42]", "42")]
    [InlineData("Item", "if true then local x=obj['bad'] end", "'bad'")]
    public void Missing(string type, string body, string key)
    {
        var d = Assert.Single(Model(type,body).Diagnostics, d => d.Code == "undefined-field");
        Assert.Equal((Prefix + "---@type " + type + "\nlocal obj\n" + body).LastIndexOf(key, StringComparison.Ordinal), d.Range.Start);
        Assert.Equal(key.Length, d.Range.Length);
    }
    [Theory]
    [InlineData("if obj['probe'] then end")]
    [InlineData("while obj['probe'] do break end")]
    [InlineData("local x=obj[unknown]")]
    [InlineData("obj['new']=1")]
    public void Probe(string body) => Assert.DoesNotContain(Model("Item",body).Diagnostics, d => d.Code == "undefined-field");
}
