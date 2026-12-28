using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class CommentLayoutTests
{
    [Theory]
    [InlineData("comments.align_in_statements=true\ncomments.line_comment_min_column=16","local a = 1 -- x\nlocal bb = 2 -- y","local a = 1     -- x\nlocal bb = 2    -- y")]
    [InlineData("comments.align_in_table_fields=true","t={\na=1, -- x\nlong=2 -- y\n}","t = {\n    a = 1,   -- x\n    long = 2 -- y\n}")]
    [InlineData("comments.align_in_call_args=true","foo(\n    a,  -- first\n    long_name -- second\n)","foo(\n    a,        -- first\n    long_name -- second\n)")]
    [InlineData("comments.align_in_call_args=true","foo(\n    a, -- first\n    long_name -- second\n)","foo(\n    a, -- first\n    long_name -- second\n)")]
    [InlineData("comments.align_in_params=true","function f(\na,  -- x\nlong -- y\n)\nend","function f(\n    a,   -- x\n    long -- y\n)\nend")]
    [InlineData("comments.align_in_params=false","function f(\na,  -- x\nlong -- y\n)\nend","function f(\n    a, -- x\n    long -- y\n)\nend")]
    [InlineData("comments.align_in_statements=true\ncomments.align_line_comments=false","a=1 -- x\nlong=2 -- y","a = 1 -- x\nlong = 2 -- y")]
    [InlineData("comments.align_in_statements=true\ncomments.align_same_kind_only=true","a=1 -- x\nlocal long=2 -- y","a = 1 -- x\nlocal long = 2 -- y")]
    [InlineData("comments.align_in_statements=true\ncomments.align_across_standalone_comments=true","a=1 -- x\n-- divider\nlong=2 -- y","a = 1    -- x\n-- divider\nlong = 2 -- y")]
    [InlineData("comments.align_in_statements=true\ncomments.align_across_standalone_comments=true\nalign.continuous_assign_statement=true","local a=1 -- x\n-- divider\nlocal long_name=2 -- y","local a         = 1 -- x\n-- divider\nlocal long_name = 2 -- y")]
    [InlineData("comments.align_in_statements=true\ncomments.align_across_standalone_comments=true","a=1 -- x\n\nlong=2 -- y","a = 1 -- x\n\nlong = 2 -- y")]
    [InlineData("comments.space_after_comment_dash=true","--hello\nx='--raw'--中文","-- hello\nx = '--raw' -- 中文")]
    [InlineData("comments.space_after_comment_dash=false","-- hello\n-- [[keep]]","--hello\n-- [[keep]]")]
    [InlineData("emmy_doc.space_after_description_dash=true","---hello\n---@param x integer\n---| 'a'","--- hello\n---@param x integer\n---| 'a'")]
    [InlineData("comments.space_after_comment_dash=true","-- fmt: off\nx=1--raw\n-- fmt: on\n--ok","-- fmt: off\nx=1--raw\n-- fmt: on\n-- ok")]
    public void Render(string config,string input,string expected)
    {
        var settings=FormatterSettings.Parse(config);
        Assert.Equal(settings,FormatterSettings.Parse(settings.ToToml()));
        Assert.Equal(expected,LuaFormatter.Format(input,layout:settings.Layout));
        Assert.Empty(LuaFormatter.Edits(expected,layout:settings.Layout));
    }
    [Fact]
    public void SelectedComment()
    {
        var layout=FormatterSettings.Parse("comments.space_after_comment_dash=true").Layout;
        Assert.Equal("--a\n-- b\n--c",LuaFormatter.Format("--a\n--b\n--c",selection:new SourceRange(4,3),layout:layout));
    }
    [Theory]
    [InlineData("comments.line_comment_min_column=-1")]
    [InlineData("comments.align_in_params=1")]
    [InlineData("emmy_doc.space_after_description_dash='yes'")]
    public void Invalid(string config)=>Assert.Throws<FormatException>(()=>FormatterSettings.Parse(config));
}
