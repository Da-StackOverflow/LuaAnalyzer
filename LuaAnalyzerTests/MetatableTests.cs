using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class MetatableTests
{
    [Theory]
    [InlineData("setmetatable({x=1},{})","integer")]
    [InlineData("setmetatable({},{__index={x='v'}})","string")]
    [InlineData("setmetatable({x=1},{__index={x='v'}})","integer")]
    [InlineData("setmetatable({},{__index=p})","string")]
    [InlineData("setmetatable({},p)","string")]
    [InlineData("setmetatable({},{__index=setmetatable({},{__index=p})})","string")]
    public void Lookup(string expression,string expected)
    {
        var m=SemanticModel.Analyze("local p={x='v'}\np.__index=p\nlocal o="+expression+"\nlocal y=o.x");
        Assert.Equal(expected,m.FindSymbol("y").Type.DisplayName);
    }
    [Fact]
    public void Method()
    {
        var m=SemanticModel.Analyze("local p={}\np.__index=p\n---@return integer\nfunction p:get() return 1 end\nlocal o=setmetatable({},p)\nlocal y=o:get()");
        Assert.Equal("integer",m.FindSymbol("y").Type.DisplayName);
    }
    const string Callable = "local mt={}\n---@param x integer\n---@return string\nfunction mt:__call(x) return 'ok' end\nlocal o=setmetatable({value=1},mt)\n";

    [Theory]
    [InlineData("o(1)",null)]
    [InlineData("o()","missing-parameter")]
    [InlineData("o('bad')","param-type-mismatch")]
    [InlineData("o(1,2)","redundant-parameter")]
    public void Call(string call,string error)
    {
        var m=SemanticModel.Analyze(Callable+"local y="+call,analyzerConfig:new AnalyzerConfig());
        Assert.Equal("string",m.FindSymbol("y").Type.DisplayName);
        var errors=m.Diagnostics.Where(d=>d.Code is "missing-parameter" or "param-type-mismatch" or "redundant-parameter" or "call-non-callable").ToArray();
        if(error==null) Assert.Empty(errors);
        else Assert.Equal(error,Assert.Single(errors).Code);
    }

    [Fact]
    public void CallHelp()
    {
        var text=Callable+"o(";
        var help=new LanguageService(new Workspace()).SignatureHelpInText(text,text.Length);
        Assert.Equal("integer",Assert.Single(help.Parameters).Documentation);
    }

    [Theory]
    [InlineData("o.name","string")]
    [InlineData("o['name']","string")]
    [InlineData("o.id","integer")]
    [InlineData("o['id']","integer")]
    public void DynamicIndex(string access,string expected)
    {
        var src="local o=setmetatable({id=1},{__index=function(t,k) return 'fallback' end})\nlocal y="+access;
        Assert.Equal(expected,SemanticModel.Analyze(src).FindSymbol("y").Type.DisplayName);
    }

    [Theory]
    [InlineData("o.foo","boolean")]
    [InlineData("o[1]","unknown")]
    public void TypedIndex(string access,string expected)
    {
        var src="local mt={}\n---@param key string\n---@return boolean\nfunction mt:__index(key) return true end\nlocal o=setmetatable({},mt)\nlocal y="+access;
        Assert.Equal(expected,SemanticModel.Analyze(src).FindSymbol("y").Type.DisplayName);
    }

    const string Setter = "local mt={__index={inherited=1}}\n---@param key string\n---@param value integer\nfunction mt:__newindex(key,value) end\nlocal o=setmetatable({id=1},mt)\n";

    [Theory]
    [InlineData("o.age=18",0)]
    [InlineData("o.age='bad'",1)]
    [InlineData("o[1]=3",1)]
    [InlineData("o[1]='bad'",2)]
    [InlineData("o.id='ok'",0)]
    [InlineData("o['id']='ok'",0)]
    [InlineData("o.inherited='bad'",1)]
    [InlineData("o.a,o.b=1,'bad'",1)]
    [InlineData("---@diagnostic disable-next-line: param-type-mismatch\no.a='bad'",0)]
    public void NewIndex(string write,int count)
    {
        var config=new AnalyzerConfig { DisabledDiagnostics=new HashSet<string>{"inject-field"} };
        var model=SemanticModel.Analyze(Setter+write,analyzerConfig:config);
        Assert.Equal(count,model.Diagnostics.Count(d=>d.Code=="param-type-mismatch"));
    }

    [Theory]
    [InlineData("o.x","integer")]
    [InlineData("o.id","string")]
    [InlineData("getmetatable(o).tag","integer")]
    [InlineData("setmetatable(o,nil)\nlocal v=o.x","unknown")]
    [InlineData("setmetatable(o,nil)\nlocal v=getmetatable(o)","nil")]
    [InlineData("setmetatable(o,{__index={x='a'}})\nlocal v=o.x","string")]
    [InlineData("setmetatable(o,{__metatable='locked'})\nlocal v=getmetatable(o)","string")]
    public void Standalone(string suffix,string expected)
    {
        var src="local o={id='a'}\nlocal before=o.x\nsetmetatable(o,{tag=1,__index={x=1}})\n"+(suffix.StartsWith("setmetatable")?suffix:"local v="+suffix);
        var m=SemanticModel.Analyze(src);
        Assert.Equal("unknown",m.FindSymbol("before").Type.DisplayName);
        Assert.Equal(expected,m.FindSymbol("v").Type.DisplayName);
    }

    [Fact]
    public void Module()
    {
        var ws=new Workspace();
        ws.AddFile("/p/m.lua","return setmetatable({a=1},{__index={x='v'}})");
        ws.AddFile("/p/app.lua","local o=require('m')\nlocal y=o.x");
        ws.Analyze();
        Assert.Equal("string",ws.FindFile("/p/app.lua").Model.FindSymbol("y").Type.DisplayName);
    }
}
