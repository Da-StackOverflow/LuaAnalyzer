using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class MetaFunctionTests
{
    private const string Proxy = "local d={} local p=setmetatable({},{__newindex=function(t,k,v) d[k]=v end}) ";
    private const string Getter = "local p=setmetatable({},{__index=function(t,k) if k=='x' then return 42 end if k==2 then return true end return 's' end}) ";
    private const string Dynamic = "local a={x=1} local b={x='s'} local m={__index=a,__newindex=a} local p=setmetatable({},m) ";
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
