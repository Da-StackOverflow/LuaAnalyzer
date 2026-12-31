using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class IteratorTests
{
    [Theory]
    [InlineData("local a={x=42}", "next,a,nil", "k", "string")]
    [InlineData("local a={x=42}", "next,a", "v", "integer")]
    [InlineData("", "next,{1,[3]='s'}", "v", "integer | string")]
    [InlineData("local a={1} local function next() end", "next,a", "v", "unknown")]
    [InlineData("---@generic T\n---@param state T\n---@return integer, T\nlocal function step(state) end", "step,'s'", "v", "string")]
    [InlineData("---@generic T\n---@param state T[]\n---@return integer, T\nlocal function step(state) end", "step,{1,2}", "v", "integer")]
    [InlineData("---@generic K,V\n---@param state table<K,V>\n---@return K,V\nlocal function step(state) end\nlocal a={name=42}", "step,a", "v", "integer")]
    [InlineData("---@generic K,V\n---@param state table<K,V>\n---@return K,V\nlocal function step(state) end\nlocal a={name=42}", "step,a", "k", "string")]
    [InlineData("---@generic T\n---@param state T[][]\n---@return integer,T\nlocal function step(state) end\n---@type string[][]\nlocal a", "step,a", "v", "string")]
    [InlineData("---@return fun(): integer, string\nlocal function make() end", "make()", "v", "string")]
    [InlineData("---@generic T\n---@param val T\n---@return fun(): integer, T\nlocal function make(val) end", "make(42)", "v", "integer")]
    [InlineData("local mt={}\n---@return fun(): integer, string\nfunction mt:__pairs() end\nlocal a=setmetatable({x=1},mt)", "pairs(a)", "v", "string")]
    [InlineData("local mt={}\n---@return fun(): integer, string\nfunction mt:__pairs() end\nlocal a=setmetatable({x=1},mt)", "next,a", "v", "integer")]
    [InlineData("local mt={}\n---@return integer,string\nfunction mt:__call() end\nlocal a=setmetatable({},mt)", "a", "v", "string")]
    [InlineData("local a={1,2}", "ipairs(a)", "k", "integer")]
    [InlineData("local a={1,2}", "ipairs(a)", "v", "integer")]
    [InlineData("local a={1,'s',flag=true}", "ipairs(a)", "v", "integer | string")]
    [InlineData("local a={1,nil,'s'}", "ipairs(a)", "v", "integer")]
    [InlineData("local a={1,[3]='s'}", "ipairs(a)", "v", "integer")]
    [InlineData("local a={1,[3]='s'}", "pairs(a)", "v", "integer | string")]
    [InlineData("local a={1,name='s'}", "pairs(a)", "k", "integer | string")]
    [InlineData("local a={x=1,y=2}", "pairs(a)", "k", "string")]
    [InlineData("local a={x=1,y=2}", "pairs(a)", "v", "integer")]
    [InlineData("", "ipairs({'a','b'})", "v", "string")]
    [InlineData("---@type string[]\nlocal a", "ipairs(a)", "v", "string")]
    [InlineData("---@type table<string, integer>\nlocal a", "pairs(a)", "k", "string")]
    [InlineData("---@type table<string, integer>\nlocal a", "pairs(a)", "v", "integer")]
    [InlineData("local a={{name='Tom'},{name='Jerry'}}", "ipairs(a)", "v.name", "string")]
    [InlineData("local a={} table.insert(a,'s')", "ipairs(a)", "v", "string")]
    [InlineData("local v={42}", "ipairs(v)", "v", "integer")]
    [InlineData("---@return integer?, string\nlocal function step() end", "step", "k", "integer")]
    [InlineData("---@return integer, string\nlocal function step() end", "step,nil,nil", "v", "string")]
    [InlineData("local a={1} local function ipairs(x) end", "ipairs(a)", "v", "unknown")]
    public void Infer(string setup, string iterator, string expr, string expected)
    {
        var src = setup + "\nfor k,v in " + iterator + " do\nlocal result=" + expr + "\nprint(result) end";
        var model = SemanticModel.Analyze(src);
        Assert.Equal(expected, model.RootScope.InnermostAt(src.LastIndexOf("result")).Lookup("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("{1,2}", 0)]
    [InlineData("{'x','y'}", 1)]
    public void CheckLoopArgument(string list, int errors)
    {
        var src = "---@param n integer\nlocal function consume(n) end\nfor k,v in ipairs(" + list + ") do consume(v) end";
        var issues = SemanticModel.Analyze(src, analyzerConfig: new AnalyzerConfig()).Diagnostics.Where(d => d.Code == "param-type-mismatch").ToArray();
        Assert.Equal(errors, issues.Length);
        if (errors > 0) Assert.Equal(src.LastIndexOf("v)"), issues[0].Range.Start);
    }

    [Fact]
    public void Completion()
    {
        const string src = "local a={{name='Tom',level=1},{name='Jerry',level=2}}\nfor k,v in ipairs(a) do\nv.name='x' end";
        var items = new LanguageService(new Workspace()).CompleteInText(src, src.IndexOf("v.name") + 2);
        Assert.Equal("integer", Assert.Single(items, i => i.Label == "level").Detail);
    }

    [Fact]
    public void EachLoopInstantiatesItsOwnState()
    {
        const string src = "---@generic T\n---@param state T[]\n---@return integer,T,T[]\nlocal function step(state) end\n" +
            "for k,v,all in step,{1} do print(v,all) end\nfor k,v,all in step,{'s'} do print(v,all) end";
        var model = SemanticModel.Analyze(src);
        var first = src.IndexOf("print(v,all)") + 6;
        var second = src.LastIndexOf("print(v,all)") + 6;
        Assert.Equal("integer", model.InferAt(first).DisplayName);
        Assert.Equal("integer[]", model.InferAt(first + 2).DisplayName);
        Assert.Equal("string", model.InferAt(second).DisplayName);
        Assert.Equal("string[]", model.InferAt(second + 2).DisplayName);
    }

    [Theory]
    [InlineData("'a','b'",0)]
    [InlineData("'a','c'",1)]
    public void StringIterationChecksLiteralContractWithoutNarrowingHover(string items,int errors)
    {
        var src="---@param kind 'a'|'b'\nlocal function accept(kind) end\nfor _,v in ipairs({"+items+"}) do accept(v) end";
        var model=SemanticModel.Analyze(src,analyzerConfig:new AnalyzerConfig());
        Assert.Equal("string",model.InferAt(src.LastIndexOf("(v)")+1).DisplayName);
        Assert.Equal(errors,model.Diagnostics.Count(d=>d.Code=="param-type-mismatch"));
    }

    [Fact]
    public void NestedHover()
    {
        const string src = "for k,v in ipairs({1}) do for k,v in ipairs({'s'}) do print(v) end print(v) end";
        var service = new LanguageService(new Workspace());
        Assert.Equal("string", service.HoverInText(src, src.IndexOf("print(v)") + 6).Type.DisplayName);
        Assert.Equal("integer", service.HoverInText(src, src.LastIndexOf("print(v)") + 6).Type.DisplayName);
    }
}
