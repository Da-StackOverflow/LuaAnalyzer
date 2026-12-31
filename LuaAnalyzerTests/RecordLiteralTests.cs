using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class RecordLiteralTests
{
    private const string Defs = "---@class Box<T>\n---@field value T\n---@field label? string\nlocal Box={}\n---@class Count: Box<integer>\n---@field ok boolean\nlocal Count={}\n";

    [Theory]
    [InlineData("Box<integer>", "{value=1}", null)]
    [InlineData("Box<integer>", "{value='bad'}", "'bad'")]
    [InlineData("Box<string>", "{['value']=42}", "42")]
    [InlineData("Box<string>", "{value='x',label=false}", "false")]
    [InlineData("Box<string>", "{value='x',label=nil}", null)]
    [InlineData("Count", "{ok=true,value=1}", null)]
    [InlineData("Count", "{ok=true,value='bad'}", "'bad'")]
    [InlineData("Box<integer[]>", "{value={1,false}}", "false")]
    [InlineData("Box<Count>", "{value={ok=2,value=1}}", "2")]
    [InlineData("{name:string}", "{name=false}", "false")]
    [InlineData("{name:string}", "{name='x'}", null)]
    public void Fields(string type, string literal, string bad)
    {
        foreach (var (code, body) in new[] {
            ("assign-type-mismatch", $"---@type {type}\nlocal t={literal}"),
            ("return-type-mismatch", $"---@return {type}\nlocal function f() return {literal} end"),
            ("param-type-mismatch", $"---@param t {type}\nlocal function f(t) end\nf({literal})") })
        {
            var src = Defs + body;
            var ds = SemanticModel.Analyze(src, analyzerConfig:new AnalyzerConfig()).Diagnostics;
            Assert.DoesNotContain(ds, d => d.Code == "missing-fields");
            if (bad == null) Assert.DoesNotContain(ds, d => d.Code == code);
            else { var r = Assert.Single(ds, d => d.Code == code).Range; Assert.Equal(bad, src.Substring(r.Start,r.Length)); }
        }
    }
}
