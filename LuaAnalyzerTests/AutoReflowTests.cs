using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class AutoReflowTests
{
    [Theory]
    [InlineData("local result = first\n    + second\n    + third\n","local result = first + second + third\n")]
    [InlineData("local t = {\n    a = 1,\n    b = 2,\n}\n","local t = { a = 1, b = 2 }\n","spacing.space_inside_braces=true\noutput.trailing_table_separator='never'")]
    [InlineData("call(\nfoo,\nbar\n)","call(foo, bar)")]
    [InlineData("f(\r\na,\r\nb\r\n)\r\n","f(a, b)\r\n")]
    [InlineData("t={\nx={\n1,\n2\n},\ny=3\n}","t = {x = {1, 2}, y = 3}")]
    [InlineData("outer(\nf(\na,b\n),\n{\nx=1\n}\n)","outer(f(a, b), {x = 1})")]
    [InlineData("function f(\na,\nb,\n...\n)\nreturn a\nend","function f(a, b, ...)\n    return a\nend")]
    [InlineData("f(\na,\nfunction(x) return x end\n)","f(a, function(x) return x end)")]
    [InlineData("f(\n    function(x)\n        return x\n    end\n)","f(\n    function(x)\n        return x\n    end\n)")]
    [InlineData("f(\n    a, -- note\n    b\n)","f(\n    a, -- note\n    b\n)")]
    [InlineData("f(\n    a,\n\n    b\n)","f(\n    a,\n\n    b\n)")]
    [InlineData("f(\n    [[a\nb]]\n)","f(\n    [[a\nb]]\n)")]
    [InlineData("-- fmt: off\nf(\na,b\n)\n-- fmt: on","-- fmt: off\nf(\na,b\n)\n-- fmt: on")]
    [InlineData("f(\n    a,\n    b\n)","f(\n    a,\n    b\n)","layout.prefer_call_args_layout_from_source=true")]
    [InlineData("t = {\n    1,\n    2\n}","t = {\n    1,\n    2\n}","layout.prefer_table_layout_from_source=true")]
    [InlineData("f(\n    a,\n    b\n)","f(\n    a,\n    b\n)","layout.call_args_expand='always'")]
    [InlineData("f(\n    aaaa,\n    bbbb\n)","f(\n    aaaa,\n    bbbb\n)","",12)]
    [InlineData("f(\n    aaaa,\n    bbbb\n)","f(aaaa, bbbb)","",13)]
    [InlineData("local x = (a\n+ b) * c","local x = (a + b) * c")]
    public void Stable(string input,string expected,string options="",int limit=120)
    {
        var settings=FormatterSettings.Parse("layout.reflow_multiline=true\n"+options);
        Assert.Equal(settings,FormatterSettings.Parse(settings.ToToml()));
        Assert.Equal(expected,LuaFormatter.Format(input,maxLineWidth:limit,layout:settings.Layout));
        Assert.Empty(LuaFormatter.Edits(expected,maxLineWidth:limit,layout:settings.Layout));
    }
    [Theory]
    [InlineData("x=1\r\n", "\r\ny=2")]
    [InlineData("-- 😀\n", "\n-- 尾部")]
    public void SelectedNestedCallKeepsSurroundingText(string prefix,string suffix)
    {
        const string call="outer(inner(\n    a,\n    b\n))";
        var layout=new LuaFormatter.Layout { ReflowMultiline=true };
        var input=prefix+call+suffix;
        var range=new SourceRange(prefix.Length,call.Length);
        var edits=LuaFormatter.Edits(input,selection:range,layout:layout);
        Assert.All(edits,e=>Assert.True(e.Range.Start>=range.Start && e.Range.End<=range.End));
        Assert.Equal(prefix+"outer(inner(a, b))"+suffix,LuaFormatter.Format(input,selection:range,layout:layout));
    }

    [Fact] public void SelectedCall()
    {
        const string call="f(\n    a,\n    b\n)";
        Assert.Equal("x=1\nf(a, b)\ny=2",LuaFormatter.Format("x=1\n"+call+"\ny=2",selection:new SourceRange(4,call.Length),layout:new(){ReflowMultiline=true}));
    }
}
