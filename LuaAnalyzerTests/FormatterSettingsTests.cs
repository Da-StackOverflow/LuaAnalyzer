using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class FormatterSettingsTests
{
    [Theory]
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
