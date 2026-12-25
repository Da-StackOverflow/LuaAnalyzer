using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class HigherOrderTests
{
    private const string Map = "local function map(arr,cb) local r={} for i,v in ipairs(arr) do r[i]=cb(v) end return r end\n";

    [Theory]
    [InlineData("{1,'s'}", "return v", "r[1]", "integer")]
    [InlineData("{1,'s'}", "return v", "r[2]", "string")]
    [InlineData("{{name='Tom'},{name=42}}", "return v.name", "r[1]", "string")]
    [InlineData("{{name='Tom'},{name=42}}", "return v.name", "r[2]", "integer")]
    [InlineData("{1,'s'}", "return {value=v}", "r[1].value", "integer")]
    [InlineData("{1,'s'}", "return {value=v}", "r[2].value", "string")]
    public void MapElements(string data, string body, string expr, string expected)
    {
        var src = Map + "local a=" + data + " local r=map(a,function(v) " + body + " end)\nlocal result=" + expr;
        Assert.Equal(expected, SemanticModel.Analyze(src).FindSymbol("result").Type.DisplayName);
    }

    [Fact]
    public void MapObjectIsolation()
    {
        var src = Map + "local r=map({1,2},function(v) return {value=v} end) r[1].value='s' local result=r[2].value";
        Assert.Equal("integer", SemanticModel.Analyze(src).FindSymbol("result").Type.DisplayName);
    }

    [Fact]
    public void CallbackCompletion()
    {
        var src = Map + "local r=map({{name='Tom',level=1}},function(v) return v.name end)";
        var service = new LanguageService(new Workspace());
        var items = service.CompleteInText(src, src.IndexOf("v.name") + 2);
        Assert.Equal("integer", Assert.Single(items, i => i.Label == "level").Detail);
        var hover = service.HoverInText(src, src.IndexOf("v.name"));
        Assert.Equal("param", hover.Kind);
        Assert.Contains("name: string", hover.Type.DisplayName);
    }

    [Theory]
    [InlineData("local function f(x) return x end local g=f", "g(42)", "integer")]
    [InlineData("local function f(x) return x end local g=f local h=g", "h('s')", "string")]
    [InlineData("local function f() return 42 end local g=f f=function() return 's' end", "g()", "integer")]
    [InlineData("local function f() return 42 end f=function() return 's' end", "f()", "string")]
    [InlineData("local function apply(cb,x) return cb(x) end", "apply(function(v) return v end,42)", "integer")]
    [InlineData("local function apply(cb,x) return cb(x) end local function get(t) return t.name end", "apply(get,{name='Tom'})", "string")]
    [InlineData("local function apply(cb,x) local g=cb return g(x) end", "apply(function(v) return v end,'s')", "string")]
    [InlineData("local function apply(cb) return cb() end local x,y=apply(function() return 1,'s' end)", "y", "string")]
    [InlineData("local a={} local function run(cb) cb() end run(function() a.x=42 end)", "a.x", "integer")]
    [InlineData("local a={} local function run(cb,t) cb(t) end run(function(v) v.x=42 end,a)", "a.x", "integer")]
    [InlineData("local a={} local function run(cb,t) cb(t) end local function f(v) v.x=42 end run(f,a)", "a.x", "integer")]
    [InlineData("local function run(cb,x) return cb(x) end local a={} local b=run(function(v) return v end,a) b.x=42", "a.x", "integer")]
    public void Call(string setup, string expr, string expected)
    {
        var model = SemanticModel.Analyze(setup + "\nlocal result=" + expr);
        Assert.Equal(expected, model.FindSymbol("result").Type.DisplayName);
    }
}
