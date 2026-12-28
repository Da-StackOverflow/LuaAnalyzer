using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class SequencePlannerTests
{
    [Theory]
    [InlineData(32,"for i = start_value, stop_value, step_value do\nend\n","for i = start_value,\n    stop_value, step_value do\nend\n")]
    [InlineData(34,"for k, v in iterator_one, iterator_two, fallback do\nend\n","for k, v in iterator_one,\n    iterator_two, fallback do\nend\n")]
    [InlineData(28,"target_name = first_item, second_item, third_item\n","target_name = first_item,\n    second_item, third_item\n")]
    [InlineData(27,"return first_item, second_item, third_item\n","return first_item,\n    second_item, third_item\n")]
    [InlineData(30,"local a, b = f(x, y), another_result\n","local a, b = f(x, y),\n    another_result\n")]
    [InlineData(100,"for a, b in f(x, y), g(z) do\nend\n","for a, b in f(x, y), g(z) do\nend\n")]
    [InlineData(24,"while alpha + beta + gamma do\nend\n","while alpha + beta\n    + gamma do\nend\n")]
    [InlineData(24,"repeat\n    f()\nuntil alpha + beta + gamma\n","repeat\n    f()\nuntil alpha\n    + beta + gamma\n")]
    [InlineData(120,"send(item -- keep\n, mode)\n","send(\n    item, -- keep\n    mode\n)\n")]
    [InlineData(120,"function emit(x -- key\n, y)\nend\n","function emit(\n    x, -- key\n    y\n)\nend\n")]
    [InlineData(120,"while ok do\n    work();\n    ; end\n","while ok do\n    work()\nend\n")]
    [InlineData(25,"-- fmt: off\nreturn first_item, second_item, third_item\n-- fmt: on\n","-- fmt: off\nreturn first_item, second_item, third_item\n-- fmt: on\n")]
    [InlineData(120,"return function ()\n    run()\nend, item, fallback\n","return function ()\n    run()\nend,\n    item,\n    fallback\n")]
    [InlineData(120,"send(x -- first\n, y -- second\n, z)\n","send(\n    x, -- first\n    y, -- second\n    z\n)\n")]
    [InlineData(120,"function emit(x -- first\n, y -- second\n, z)\nend\n","function emit(\n    x, -- first\n    y, -- second\n    z\n)\nend\n")]
    public void Layout(int limit,string source,string expected)
    {
        var layout=FormatterSettings.RustDefaults.Layout;
        var result=LuaFormatter.Format(source,maxLineWidth:limit,layout:layout);
        Assert.Equal(expected,result);
        Assert.Empty(LuaFormatter.Edits(result,maxLineWidth:limit,layout:layout));
    }
}
