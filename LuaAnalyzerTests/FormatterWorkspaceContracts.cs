using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class FormatterWorkspaceContracts
{
    [Fact] public void Discovery()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            string FileAt(string name,string text="local a=1\n") {var path=Path.GetFullPath(Path.Combine(root.FullName,name));Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllText(path,text);return path;}
            string a=FileAt("a.lua"),b=FileAt("nested/b.luau");FileAt("nested/c.txt");FileAt("target/skip.lua");
            Assert.Equal(new[]{a,b},FormatterFiles.Discover([root.FullName]));
            FileAt(".luafmtignore","gen/**\nignore.lua\na.lua\n");FileAt("gen/generated.lua");FileAt("ignore.lua");var keep=FileAt("keep.lua");
            Assert.Equal(keep,Assert.Single(FormatterFiles.Discover([root.FullName],["**/*.lua"])));
            var config=FileAt(".luafmt.toml","[layout]\nmax_line_width = 88\n");var settings=FormatterSettings.ForFile(b);Assert.Equal(config,settings.SourcePath);Assert.Equal(88,settings.MaxLineWidth);
            var local=FileAt("nested/.luafmt.toml","[layout]\nmax_line_width = 12\n");var check=FormatterCommand.CheckText("call(alpha, beta, gamma)\n",b);Assert.Equal(local,check.ConfigPath);Assert.True(check.Changed);Assert.NotEmpty(check.ChangedLineRanges);Assert.Contains("\n",check.Formatted.Trim());
        }
        finally{root.Delete(true);}
    }
    [Fact] public void MissingSource()=>Assert.Equal(FormatterSettings.ForFile(Path.Combine(Environment.CurrentDirectory,"stdin.lua")).SourcePath,FormatterSettings.ForFile(null).SourcePath);
    [Fact] public void Changes()
    {
        var result=FormatterCommand.CheckText("local x=1\n",settings:FormatterSettings.RustDefaults);Assert.True(result.Changed);Assert.Null(result.SyntaxError);Assert.Equal("local x = 1\n",result.Formatted);
        Assert.Equal(new FormatterCommand.LineChange(1,1),Assert.Single(result.ChangedLineRanges));
        Assert.Equal(new FormatterCommand.LineChange(1,3),Assert.Single(FormatterCommand.ChangedLines("local a=1\nlocal b=2\nprint(a+b)\n","local a = 1\nlocal b = 2\nprint(a + b)\n")));
    }
    [Theory][InlineData("local x = )\nprint(1)\n",1)][InlineData("local a = 1\nlocal b = ()\n",2)]
    public void Error(string source,int line)
    {
        var result=FormatterCommand.CheckText(source,settings:FormatterSettings.RustDefaults);Assert.False(result.Changed);Assert.Equal(source,result.Formatted);Assert.Empty(result.ChangedLineRanges);Assert.Equal(line,result.SyntaxError.Line);Assert.NotEmpty(result.SyntaxError.Message);
    }
    [Theory]
    [InlineData("local x=1\n","local x = 1\n")][InlineData("foo(a)\n","foo (a)\n")][InlineData("local x = (a)\n","local x = ( a )\n")][InlineData("local x = a+b\n","local x = a+b\n")]
    [InlineData("--hello\n","-- hello\n")][InlineData("-- [[ not a long comment ]]\n","-- [[ not a long comment ]]\n")][InlineData("---@param x string\n","---@param x string\n")]
    public void Spacing(string text,string expected)=>Assert.Equal(expected,LuaFormatter.Format(text,layout:FormatterSettings.RustDefaults.Layout with {Spacing=new(Call:text.StartsWith("foo"),Parens:text.Contains("(a)") && text.StartsWith("local"),Math:!text.Contains("a+b"))}));
    [Theory][InlineData("f(a,b)",120,"f(a, b)")][InlineData("f(very_long_arg1,very_long_arg2)",20,"f(\n    very_long_arg1,\n    very_long_arg2\n)")]
    [InlineData("if true then\nprint(1)\nend",120,"if true then\n    print(1)\nend")][InlineData("line1()\nline2()",120,"line1()\nline2()")][InlineData("-- hello world",120,"-- hello world")]
    public void Print(string source,int width,string expected)=>Assert.Equal(expected,LuaFormatter.Format(source,maxLineWidth:width,layout:new(){Newline="\n"}));
    [Fact] public void Sequence()=>Assert.Equal("local t = {\n    1,\n\n    2\n}",LuaFormatter.Format("local t = {\n1,\n\n\n\n2\n}"));
}
