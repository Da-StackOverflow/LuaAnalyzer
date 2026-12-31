using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class MetaFunctionTests
{
    private const string Proxy = "local d={} local p=setmetatable({},{__newindex=function(t,k,v) d[k]=v end}) ";
    private const string Getter = "local p=setmetatable({},{__index=function(t,k) if k=='x' then return 42 end if k==2 then return true end return 's' end}) ";
    private const string Dynamic = "local a={x=1} local b={x='s'} local m={__index=a,__newindex=a} local p=setmetatable({},m) ";
    [Theory]
    [InlineData("return a", "local c=p+b c.x=true", "p.x", "true")]
    [InlineData("return b", "local c=p+b c.x=true", "b.x", "true")]
    [InlineData("return b", "local old=p p+=b p.x=true", "old.x", "integer")]
    [InlineData("return b", "p+=b p.x=true", "b.x", "true")]
    [InlineData("return {x='new'}", "local c=p+b", "c.x", "string")]
    [InlineData("return {x='new'}", "p+=b", "p.x", "string")]
    [InlineData("return {x=1}", "local c=p+b local d=p+b c.x=true", "d.x", "integer")]
    [InlineData("return function() return b.x end", "local c=p+b b.x=true", "c()", "true")]
    [InlineData("return function() return b.x end", "p+=b b.x=true", "p()", "true")]
    [InlineData("return a", "local c=b+p c.x=true", "b.x", "true")]
    public void OperatorIdentity(string body,string action,string read,string expected)
    {
        var config=ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\"+=\"]}");
        var text="local p=setmetatable({x=1},{__add=function(a,b) "+body+" end}) local b={x='s'} "+action+" local r="+read;
        Assert.Equal(expected,SemanticModel.Analyze(text,analyzerConfig:config).FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData("+","__add")][InlineData("-","__sub")][InlineData("*","__mul")]
    [InlineData("/","__div")][InlineData("//","__idiv")][InlineData("%","__mod")]
    [InlineData("^","__pow")][InlineData("..","__concat")][InlineData("&","__band")]
    [InlineData("|","__bor")][InlineData("~","__bxor")][InlineData("<<","__shl")][InlineData(">>","__shr")]
    public void NamedOperator(string op,string hook)
    {
        var text="local m={"+hook+"=function(a,b) return b end} local p=setmetatable({},m) local b={x=1} local v=p "+op+" b v.x=true local r=b.x";
        Assert.Equal("true",SemanticModel.Analyze(text).FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData("local c=p+b+b c.x=true", "b.x")]
    [InlineData("local c=(p+b) c.x=true", "b.x")]
    [InlineData("local box={v=p} box.v+=b box.v.x=true", "b.x")]
    [InlineData("local function f() return p+b end local c=f() c.x=true", "b.x")]
    [InlineData("local box={} box.v=p+b box.v.x=true", "b.x")]
    public void OperatorPropagation(string action,string read)
    {
        var config=ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\"+=\"]}");
        var text="local p=setmetatable({},{__add=function(a,b) return b end}) local b=setmetatable({x=1},{__add=function(a,b) return a end}) "+action+" local r="+read;
        Assert.Equal("true",SemanticModel.Analyze(text,analyzerConfig:config).FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData("-","__unm")][InlineData("#","__len")][InlineData("~","__bnot")]
    public void UnaryIdentity(string op,string hook)
    {
        var text="local p=setmetatable({x=1},{"+hook+"=function(a) return a end}) local c="+op+"p c.x=true local r=p.x";
        Assert.Equal("true",SemanticModel.Analyze(text).FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData("m.__add=function(a,b) return b end", "b.x", "true")]
    [InlineData("rawset(m,'__add',function(a,b) return b end)", "b.x", "true")]
    [InlineData("m.__add=nil", "p.x", "integer")]
    [InlineData("setmetatable(p,nil)", "p.x", "integer")]
    [InlineData("setmetatable(p,{__add=function(a,b) return b end})", "b.x", "true")]
    public void OperatorReplacement(string edit,string read,string expected)
    {
        var text="local m={__add=function(a,b) return a end} local p=setmetatable({x=1},m) local b={x=2} local old=p+b "+edit+" local c=p+b c.x=true local r="+read;
        Assert.Equal(expected,SemanticModel.Analyze(text).FindSymbol("r").Type.DisplayName);
    }

    private const string Keys = " local k if flag then k='x' else k='y' end ";
    [Theory]
    [InlineData(Getter, "p[k]", "integer | string")]
    [InlineData(Getter+"rawset(p,'x',false)", "p[k]", "false | string")]
    [InlineData(Getter, "rawget(p,k)", "nil")]
    [InlineData(Getter+"rawset(p,'x',false)", "rawget(p,k)", "false | nil")]
    [InlineData(Dynamic+"a.y=true", "p[k]", "integer | true")]
    [InlineData(Dynamic+"a.y=true", "rawget(p,k)", "nil")]
    [InlineData(Getter+"local q=p", "q[k]", "integer | string")]
    public void ChoiceGetter(string setup,string expr,string expected)
    {
        var actual=SemanticModel.Analyze(setup+Keys+"local r="+expr).FindSymbol("r").Type.DisplayName;
        Assert.Equal(expected.Split(" | ").Order(),actual.Split(" | ").Order());
    }

    [Theory]
    [InlineData(Dynamic+"rawset(m,'__index',b)", "p.x", "string")]
    [InlineData(Dynamic+"rawset(m,'__newindex',function(t,k,v) b[k]=v end) p.x=true", "b.x", "true")]
    [InlineData(Dynamic+"rawset(m,'__newindex',nil) p.x=true", "rawget(p,'x')", "true")]
    [InlineData(Dynamic+"local q=setmetatable({},m) local alias=m alias.__index=b", "q.x", "string")]
    [InlineData(Dynamic+"m.__index=b", "p.x", "string")]
    [InlineData(Dynamic+"m.__newindex=b p.x=true", "b.x", "true")]
    [InlineData(Dynamic+"m.__newindex=nil p.x=true", "rawget(p,'x')", "true")]
    [InlineData(Dynamic+"m.__index=function(t,k) return true end", "p.x", "true")]
    [InlineData(Dynamic+"m.__newindex=function(t,k,v) b[k]=v end p.x=true", "b.x", "true")]
    [InlineData(Getter, "p.x", "integer")]
    [InlineData(Getter, "p.other", "string")]
    [InlineData(Getter, "p[2]", "true")]
    [InlineData(Getter+"local k='x'", "p[k]", "integer")]
    [InlineData(Getter+"rawset(p,'x',false)", "p.x", "false")]
    [InlineData("local d={x=42} local p=setmetatable({},{__index=function(t,k) return d[k] end}) d.x=true", "p.x", "true")]
    [InlineData(Proxy+"p.x=42", "d.x", "integer")]
    [InlineData(Proxy+"p[3]='abc'", "d[3]", "string")]
    [InlineData(Proxy+"local k='x' p[k]=true", "d.x", "true")]
    [InlineData(Proxy+"local a={} p.x=a a.y=42", "d.x.y", "integer")]
    [InlineData(Proxy+"rawset(p,'x',1) p.x=true", "p.x", "true")]
    [InlineData("local p=setmetatable({},{__newindex=function(t,k,v) rawset(t,k,v) end}) p.x=42", "rawget(p,'x')", "integer")]
    [InlineData("local d={} local function put(t,k,v) d[k]=v end local mt={__newindex=put} local p=setmetatable({},mt) p.x=42", "d.x", "integer")]
    public void Hook(string setup, string expr, string expected)
        => Assert.Equal(expected, SemanticModel.Analyze(setup+"\nlocal r="+expr).FindSymbol("r").Type.DisplayName);
}
