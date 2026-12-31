using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class ChoiceWriteTests
{
    [Theory]
    [InlineData("/=", "x", "integer | number")]
    [InlineData("^=", "x", "integer | number")]
    [InlineData("+=", "y", "number")]
    [InlineData("//=", "y", "number")]
    [InlineData("+=", "x", "integer")]
    [InlineData("/=", "z", "false")]
    public void CompoundChoice(string op,string key,string expected)
    {
        var config=ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\""+op+"\"]}");
        var text="local t={x=1,y=2.5,z=false} local a=t local k if flag then k='x' else k='y' end a[k] "+op+" 2 local r=t."+key;
        Assert.Equal(expected,SemanticModel.Analyze(text,analyzerConfig:config).FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData("sink", "x", "integer", "number")]
    [InlineData("sink", "y", "integer", "number")]
    [InlineData("function(_,k,v) sink[k]=v end", "x", "integer", "number")]
    [InlineData("function(_,k,v) sink[k]=v end", "y", "integer", "number")]
    public void ProxyChoice(string setter,string key,string oldType,string newType)
    {
        var config=ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\"/=\"]}");
        var text="local sink={x=4,y=5} local t=setmetatable({}, {__index=sink,__newindex="+setter+"}) local k if flag then k='x' else k='y' end t[k] /= 2 local r=sink."+key;
        var result=SemanticModel.Analyze(text,analyzerConfig:config).FindSymbol("r").Type.DisplayName;
        Assert.Equal(new[]{oldType,newType},result.Split(" | ").Order());
    }

    [Theory]
    [InlineData("sink", "+= 2", "x", "true | integer")]
    [InlineData("sink", "+= 2", "y", "true | number")]
    [InlineData("function(_,k,v) sink[k]=v end", "+= 2", "x", "true | integer")]
    [InlineData("function(_,k,v) sink[k]=v end", "+= 2", "y", "true | number")]
    [InlineData("sink", "= 'a'", "y", "true | string")]
    [InlineData("function(_,k,v) sink[k]=v end", "= 'a'", "x", "true | string")]
    public void SeparateProxyStores(string setter,string operation,string key,string expected)
    {
        var config=ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\"+=\"]}");
        var text="local src={x=1,y=2.5} local sink={x=true,y=true} local t=setmetatable({}, {__index=src,__newindex="+setter+"}) local a=t local k if flag then k='x' else k='y' end a[k] "+operation+" local r=sink."+key;
        var result=SemanticModel.Analyze(text,analyzerConfig:config).FindSymbol("r").Type.DisplayName;
        Assert.Equal(expected.Split(" | ").Order(),result.Split(" | ").Order());
    }

    [Theory]
    [InlineData("p.x", "x", "integer")]
    [InlineData("p.y", "y", "number")]
    [InlineData("p[k]", "x", "integer | true")]
    [InlineData("p[k]", "y", "number | true")]
    public void GetterCompound(string lhs,string field,string expected)
    {
        var config=ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\"+=\"]}");
        var text="local sink={x=true,y=true} local p=setmetatable({}, {__index=function(_,k) if k=='x' then return 1 end return 2.5 end,__newindex=function(_,k,v) sink[k]=v end}) local k if flag then k='x' else k='y' end "+lhs+" += 2 local r=sink."+field;
        var result=SemanticModel.Analyze(text,analyzerConfig:config).FindSymbol("r").Type.DisplayName;
        Assert.Equal(expected.Split(" | ").Order(),result.Split(" | ").Order());
    }

    [Theory]
    [InlineData("/=", "number")]
    [InlineData("^=", "number")]
    [InlineData("+=", "integer")]
    public void CompoundSetter(string op,string expected)
    {
        var config=ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\""+op+"\"]}");
        var text="local sink={} local t=setmetatable({}, {__index={x=4},__newindex=function(_,key,v) sink[key]=v end}) t.x "+op+" 2 local r=sink.x";
        Assert.Equal(expected,SemanticModel.Analyze(text,analyzerConfig:config).FindSymbol("r").Type.DisplayName);
    }

    private const string Setup="local t={x=1,y='s',z=false} local k if flag then k='x' else k='y' end ";
    [Theory]
    [InlineData("t[k]=true", "t.x", "integer | true")]
    [InlineData("t[k]=true", "t.y", "string | true")]
    [InlineData("t[k]=true", "t.z", "false")]
    [InlineData("local a=t a[k]=nil", "t.x", "integer | nil")]
    [InlineData("local a={} a[k]=42", "a.x", "nil | integer")]
    [InlineData("rawset(t,k,true)", "t.x", "integer | true")]
    [InlineData("local j=k t[j]=true", "t.y", "string | true")]
    [InlineData("local function put(a,b) a[b]=true end put(t,k)", "t.x", "integer | true")]
    [InlineData("local function get(a,b) return a[b] end", "get(t,k)", "integer | string")]
    public void Write(string action,string expr,string expected)
        => Assert.Equal(expected,SemanticModel.Analyze(Setup+action+" local r="+expr).FindSymbol("r").Type.DisplayName);
}
