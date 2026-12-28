using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class FormatterSettingsTests
{
    [Theory]
    [InlineData("output.trailing_comma='always'","x={1,2}","x = {1, 2,}")]
    [InlineData("output.trailing_comma='never'","x={1;2;}","x = {1; 2}")]
    [InlineData("output.trailing_comma='always'","x={}","x = {}")]
    [InlineData("output.trailing_comma='always'","x={{1}}","x = {{1,},}")]
    [InlineData("output.trailing_comma='never'\noutput.trailing_table_separator='multiline'\nlayout.table_expand='always'","local t={a=1,b=2}","local t = {\n    a = 1,\n    b = 2,\n}")]
    [InlineData("output.trailing_comma='multiline'","x={\n1 -- note\n}","x = {\n    1, -- note\n}")]
    [InlineData("output.single_arg_call_parens='always'","require 'module'","require('module')")]
    [InlineData("output.single_arg_call_parens='omit'","obj:f('x')","obj:f 'x'")]
    [InlineData("output.single_arg_call_parens='omit'","foo(1,2)","foo(1, 2)")]
    [InlineData("output.single_arg_call_parens='omit'","foo(x)","foo(x)")]
    [InlineData("output.single_arg_call_parens='always'\nspacing.space_inside_braces=true","foo {1,2}","foo({ 1, 2 })")]
    [InlineData("output.simple_lambda_single_line='always'\nspacing.space_before_lambda_func_paren=true","local f=function(x)\nreturn x+1\nend","local f = function (x) return x + 1 end")]
    [InlineData("output.simple_lambda_single_line='never'","local f=function() run() end","local f = function()\n    run()\nend")]
    [InlineData("output.preserve_statement_semicolon=false","a=1;\nb=2;","a = 1\nb = 2")]
    [InlineData("output.preserve_statement_semicolon=false","f();\n(g)()","f();\n(g)()")]
    [InlineData("align.continuous_assign_statement=true","a=1\nlong=2","a    = 1\nlong = 2")]
    [InlineData("align.table_field=true","t={\na=1,\nlong=2\n}","t = {\n    a    = 1,\n    long = 2\n}")]
    public void StructuralOutput(string options,string input,string expected)
    {
        var settings=FormatterSettings.Parse("output.end_of_line='lf'\n"+options);
        Assert.Equal(settings,FormatterSettings.Parse(settings.ToToml()));
        Assert.Equal(expected,LuaFormatter.Format(input,layout:settings.Layout));
        Assert.Empty(LuaFormatter.Edits(expected,layout:settings.Layout));
    }

    [Theory]
    [InlineData("output.trailing_comma='inherit'")]
    [InlineData("output.single_arg_call_parens='1'")]
    [InlineData("output.simple_lambda_single_line='omit'")]
    [InlineData("align.table_field=1")]
    [InlineData("[layout]\nmax_line_width=-1")]
    [InlineData("[layout]\nmax_blank_lines=0\nmax_blank_lines=1")]
    [InlineData("[indent]\nkind='other'")]
    [InlineData("[indent]\nwidth=0")]
    [InlineData("[layout]\ntable_expand='sometimes'")]
    [InlineData("[output]\nend_of_line='other'")]
    public void Reject(string text)=>Assert.Throws<FormatException>(()=>FormatterSettings.Parse(text));

    [Theory]
    [InlineData("lf","\n")]
    [InlineData("crlf","\r\n")]
    public void PreserveStringContents(string eol,string nl)
    {
        var s=FormatterSettings.Parse($"[indent]\nkind='tab'\n[layout]\nmax_line_width=10 # limit\nmax_blank_lines=0\n[output]\nend_of_line='{eol}'");
        var input="local x=[[first\nsecond]]\r\n\r\nf(aaaa,bbbb)\n";
        var expected=$"local x = [[first\nsecond]]{nl}f({nl}\taaaa,{nl}\tbbbb{nl}){nl}";
        Assert.Equal(expected,LuaFormatter.Format(input,width:s.Width,spaces:s.Spaces,maxLineWidth:s.MaxLineWidth,layout:s.Layout));
        Assert.Empty(LuaFormatter.Edits(expected,width:s.Width,spaces:s.Spaces,maxLineWidth:s.MaxLineWidth,layout:s.Layout));
    }
    [Theory]
    [InlineData("spacing.space_before_func_paren=true","function foo(a,b)\nreturn a\nend","function foo (a, b)\n    return a\nend")]
    [InlineData("spacing.space_before_call_paren=true","print(1)","print (1)")]
    [InlineData("spacing.space_before_lambda_func_paren=true","local f=function(a) return a end","local f = function (a) return a end")]
    [InlineData("spacing.space_inside_parens=true","local a=(1+2)","local a = ( 1 + 2 )")]
    [InlineData("spacing.space_inside_braces=true","local t={a=1}","local t = { a = 1 }")]
    [InlineData("spacing.space_inside_brackets=true","x=t[1]","x = t[ 1 ]")]
    [InlineData("spacing.space_around_math_operator=false","x=a - -b+c","x = a- -b+c")]
    [InlineData("spacing.space_around_concat_operator=false","x=a .. b","x = a..b")]
    [InlineData("spacing.space_around_assign_operator=false","x = a+b","x=a + b")]
    [InlineData("output.quote_style='double'","local s='hello'","local s = \"hello\"")]
    [InlineData("output.quote_style='single'","local s=\"it's fine\"","local s = \"it's fine\"")]
    [InlineData("output.quote_style='single'","local s=\"it\\'s fine\"","local s = 'it\\'s fine'")]
    [InlineData("output.quote_style='double'","x=[[a'b]]","x = [[a'b]]")]
    [InlineData("output.insert_final_newline=true\noutput.end_of_line='crlf'","x=1  ","x = 1\r\n")]
    [InlineData("output.insert_final_newline=false","x=1\n\n","x = 1")]
    [InlineData("comments.line_comment_min_spaces_before=3","x=1-- hi","x = 1   -- hi")]
    [InlineData("output.quote_style='single'", "x=\"a\\\\'b\"", "x = \"a\\\\'b\"")]
    [InlineData("output.quote_style='double'", "x='雪'-- 'text'", "x = \"雪\" -- 'text'")]
    [InlineData("output.quote_style='double'\noutput.insert_final_newline=true", "-- fmt: off\nx='raw'", "-- fmt: off\nx='raw'")]
    [InlineData("spacing.space_around_concat_operator=false", "x=1 .. y", "x = 1 ..y")]
    [InlineData("spacing.space_inside_parens=true\nspacing.space_inside_braces=true", "f({},g())", "f( {}, g() )")]
    [InlineData("spacing.space_before_call_paren=true", "function f(x) return g(x) end", "function f(x) return g (x) end")]
    [InlineData("output.insert_final_newline=true\noutput.end_of_line='lf'", "x=1\r\n\r\n  ", "x = 1\n")]
    public void ConfigOutput(string config,string source,string expected)
    {
        var settings=FormatterSettings.Parse(config);
        Assert.Equal(expected,LuaFormatter.Format(source,layout:settings.Layout));
        Assert.Empty(LuaFormatter.Edits(expected,layout:settings.Layout));
        Assert.Equal(settings,FormatterSettings.Parse(settings.ToToml()));
    }
    [Theory]
    [InlineData("yaml","indent:\n  width: 2\nspacing: {space_inside_braces: true}")]
    [InlineData("yml","indent: {width: 2}\nspacing:\n  space_inside_braces: true # test")]
    [InlineData("toml","indent={width=2}\nspacing={space_inside_braces=true}")]
    [InlineData("json","{\"indent\":{\"width\":2},\"spacing\":{\"space_inside_braces\":true}}")]
    public void ConfigFormats(string ext,string data)
    {
        var dir=Directory.CreateTempSubdirectory();
        var path=Path.Combine(dir.FullName,".luafmt."+ext);
        try {
            File.WriteAllText(path,data);
            var s=FormatterSettings.ForFile(Path.Combine(dir.FullName,"x.lua"));
            Assert.Equal(2,s.Width);
            Assert.Equal("x = { 1 }",LuaFormatter.Format("x={1}",layout:s.Layout));
        } finally {File.Delete(path);dir.Delete();}
    }
    [Fact] public void NearestConfigAndReload()
    {
        var root=Directory.CreateTempSubdirectory("fmt-config-");
        var sub=root.CreateSubdirectory("src");
        var parent=Path.Combine(root.FullName,".luafmt.toml");
        var visible=Path.Combine(sub.FullName,"luafmt.toml");
        var hidden=Path.Combine(sub.FullName,".luafmt.toml");
        var file=Path.Combine(sub.FullName,"test.lua");
        try
        {
            File.WriteAllText(parent,"[layout]\nmax_line_width=80");
            Assert.Equal(80,FormatterSettings.ForFile(file).MaxLineWidth);
            File.WriteAllText(visible,"[indent]\nwidth=2");
            Assert.Equal(2,FormatterSettings.ForFile(file).Width);
            File.WriteAllText(hidden,"[layout]\ncall_args_expand='always'");
            Assert.Equal(LuaFormatter.Expansion.Always,FormatterSettings.ForFile(file).Layout.CallArgsExpand);
            File.WriteAllText(hidden,"[layout]\nmax_blank_lines=5");
            Assert.Equal(5,FormatterSettings.ForFile(file).Layout.MaxBlankLines);
        }
        finally { File.Delete(parent); File.Delete(visible); File.Delete(hidden); sub.Delete(); root.Delete(); }
    }
}
