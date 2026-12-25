using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class FormatterTests
{
    [Theory]
    [InlineData("local x=1+2", "local x = 1 + 2")]
    [InlineData("local t={a=1,b=2}", "local t = {a = 1, b = 2}")]
    [InlineData("if x then\ny=1\nelse\ny=2\nend", "if x then\n    y = 1\nelse\n    y = 2\nend")]
    [InlineData("local function f(a,b)\nreturn -a+b\nend", "local function f(a, b)\n    return -a + b\nend")]
    [InlineData("local x=a- -b", "local x = a - -b")]
    [InlineData("local s=[[a=1\n  b=2]]", "local s = [[a=1\n  b=2]]")]
    [InlineData("---@type string\r\nlocal s='x=y'-- note\r\n", "---@type string\r\nlocal s = 'x=y' -- note\r\n")]
    [InlineData("repeat\na=a+1\nuntil a>1", "repeat\n    a = a + 1\nuntil a > 1")]
    [InlineData("obj : run ( a [ 1 ] )", "obj:run(a[1])")]
    [InlineData("local t={\nx=1,\ny=2\n}","local t = {\n    x = 1,\n    y = 2\n}")]
    [InlineData("a=1\n-- fmt: off\nx=  2  \n-- fmt: on\nb=3","a = 1\n-- fmt: off\nx=  2  \n-- fmt: on\nb = 3")]
    [InlineData("--fmt:off\r\na=1  ","--fmt:off\r\na=1  ")]
    [InlineData("-- fmt: off reason\nif x then\na=1\nend\n--fmt:on\nb=2","-- fmt: off reason\nif x then\na=1\nend\n--fmt:on\nb = 2")]
    [InlineData("--- fmt: off\na=1","--- fmt: off\na = 1")]
    [InlineData("-- fmt: office\na=1","-- fmt: office\na = 1")]
    [InlineData("local s='-- fmt: off'\na=1","local s = '-- fmt: off'\na = 1")]
    [InlineData("if x then\n    -- fmt: off\na=1\nend\nb=2","if x then\n    -- fmt: off\na=1\nend\nb = 2")]
    public void Stable(string input,string expected)
    {
        Assert.Equal(expected,LuaFormatter.Format(input));
        Assert.Empty(LuaFormatter.Edits(expected));
    }
    [Theory]
    [InlineData(80,"local result = very_long_variable_name_aaa + another_long_variable_name_bbb + yet_another_variable_name_ccc + final_variable_name_ddd\n","local result = very_long_variable_name_aaa + another_long_variable_name_bbb\n    + yet_another_variable_name_ccc + final_variable_name_ddd\n")]
    [InlineData(60,"some_function(very_long_argument_one, very_long_argument_two, very_long_argument_three, very_long_argument_four)\n","some_function(\n    very_long_argument_one, very_long_argument_two,\n    very_long_argument_three, very_long_argument_four\n)\n")]
    [InlineData(60,"local t = { first_key = 1, second_key = 2, third_key = 3, fourth_key = 4, fifth_key = 5 }\n","local t = {\n    first_key = 1,\n    second_key = 2,\n    third_key = 3,\n    fourth_key = 4,\n    fifth_key = 5\n}\n")]
    [InlineData(12,"f(aaaa,bbbb,cccc)\r\n","f(\r\n    aaaa,\r\n    bbbb,\r\n    cccc\r\n)\r\n")]
    [InlineData(0,"f(aaaa,bbbb,cccc)\n","f(aaaa, bbbb, cccc)\n")]
    [InlineData(12,"-- fmt: off\nf(aaaa,bbbb,cccc)\n-- fmt: on\n","-- fmt: off\nf(aaaa,bbbb,cccc)\n-- fmt: on\n")]
    [InlineData(18,"local t={x=1,y={a=2,b=3}}\n","local t = {\n    x = 1,\n    y = {\n        a = 2,\n        b = 3\n    }\n}\n")]
    public void Wrap(int width,string input,string expected)
    {
        Assert.Equal(expected,LuaFormatter.Format(input,maxLineWidth:width));
        Assert.Empty(LuaFormatter.Edits(expected,maxLineWidth:width));
    }
    [Theory]
    [InlineData("local t={a=1,b=2}\n","local t = {\n    a = 1,\n    b = 2\n}\n")]
    [InlineData("f(a,b)\n","f(\n    a,\n    b\n)\n")]
    [InlineData("local function f(a,b)\nend\n","local function f(\n    a,\n    b\n)\nend\n")]
    [InlineData("a=1\n \n\n\nb=2\n","a = 1\nb = 2\n")]
    [InlineData("-- fmt: off\na=1\n\n\nb=2\n-- fmt: on\n","-- fmt: off\na=1\n\n\nb=2\n-- fmt: on\n")]
    public void Expand(string source,string expected)
    {
        const LuaFormatter.Expansion always=LuaFormatter.Expansion.Always;
        var layout=new LuaFormatter.Layout(0,false,always,always,always);
        Assert.Equal(expected,LuaFormatter.Format(source,layout:layout));
        Assert.Empty(LuaFormatter.Edits(expected,layout:layout));
    }
    [Theory]
    [InlineData("and")][InlineData("or")]
    public void BooleanChain(string op)
    {
        var input=$"if first_call(x) {op} second_call(x) {op} third_call(x) then\nwork()\nend\n";
        var expected=$"if first_call(x)\n    {op} second_call(x)\n    {op} third_call(x) then\n    work()\nend\n";
        var layout=new LuaFormatter.Layout(PreferBinaryChainOperandPerLine:true);
        Assert.Equal(expected,LuaFormatter.Format(input,maxLineWidth:30,layout:layout));
        Assert.Empty(LuaFormatter.Edits(expected,maxLineWidth:30,layout:layout));
    }
    [Fact] public void NeverExpand()=>Assert.Equal("f(aaaa, bbbb)\n",LuaFormatter.Format("f(aaaa,bbbb)\n",maxLineWidth:8,layout:new(CallArgsExpand:LuaFormatter.Expansion.Never)));
    [Fact] public void PartialSelectionDoesNotWrapOutside()
    {
        var text="f(aaaa, bbbb)\nf(aaaa, bbbb)\n";
        Assert.Equal("f(aaaa, bbbb)\nf(\n    aaaa,\n    bbbb\n)\n",LuaFormatter.Format(text,selection:new SourceRange(14,14),maxLineWidth:10));
    }
    [Fact]
    public void RangeUsesOuterDepth()
    {
        var input="if x then\na=1\nb=2\nend";
        Assert.Equal("if x then\n\ta = 1\nb=2\nend",LuaFormatter.Format(input,spaces:false,selection:new SourceRange(10,4)));
    }
}
