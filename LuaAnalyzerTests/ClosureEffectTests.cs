using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class ClosureEffectTests
{
    [Theory]
    [InlineData("local function f(t) local p=table.pack(1) t.items=p end f(a) f(b) a.items[1]='s'", "b.items[1]", "integer")]
    [InlineData("local function f() a.base='s' end local before=a.base f()", "before", "integer")]
    [InlineData("local function f() a.base='s' end local before=a.base f()", "a.base", "string")]
    [InlineData("local function f() a.x=42 end local old=a a={} f()", "rawget(old,'x')", "nil")]
    [InlineData("local function f() a.x=42 end local old=a a={} f()", "a.x", "integer")]
    [InlineData("local p={} local function init() p.name='Tom' end init()", "p.name", "string")]
    [InlineData("local p={} local function init(t) t.score=100 end init(p)", "p.score", "integer")]
    [InlineData("local function init() local a={} a.x=42 end init()", "rawget(a,'x')", "nil")]
    [InlineData("local function init(t) t.x=42 end init=function(t) end init(a)", "rawget(a,'x')", "nil")]
    [InlineData("local function init(t) t.x=42 end local result=init(a)", "a.x", "integer")]
    [InlineData("local function init(t) t.base=nil end init(a)", "rawget(a,'base')", "nil")]
    [InlineData("local function init(t) t.x=42 end a.child={} init(a.child)", "a.child.x", "integer")]
    [InlineData("local function init() a.x=42 end", "rawget(a,'x')", "nil")]
    [InlineData("local function init() a.x=42 end init()", "a.x", "integer")]
    [InlineData("local function set(t) t.x=42 end set(a)", "a.x", "integer")]
    [InlineData("local function set(t,v) t.x=v end set(a,1) set(a,'s')", "a.x", "string")]
    [InlineData("local function set(t,v) t.x=v end set(a,1) set(b,'s')", "a.x", "integer")]
    [InlineData("local function set(t,v) t.x=v end set(a,1) set(b,'s')", "b.x", "string")]
    [InlineData("local function set(t) local p=t p.x=42 end set(a)", "a.x", "integer")]
    [InlineData("local function set(t) t={} t.x=42 end set(a)", "rawget(a,'x')", "nil")]
    [InlineData("local function set(t) t.x=42 end if flag then set(a) end", "a.x", "nil | integer")]
    [InlineData("local function set(t) if flag then return end t.x=42 end set(a)", "a.x", "nil | integer")]
    [InlineData("local function set(t) t.x=42 return end set(a)", "a.x", "integer")]
    [InlineData("local function set(t) t.x=42 end local function wrap(p) set(p) end wrap(a)", "a.x", "integer")]
    [InlineData("local function set(t) t.x=42 if again then set(t) end end set(a)", "a.x", "integer")]
    [InlineData("local function set(t,k,v) t[k]=v end set(a,'x',42)", "a.x", "integer")]
    [InlineData("local function set(t) rawset(t,'x',42) end set(a)", "a.x", "integer")]
    [InlineData("local function set(t) t.child={} end set(a) set(b) a.child.x=42", "rawget(b.child,'x')", "nil")]
    [InlineData("local function set(t) t.child={} end set(a) a.child.x=42", "a.child.x", "integer")]
    [InlineData("local set=function(t) t.x=42 end set(a)", "a.x", "integer")]
    [InlineData("local function set(t) t.x=42 end local c=a set(c)", "a.x", "integer")]
    public void Effects(string steps, string expr, string expected)
    {
        var model = SemanticModel.Analyze("local a={base=1} local b={base=2}\n" + steps + "\nlocal result=" + expr);
        Assert.Equal(expected, model.FindSymbol("result").Type.DisplayName);
    }
}
