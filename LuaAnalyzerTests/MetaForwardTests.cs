using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class MetaForwardTests
{
    private const string Proxy = "local d={} local p=setmetatable({},{__newindex=d}) ";
    private const string Both = "local d={x=1} local p=setmetatable({},{__index=d,__newindex=d}) ";
    private const string Locked = "local d={} local p=setmetatable({},{__metatable=false,__newindex=d}) ";
    [Theory]
    [InlineData("local d={} local a={} local p=setmetatable(a,{__newindex=d}) a.x=42", "d.x", "integer")]
    [InlineData("local d={} local a={} local p=setmetatable(a,{__newindex=d}) rawset(p,'x',true)", "a.x", "true")]
    [InlineData("local d={} local a={} local p=setmetatable(a,{__newindex=d}) setmetatable(a,nil) p.x=42", "a.x", "integer")]
    [InlineData("local d={} local a={} local function install(t) setmetatable(t,{__newindex=d}) end install(a) a.x=42", "d.x", "integer")]
    [InlineData(Locked+"setmetatable(p,nil) p.x=42", "d.x", "integer")]
    [InlineData(Locked+"setmetatable(p,{}) p.x=true", "d.x", "true")]
    [InlineData(Proxy+"setmetatable(p,nil) p.x=42", "p.x", "integer")]
    [InlineData(Proxy+"local b={} setmetatable(p,{__newindex=b}) p.x=true", "b.x", "true")]
    [InlineData(Proxy+"local function write(t) t.x='s' end write(p)", "d.x", "string")]
    [InlineData(Both+"p.x='s'", "p.x", "string")]
    [InlineData(Both+"d.new=true", "p.new", "true")]
    [InlineData(Both+"rawset(p,'x',false) d.x='s'", "p.x", "false")]
    [InlineData(Both+"rawset(p,'x',false) d.x='s' p.x=nil", "p.x", "string")]
    [InlineData(Both+"p.x='s'", "rawget(p,'x')", "nil")]
    [InlineData(Both+"local q=setmetatable({},{__index=p}) d.x=true", "q.x", "true")]
    [InlineData(Proxy+"p.x=42", "d.x", "integer")]
    [InlineData(Proxy+"p.x=42", "rawget(p,'x')", "nil")]
    [InlineData(Proxy+"local q=p q.x='s'", "d.x", "string")]
    [InlineData(Proxy+"p[2]=true", "d[2]", "true")]
    [InlineData(Proxy+"rawset(p,'x',1) p.x='s'", "p.x", "string")]
    [InlineData(Proxy+"rawset(p,'x',1) p.x=nil p.x=42", "d.x", "integer")]
    [InlineData("local d={x=true} local p=setmetatable({x=1},{__newindex=d}) p.x='s'", "d.x", "true")]
    [InlineData("local d={} local m={__newindex=d} local p={} setmetatable(p,m) p.x=42", "d.x", "integer")]
    [InlineData(Proxy+"local q=setmetatable({},{__newindex=p}) q.x='s'", "d.x", "string")]
    [InlineData("local p={} local q={} setmetatable(p,{__newindex=q}) setmetatable(q,{__newindex=p}) p.x=1", "rawget(p,'x')", "nil")]
    public void Forward(string setup, string expr, string expected)
        => Assert.Equal(expected, SemanticModel.Analyze(setup+"\nlocal r="+expr).FindSymbol("r").Type.DisplayName);
}
