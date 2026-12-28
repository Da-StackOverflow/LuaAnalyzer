using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class AdvancedLayoutTests
{
    const string Chain="prefer_chain_break_on_statement_tail";
    const string Calls="prefer_call_args_layout_from_source";
    const string Tables="prefer_table_layout_from_source";
    [Theory]
    [InlineData(Chain,"Builder:new():add(1):build()","Builder:new()\n    :add(1)\n    :build()")]
    [InlineData(Chain,"return prefix, Builder:new():add(x):add(y)","return prefix, Builder:new()\n        :add(x)\n        :add(y)")]
    [InlineData(Chain,"local spec = {\nDEFAULT = vim.api.nvim_get_runtime_file(\"lua\", true):filter(match.lua):head()\n}","local spec = {\n    DEFAULT = vim.api.nvim_get_runtime_file(\"lua\", true)\n        :filter(match.lua)\n        :head()\n}")]
    [InlineData(Chain,"vim.api.fn(x)","vim.api.fn(x)")]
    [InlineData(Chain,"return f():a():b(), z","return f():a():b(), z")]
    [InlineData(Chain,"outer(inner():a():b())","outer(inner():a():b())")]
    [InlineData(Chain,"-- fmt: off\nf():a():b()\n-- fmt: on\ng():c():d()","-- fmt: off\nf():a():b()\n-- fmt: on\ng()\n    :c()\n    :d()")]
    [InlineData(Calls,"call(a,\nb, c)","call(\n    a,\n    b,\n    c\n)")]
    [InlineData(Calls,"call(a, -- note\nb)","call(\n    a, -- note\n    b\n)")]
    [InlineData(Calls,"call(f(a,b),\nfunction(x,y) return x+y end)","call(\n    f(a, b),\n    function(x, y) return x + y end\n)")]
    [InlineData(Tables,"t={a=1,\nb={2,3}}","t = {\n    a = 1,\n    b = {2, 3}\n}")]
    [InlineData(Tables,"t={1,\r\n2,3,}","t = {\r\n    1,\r\n    2,\r\n    3,\r\n}")]
    [InlineData(Tables,"t={a={1,\n2},b=3}","t = {\n    a = {\n        1,\n        2\n    },\n    b = 3\n}")]
    [InlineData(Tables,"f(a,\nb)","f(a,\n    b)")]
    [InlineData(Calls,"f(a,b)","f(a, b)")]
    public void Render(string option,string input,string expected)
    {
        var settings=FormatterSettings.Parse("layout."+option+"=true");
        Assert.Equal(settings,FormatterSettings.Parse(settings.ToToml()));
        var layout=settings.Layout with {Newline=input.Contains("\r\n") ? "\r\n" : "\n"};
        Assert.Equal(expected,LuaFormatter.Format(input,layout:layout));
        Assert.Empty(LuaFormatter.Edits(expected,layout:layout));
    }
    [Fact] public void Range()
    {
        var layout=new LuaFormatter.Layout {PreferChainBreakOnStatementTail=true};
        Assert.Equal("a():b():c()\nf()\n    :a()\n    :b()",LuaFormatter.Format("a():b():c()\nf():a():b()",selection:new SourceRange(12,11),layout:layout));
    }
    [Fact] public void DisabledByDefault()=>Assert.Empty(LuaFormatter.Edits("Builder:new():add(x):build()"));
}
