using System.Text.Json;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class UpstreamFormatterTests
{
    public record Sample(string Id,int Line,string Kind,string Input,string Expected,string Options);
    static readonly Sample[] Cases=JsonSerializer.Deserialize<Sample[]>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"FormatterUpstream.json")));
    private static bool IsShortFunction(Sample c)=>c.Id.StartsWith("statement_tests.test_short_function_",StringComparison.Ordinal);

    [Fact]
    public void LuaJitShortFunctions()
    {
        var rows=Cases.Where(IsShortFunction).ToArray();
        Assert.Equal(9,rows.Length);
        var settings=FormatterSettings.RustDefaults with { SyntaxLevel=LuaLanguageLevel.LuaJit };
        var parser=settings.ResolveParser();
        foreach(var row in rows)
        {
            Assert.False(LuaParser.Parse(row.Input,parser).HasSyntaxErrors,row.Id);
            var actual=LuaFormatter.Format(row.Input,parser,layout:settings.Layout);
            if(row.Kind=="NonEmpty") Assert.NotEmpty(actual);
            else Assert.Equal(row.Expected,actual);
            Assert.False(LuaParser.Parse(actual,parser).HasSyntaxErrors,row.Id);
            Assert.Empty(LuaFormatter.Edits(actual,parser,layout:settings.Layout));
        }
    }

    [Theory]
    [InlineData("chained_call_suffix_does_not_double_indent_multiline_args")]
    [InlineData("chained_index_after_multiline_call_does_not_double_indent_args")]
    [InlineData("chained_method_after_multiline_call_does_not_double_indent_args")]
    [InlineData("multiline_call_comparison_keeps_short_rhs_on_closing_line")]
    [InlineData("user_multiline_assert_comparison_keeps_eq_on_call_closing_line")]
    public void MultilineCallSuffix(string name)
    {
        var row=Assert.Single(Cases,c=>c.Id=="expression_tests.test_"+name);
        var s=FormatterSettings.Parse(row.Options,FormatterSettings.RustDefaults);
        var parser=s.ResolveParser();
        string Format(string input)=>LuaFormatter.Format(input,parser,s.Width,s.Spaces,null,s.MaxLineWidth,s.Layout);
        var actual=Format(row.Input);
        if(row.Kind=="Contains") Assert.Contains(row.Expected,actual);
        else Assert.Equal(row.Expected,actual);
        Assert.Equal(actual,Format(actual));
    }

    [Theory]
    [InlineData("table_expand_never")]
    [InlineData("quote_style_single_rewrites_when_value_has_no_target_quote")]
    [InlineData("simple_lambda_never_expands_non_return_closure")]
    [InlineData("max_blank_lines_applies_in_multiline_table_comments")]
    public void ConfigRegression(string name) => AssertExactAndStable("config_tests.test_"+name);

    private static void AssertExactAndStable(string id)
    {
        var row=Assert.Single(Cases,c=>c.Id==id);
        Assert.Equal("Exact",row.Kind);
        var s=FormatterSettings.Parse(row.Options,FormatterSettings.RustDefaults);
        var parser=s.ResolveParser();
        string Format(string input)=>LuaFormatter.Format(input,parser,s.Width,s.Spaces,null,s.MaxLineWidth,s.Layout);
        var actual=Format(row.Input);
        Assert.Equal(row.Expected,actual);
        Assert.Equal(actual,Format(actual));
    }

    [Theory]
    [InlineData("long_table_breaking")]
    [InlineData("binary_chain_operand_per_line_fixes_nested_call_breaking")]
    [InlineData("binary_chain_operand_per_line_disabled_keeps_legacy_behavior")]
    public void BreakingRegression(string name) => AssertExactAndStable("breaking_tests.test_"+name);

    [Theory]
    [InlineData("table_field_trailing_comment_alignment")]
    [InlineData("table_field_trailing_comment_alignment_with_multiline_trailing_comma")]
    [InlineData("table_field_comment_forces_expand")]
    [InlineData("empty_table_standalone_comment_is_preserved")]
    [InlineData("table_field_extra_space_after_equal_does_not_trigger_alignment")]
    [InlineData("table_field_without_alignment_signal_stays_unaligned")]
    public void TableCommentRegression(string name) => AssertExactAndStable("comment_tests.test_"+name);

    [Theory]
    [InlineData("index_expr_preserves_standalone_comment_inside_brackets")]
    [InlineData("paren_expr_preserves_standalone_comment_inside")]
    [InlineData("table_expr_preserves_inline_comment_after_open_brace")]
    public void DelimiterCommentRegression(string name) => AssertExactAndStable("expression_tests.test_"+name);

    [Fact] public void Inventory()
    {
        Assert.Equal(435,Cases.Select(c=>c.Id.Split('#')[0]).Distinct().Count());
        Assert.Equal(438,Cases.Select(c=>c.Id).Distinct().Count());
        Assert.Equal(403,Cases.Count(c=>c.Kind=="Exact"));
    }
    [Theory]
    [InlineData("breaking_tests",10)] [InlineData("comment_tests",123)] [InlineData("config_tests",45)]
    [InlineData("expression_tests",92)] [InlineData("misc_tests",36)] [InlineData("statement_tests",132)]
    public void Compare(string group,int count)
    {
        var rows=Cases.Where(c=>c.Id.StartsWith(group+".",StringComparison.Ordinal)).ToArray();
        Assert.Equal(count,rows.Length);
        var errors=new List<object>();
        foreach(var c in rows)
        {
            string actual=null,expected=c.Expected;
            try
            {
                var s=FormatterSettings.Parse(c.Options,FormatterSettings.RustDefaults);
                if(IsShortFunction(c)) s=s with { SyntaxLevel=LuaLanguageLevel.LuaJit };
                var l=s.Layout; var parser=s.ResolveParser();
                string Format(string input)=>LuaFormatter.Format(input,parser,s.Width,s.Spaces,null,s.MaxLineWidth,l);
                if(c.Kind=="Config")
                {
                    Assert.Equal(LuaLanguageLevel.Lua54,s.SyntaxLevel); Assert.True(s.Spaces); Assert.Equal(2,s.Width);
                    Assert.Equal(88,s.MaxLineWidth); Assert.Equal(LuaFormatter.Expansion.Always,l.TableExpand); Assert.True(l.PreferCallArgsLayoutFromSource);
                    Assert.Equal("single",l.QuoteStyle); Assert.Equal(LuaFormatter.Separator.Multiline,l.TableSeparator);
                    Assert.Equal(LuaFormatter.CallStyle.Always,l.CallParens); Assert.Equal(LuaFormatter.LambdaStyle.Always,l.SimpleLambda);
                    Assert.True(l.Spacing.Call); Assert.False(l.Comments.Align); Assert.False(l.Comments.Space); Assert.False(l.Docs.Aliases);
                    Assert.False(l.Docs.Spaced); Assert.False(l.Comments.DescriptionSpace); Assert.True(l.Docs.Compact); Assert.False(l.AlignFields); continue;
                }
                if(c.Kind=="Diff")
                {
                    var diff=s.SettingsDifferingFromDefault();
                    if(c.Options=="") Assert.Empty(diff);
                    else { Assert.Equal(3,diff.Count); Assert.Equal("88",diff["layout.max_line_width"]); Assert.Equal("Single",diff["output.quote_style"]); Assert.Equal("true",diff["comments.align_in_statements"]); }
                    continue;
                }
                actual=Format(c.Input);
                switch(c.Kind)
                {
                    case "NonEmpty": Assert.NotEmpty(actual); continue;
                    case "Contains": Assert.Contains(expected,actual); continue;
                    case "Stable": expected=actual; actual=Format(actual); break;
                    case "Repeat": expected=actual; actual=Format(c.Input); break;
                    case "Exact": break;
                    default: throw new InvalidDataException(c.Kind);
                }
                if(actual!=expected) errors.Add(new {c.Id,c.Line,c.Kind,expected,actual});
            }
            catch(Exception ex) { errors.Add(new {c.Id,c.Line,c.Kind,error=ex.Message}); }
        }
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,group+".diff.json"),JsonSerializer.Serialize(errors,new JsonSerializerOptions{WriteIndented=true}));
        Assert.True(errors.Count==0,$"{group}: {rows.Length-errors.Count}/{rows.Length} matched; {errors.Count} differences. First: {JsonSerializer.Serialize(errors.FirstOrDefault())}");
    }
}
