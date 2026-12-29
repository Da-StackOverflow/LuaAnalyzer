using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class FormatterRangeContracts
{
    const string Inner="{ a = 1, aa = 2, aaa = 3, aaaa = 4, aaaaa = 5, aaaaaa = 6, aaaaaaa = 7, aaaaaaaaa = 8, aaaaaaaaaa = 9, aaaaaaaaaaa = 10 }";
    const string Nested="local function func1()\n    local a = { "+Inner+" }\n    local b\nend\n";
    const string Table="{ a = 1, aaaaaaaaa = 2, aaaaaaaaaa = 3, aaaaaaaaaaa = 4, aaaaaaaaaaaa = 5 }";
    const string Args="(\n    'vim.lsp.codelens.refresh({ bufnr = bufnr})',\n    'vim.lsp.codelens.enable(true, { bufnr = bufnr })',\n    '0.13.0'\n)";
    static SourceRange Find(string code,string part)=>new(code.IndexOf(part,StringComparison.Ordinal),part.Length);
    [Theory]
    [InlineData(Nested,"aa = 2",Inner,"aaaaaaaaaaa = 10")]
    [InlineData("local result = vim.deprecate"+Args+"\n","enable(true",Args,"'0.13.0'")]
    [InlineData("local function shellify(cmd, opts, env)\n    return cmd\nend\n","opts","(cmd, opts, env)","opts")]
    [InlineData("local value = "+Table+"\nlocal after = 1\n","aaaaaaaaaa = 3",Table,"aaaaaaaaaa = 3")]
    public void Fragment(string source,string query,string target,string retained)
    {
        var edit=LuaFormatter.FormatRange(source,Find(source,query));Assert.Equal(Find(source,target),edit.Range);
        Assert.StartsWith(target[..1],edit.Text);Assert.EndsWith(target[^1..],edit.Text);Assert.Contains(retained,edit.Text);Assert.DoesNotContain("local ",edit.Text);
        var result=TextEditUtil.ApplyIncrementalChange(source,edit.Range,edit.Text);Assert.StartsWith(source[..edit.Range.Start],result);Assert.EndsWith(source[edit.Range.End..],result);
    }
    [Fact] public void Chunk(){var range=Find(Nested,"aa = 2");Assert.Equal(LuaFormatter.FormatRange(Nested,range),LuaFormatter.FormatRange(Nested,range,chunk:LuaParser.Parse(Nested).Root));}
    [Fact] public void Whole(){var range=new SourceRange(0,Nested.Length);var edit=LuaFormatter.FormatRange(Nested,range);Assert.Equal(range,edit.Range);Assert.Contains("            aaaaaaaaaaa = 10",edit.Text);Assert.EndsWith("end\n",edit.Text);}
    [Fact] public void Indent(){var text="local function func1()\n  local value = "+Table+"\nend\n";var edit=LuaFormatter.FormatRange(text,Find(text,"local value"),maxLineWidth:40);var result=TextEditUtil.ApplyIncrementalChange(text,edit.Range,edit.Text);Assert.Contains("\n    local value = {\n",result);Assert.DoesNotContain("\n  local value = {\n",result);}
}
