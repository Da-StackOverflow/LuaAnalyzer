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
        var settings=FormatterSettings.RustDefaults with { SyntaxLevel=LuaLanguageLevel.LuaJIT };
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
                if(IsShortFunction(c)) s=s with { SyntaxLevel=LuaLanguageLevel.LuaJIT };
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
