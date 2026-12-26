using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class FlowAnalysisTests
{
    [Theory]
    [InlineData("tag==key", "integer")]
    [InlineData("key==tag", "integer")]
    [InlineData("key~=tag", "string")]
    [InlineData("type(tag)=='string'", "integer")]
    [InlineData("type(tag)=='number'", "string")]
    [InlineData("tag==42", "string")]
    [InlineData("'ok'==tag", "integer")]
    public void ReturnRowLiteralGuard(string condition, string expected)
    {
        var m = SemanticModel.Analyze("---@return_overload 'ok',integer\n---@return_overload 42,string\nlocal function f() end\n---@type 'ok'\nlocal key\nlocal tag,v=f() if not (" + condition + ") then return end local result=v");
        Assert.Equal(expected, m.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("if not ok then error(v) end", "integer")]
    [InlineData("if ok==false then return end", "integer")]
    [InlineData("if not ok then return end if true~=ok then return end", "integer")]
    [InlineData("if ok then return end", "nil")]
    public void ReturnRowRepeatedGuard(string guard, string expected)
    {
        var code = "---@return_overload true,integer...\n---@return_overload false,string\nlocal function f() end\nlocal ok,x,y,v=f()\n";
        var m = SemanticModel.Analyze(code + string.Concat(Enumerable.Repeat(guard + "\n", 180)) + "local result=v");
        Assert.Equal(expected, m.FindSymbol("result").Type.DisplayName);
    }

    private const string Wrapper = "---@generic T,R\n---@param f fun(...:T...):R...\n---@param ... T...\n---@return_overload true,R...\n---@return_overload false,string\nlocal function wrap(f,...) return true,f(...) end\n";

    [Theory]
    [InlineData(Wrapper + "---@return integer\nlocal function produce() return 1 end\nlocal a,b,c=wrap(wrap,produce)", "false,true;false,string,true;integer,nil,string")]
    [InlineData(Wrapper + "---@param n integer\n---@return integer,string,boolean\nlocal function produce(n) return n,tostring(n),n>0 end\nlocal a,b,c,d=wrap(produce,1)", "false,true;integer,string;nil,string;boolean,nil")]
    [InlineData("---@return_overload true,integer\n---@return_overload false\nlocal function f() end\nlocal a,b=f()", "false,true;integer,nil")]
    [InlineData("---@return_overload true,integer...\n---@return_overload false,string\nlocal function f() end\nlocal a,b,c,d,e=f()", "false,true;integer,string;integer,nil;integer,nil;integer,nil")]
    [InlineData("---@return boolean\n---@return integer|string\n---@return_overload true,integer\nlocal function f() end\nlocal a,b=f()", "boolean;integer,string")]
    [InlineData("---@return string...\n---@return_overload true,integer\nlocal function f() end\nlocal a,b,c=f()", "string,true;integer,string;nil,string")]
    [InlineData("---@return boolean\n---@return_overload true,integer\nlocal function f() end\nlocal a,b=f()", "boolean;integer,nil")]
    public void ReturnRowProjection(string code, string expected)
    {
        var slots = expected.Split(';');
        var m = SemanticModel.Analyze(code + string.Concat(slots.Select((_,i) => $"\nlocal read{i}={(char)('a'+i)}")));
        for (int i = 0; i < slots.Length; i++)
            Assert.Equal(slots[i].Split(','), m.FindSymbol($"read{i}").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("if not ok then return end", "integer,string")]
    [InlineData("if ok then return end", "integer,string")]
    [InlineData("if not ok then return end if other then return end", "string")]
    [InlineData("if ok then return end if not other then return end", "integer")]
    public void ReturnRowIsolation(string guards, string expected)
    {
        var m = SemanticModel.Analyze("---@return_overload true,integer\n---@return_overload false,string\nlocal function f() end\nlocal ok,x=f() local other,y=f() " + guards + " local result=y");
        Assert.Equal(expected.Split(','), m.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("check=yes", "check()", "integer")]
    [InlineData("check=yes", "not check()", "string")]
    [InlineData("if flag then check=yes end", "check()", "integer,string")]
    [InlineData("if flag then check=yes end", "not check()", "integer,string")]
    [InlineData("check=yes check=no", "check()", "string")]
    [InlineData("check=yes", "flag or check()", "integer")]
    [InlineData("check=yes", "flag and check()", "integer,string")]
    public void CallConditionRebind(string update, string condition, string expected)
    {
        var m = SemanticModel.Analyze("---@return false\nlocal function no() return false end\n---@return true\nlocal function yes() return true end\nlocal check=no " + update + " local x='before' if " + condition + " then x=1 end local result=x");
        Assert.Equal(expected.Split(','), m.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("false","check()","string")]
    [InlineData("true","not check()","string")]
    [InlineData("nil","(check())","string")]
    [InlineData("integer","not check()","string")]
    [InlineData("false|nil","check()","string")]
    [InlineData("boolean","check()","integer,string")]
    [InlineData("false","flag and check()","string")]
    [InlineData("true","not (flag or check())","string")]
    public void CallCondition(string returns,string test,string expected)
    {
        var model=SemanticModel.Analyze($"---@return {returns}\nlocal function check() end\nlocal value='before' if {test} then value=1 end local after=value");
        Assert.Equal(expected.Split(','),model.FindSymbol("after").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("if not ok then error(v) end","v","integer")]
    [InlineData("if ok then return end","v","string")]
    [InlineData("if false==ok then return end","extra","string")]
    [InlineData("if ok~=false then return end","extra","boolean")]
    [InlineData("ok=other if not ok then return end","v","integer,string")]
    [InlineData("v=false if not ok then return end","v","false")]
    [InlineData("if ok then return end","extra","boolean")]
    public void ReturnRows(string body,string slot,string expected)
    {
        var m=SemanticModel.Analyze("---@generic T,E\n---@param a T\n---@param b E\n---@return boolean,T|E,string|boolean\n---@return_overload true,T,string\n---@return_overload false,E,boolean\nlocal function pick(a,b) end\nlocal ok,v,extra=pick(1,'error') "+body+" local result="+slot);
        Assert.Equal(expected.Split(','),m.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("if flag then ok,v=pick('s',false) end if not ok then return end","integer,string")]
    [InlineData("if flag then ok,v=pick('s',false) end if ok then return end","false,string")]
    [InlineData("if flag then ok,v=true,false end if not ok then return end","false,integer")]
    [InlineData("if flag then v=false end if not ok then return end","false,integer")]
    [InlineData("local status=ok if not status then return end","integer")]
    [InlineData("local a,b=pick(1,'e') if not a then return end","integer,string")]
    [InlineData("local a,b=pick(1,'e') if not a then return end if ok then return end","string")]
    [InlineData("if flag then ok,v=pick('s',false) end ok=other if ok then return end","false,integer,string")]
    public void ReturnRowJoin(string body,string expected)
    {
        var m=SemanticModel.Analyze("---@generic T,E\n---@param a T\n---@param b E\n---@return_overload true,T\n---@return_overload false,E\nlocal function pick(a,b) end\nlocal ok,v=pick(1,'error') "+body+" local result=v");
        Assert.Equal(expected.Split(','),m.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("type(tag)=='number'","boolean")]
    [InlineData("'string'==type(tag)","integer")]
    [InlineData("'string'==kind","integer")]
    [InlineData("kind~='string'","boolean")]
    public void ReturnRowKind(string condition,string expected)
    {
        var m=SemanticModel.Analyze("---@return_overload integer,boolean\n---@return_overload string,integer\nlocal function pick() end\nlocal tag,v=pick() local kind=type(tag) if not ("+condition+") then return end local result=v");
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("ok","false,true")]
    [InlineData("a","integer,string")]
    [InlineData("b","nil,string")]
    [InlineData("c","boolean,nil")]
    public void ReturnRowPack(string slot,string expected)
    {
        var m=SemanticModel.Analyze("---@generic T,R\n---@param f fun(...:T...):R...\n---@param ... T...\n---@return_overload true,R...\n---@return_overload false,string\nlocal function wrap(f,...) return true,f(...) end\n---@return integer,string,boolean\nlocal function produce() end\nlocal ok,a,b,c=wrap(produce)\nlocal result="+slot);
        Assert.Equal(expected.Split(','),m.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }
    [Theory]
    [InlineData("if type(x)=='number' then return end", "string")]
    [InlineData("if type(x)~='number' then return end", "number")]
    [InlineData("if flag then x=1 else x=2 end", "integer")]
    [InlineData("if flag then x=1 else x='abc' end", "integer | string")]
    [InlineData("if flag then return else x='abc' end", "string")]
    [InlineData("if flag then x=1 elseif b then x=2 else x=3 end", "integer")]
    [InlineData("x=1; do local x='s' end", "integer")]
    [InlineData("x=1; local function f() x='abc' end", "integer")]
    [InlineData("x=1; while flag do x='s' end", "integer | string")]
    [InlineData("repeat x=1 until done", "integer")]
    public void AtRead(string body,string expected)
    {
        var m=SemanticModel.Analyze("---@type string | number\nlocal x=get()\n"+body+"\nlocal result=x");
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("if flag then x={} else x={} end",0)]
    [InlineData("if flag then x={} end",1)]
    [InlineData("if x==nil then x={} end",0)]
    [InlineData("if not x then error('missing') end",0)]
    [InlineData("if x then x=nil end",1)]
    public void NilAfterMerge(string body,int count)
    {
        var m=SemanticModel.Analyze("---@type table?\nlocal x=get()\n"+body+"\nreturn x.id",emmyrc:new Emmyrc());
        Assert.Equal(count,m.Diagnostics.Count(d=>d.Code=="need-check-nil"));
    }
}
