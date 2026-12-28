using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using Tomlyn;
using Tomlyn.Model;
namespace LuaAnalyzer.Tests;
public class FormatterParityTests
{
    [Theory]
    [InlineData("Lua51")][InlineData("Lua52")][InlineData("Lua53")][InlineData("Lua54")][InlineData("Lua55")][InlineData("LuaJIT")][InlineData("LuaJIT3")]
    public void Syntax(string name)
    {
        var s=FormatterSettings.Parse($"syntax.level='{name}'");
        var workspace=new ParserConfig(LuaLanguageLevel.Lua54,enableEmmyLuaDoc:false,specialLike:new Dictionary<string,SpecialFunction>{{"loadmod",SpecialFunction.Require}});
        var p=s.ResolveParser(workspace);
        Assert.Equal(Enum.Parse<LuaLanguageLevel>(name,true),p.Level);
        Assert.False(p.EnableEmmyLuaDoc);
        Assert.Equal(SpecialFunction.Require,p.GetSpecialFunction("loadmod"));
        Assert.Equal(s,FormatterSettings.Parse(s.ToToml()));
    }
    [Theory]
    [InlineData("'Lua99'")][InlineData("55")][InlineData("'3'")][InlineData("false")]
    public void Invalid(string value)=>Assert.Throws<FormatException>(()=>FormatterSettings.Parse("syntax.level="+value));
    [Fact] public void UpstreamConfigInventory()
    {
        var expected=new Dictionary<string,string>{
            ["syntax"]="level",["indent"]="kind width",
            ["layout"]="max_line_width max_blank_lines table_expand call_args_expand func_params_expand prefer_call_args_layout_from_source prefer_table_layout_from_source prefer_chain_break_on_statement_tail prefer_binary_chain_operand_per_line",
            ["output"]="insert_final_newline preserve_statement_semicolon trailing_comma trailing_table_separator quote_style single_arg_call_parens simple_lambda_single_line end_of_line",
            ["spacing"]="space_before_call_paren space_before_func_paren space_before_lambda_func_paren space_inside_braces space_inside_parens space_inside_brackets space_around_math_operator space_around_concat_operator space_around_assign_operator",
            ["comments"]="align_line_comments align_in_statements align_in_table_fields align_in_call_args align_in_params align_across_standalone_comments align_same_kind_only space_after_comment_dash line_comment_min_spaces_before line_comment_min_column",
            ["emmy_doc"]="align_tag_columns align_declaration_tags align_reference_tags align_multiline_alias_descriptions space_between_tag_columns space_after_description_dash compact_type_or",
            ["align"]="continuous_assign_statement table_field"};
        var dump=FormatterSettings.RustDefaults.ToToml();
        var doc=Toml.Parse(dump).ToModel();
        Assert.Equal(8,doc.Count);
        foreach(var (section,names) in expected)
        {
            var table=Assert.IsType<TomlTable>(doc[section]);
            Assert.Equal(names.Split(' ').Order(),table.Keys.Where(k=>k!="reflow_multiline").Order());
            foreach(var key in names.Split(' '))
                Assert.Throws<FormatException>(()=>FormatterSettings.Parse(section+"."+key+"=[]"));
        }
        Assert.Equal(FormatterSettings.RustDefaults,FormatterSettings.Parse(dump));
    }
    [Fact] public void OverrideDefaults()
    {
        var config=FormatterSettings.Parse("indent.width=2\nspacing.space_inside_braces=false\ncomments.align_in_params=false\nsyntax.level='Lua51'",FormatterSettings.RustDefaults);
        Assert.Equal(2,config.Width); Assert.False(config.Layout.Spacing.Braces); Assert.True(config.Layout.Spacing.Lambda);
        Assert.False(config.Layout.Comments.Parameters); Assert.True(config.Layout.Comments.Tables);
        Assert.Equal(LuaLanguageLevel.Lua51,config.ResolveParser().Level);
        Assert.True(FormatterSettings.RustDefaults.Layout.Spacing.Braces);
    }
    [Fact] public void CliDefaults()
    {
        using var output=new StringWriter(); using var error=new StringWriter();
        Assert.Equal(0,FormatterCommand.Run(["--format","--rust-defaults","--dump-default-config"],TextReader.Null,output,error));
        Assert.Equal(FormatterSettings.RustDefaults,FormatterSettings.Parse(output.ToString()));
    }
    [Fact] public void OriginalTableReflow()
    {
        const string input="local t = {\n    a = 1,\n    b = 2,\n}\n";
        var layout=FormatterSettings.RustDefaults.Layout;
        var output=LuaFormatter.Format(input,layout:layout);
        Assert.Equal("local t = { a = 1, b = 2 }\n",output);
        Assert.Empty(LuaFormatter.Edits(output,layout:layout));
    }
    [Fact] public void PackedComparisonWins()
    {
        const string input="if get_value(namespace_alpha_beta) >= threshold_value and get_value(namespace_gamma_delta) >= threshold_value and remove_item(item_id_number, item_count) then\n    do_something()\nend\n";
        var layout=new LuaFormatter.Layout(PreferBinaryChainOperandPerLine:true);
        string expected=input.Replace("delta) >=","delta)\n        >=");
        Assert.Equal(expected,LuaFormatter.Format(input,maxLineWidth:100,layout:layout));
        Assert.Empty(LuaFormatter.Edits(expected,maxLineWidth:100,layout:layout));
    }
}
