using LuaAnalyzer.Analysis;
using System.Text.Json;
namespace LuaAnalyzer.Tests;
public class FormatterCommandTests
{
    private static (int Code,string Text,string Error) Run(string input,params string[] args)
    {
        using var output=new StringWriter(); using var error=new StringWriter();
        int code=FormatterCommand.Run(["--format",..args],new StringReader(input),output,error);
        return (code,output.ToString(),error.ToString());
    }
    [Theory]
    [InlineData("--tab","\t")][InlineData("--spaces 2","  ")]
    public void Stdin(string option,string indent)
    {
        var result=Run("if a then\nx=1\nend",["--stdin","--verify",..option.Split(' ')]);
        Assert.Equal(0,result.Code);
        Assert.Equal("if a then\n"+indent+"x = 1\nend",result.Text);
    }
    [Theory]
    [InlineData("--write")][InlineData("--json")][InlineData("--tab --spaces 2")][InlineData("--spaces 0")]
    [InlineData("--max-line-width -1")][InlineData("--check -o x.lua")][InlineData("--stdin file.lua")]
    public void Reject(string args)
    {
        var result=Run("",args.Split(' '));
        Assert.Equal(2,result.Code); Assert.NotEmpty(result.Error);
    }
    [Theory]
    [InlineData("\n")][InlineData("\r\n")]
    public void ChangedRanges(string nl)
    {
        var text=string.Join(nl,"a=1","b=2","c = 3","d=4","");
        var result=Run(text,"--check","--json");
        Assert.Equal(1,result.Code);
        using var doc=JsonDocument.Parse(result.Text);
        var ranges=doc.RootElement.GetProperty("details")[0].GetProperty("changed_line_ranges");
        Assert.Equal(new[]{(1,2),(4,4)},ranges.EnumerateArray().Select(r=>(r.GetProperty("start_line").GetInt32(),r.GetProperty("end_line").GetInt32())));
        var diff=Run(text,"--check").Text;
        Assert.Contains("@@ -1,2 +1,2 @@",diff); Assert.Contains("@@ -4,1 +4,1 @@",diff);
        Assert.DoesNotContain("c = 3",diff);
    }
    [Theory]
    [InlineData("lua51",0)][InlineData("lua55",0)][InlineData("lua-jit3",0)][InlineData("lua99",2)]
    public void LanguageLevel(string level,int code)=>Assert.Equal(code,Run("a=1","--level",level).Code);
    [Fact] public void Check()
    {
        var r=Run("a=1","--check");
        Assert.Equal(1,r.Code); Assert.Contains("-a=1",r.Text); Assert.Contains("+a = 1",r.Text);
        Assert.Equal(0,Run("a = 1","--check").Code);
    }
    [Theory]
    [InlineData("", "a.lua,src/b.luau,src/c.LUA")]
    [InlineData("--no-ignore", "a.lua,gen/generated.lua,skip.lua,src/b.luau,src/c.LUA")]
    [InlineData("--no-recursive", "a.lua")]
    [InlineData("--include-hidden", ".hidden.lua,a.lua,src/b.luau,src/c.LUA")]
    [InlineData("--include src/** --exclude **/c.*", "src/b.luau")]
    [InlineData("--include **/[ab].lua --include **/?.luau", "a.lua,src/b.luau")]
    [InlineData("--exclude **/*", "")]
    public void DirectorySelection(string options,string expected)
    {
        var root=Directory.CreateTempSubdirectory("fmt-tree-");
        var files=new[]{"a.lua","skip.lua","src/b.luau","src/c.LUA","gen/generated.lua",".hidden.lua","target/build.lua","node_modules/lib.lua",".git/test.lua","readme.txt",".luafmtignore"};
        try
        {
            foreach(var relative in files)
            {
                var path=Path.Combine(root.FullName,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path,relative==".luafmtignore" ? "# generated\n gen/** \n\nskip.lua\n" : "x=1");
            }
            var r=Run("",["--list-different",root.FullName,root.FullName,..options.Split(' ',StringSplitOptions.RemoveEmptyEntries)]);
            Assert.Equal(expected=="" ? 0:1,r.Code);
            Assert.Equal(expected,string.Join(",",r.Text.Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries).Select(p=>Path.GetRelativePath(root.FullName,p).Replace('\\','/'))));
            Assert.Equal("x=1",File.ReadAllText(Path.Combine(root.FullName,"a.lua")));
        }
        finally
        {
            foreach(var path in files) File.Delete(Path.Combine(root.FullName,path));
            foreach(var name in new[]{"src","gen","target","node_modules",".git"}) if(Directory.Exists(Path.Combine(root.FullName,name))) Directory.Delete(Path.Combine(root.FullName,name));
            root.Delete();
        }
    }
    [Fact] public void DumpAndInit()
    {
        var defaults=Run("","--dump-default-config");
        Assert.Equal(0,defaults.Code);
        Assert.Equal(new FormatterSettings(),FormatterSettings.Parse(defaults.Text));
        var dir=Directory.CreateTempSubdirectory("fmt-init-");
        var path=Path.Combine(dir.FullName,"luafmt.toml");
        try
        {
            Assert.Equal(0,Run("","--init",path).Code);
            Assert.Equal(defaults.Text,File.ReadAllText(path));
            File.WriteAllText(path,"[indent]\nwidth=3");
            Assert.Equal(2,Run("","--init",path).Code);
            Assert.Equal("[indent]\nwidth=3",File.ReadAllText(path));
            var effective=Run("","--explain-config",dir.FullName,"--max-line-width","79");
            Assert.Contains(path,effective.Text);
            var settings=FormatterSettings.Parse(effective.Text);
            Assert.Equal(3,settings.Width); Assert.Equal(79,settings.MaxLineWidth);
        }
        finally { File.Delete(path); dir.Delete(); }
    }
    [Theory]
    [InlineData("{\"indent\":{\"width\":2}}",0)]
    [InlineData("{\"indent\":{\"width\":0}}",2)]
    [InlineData("{bad",2)]
    public void JsonOptions(string json,int code)
    {
        var path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json");
        try
        {
            File.WriteAllText(path,json);
            var r=Run("if x then\na=1\nend","--stdin","--config",path);
            Assert.Equal(code,r.Code);
            if(code==0) Assert.Equal("if x then\n  a = 1\nend",r.Text);
            else Assert.Empty(r.Text);
        }
        finally { File.Delete(path); }
    }
    [Fact] public void Files()
    {
        var dir=Directory.CreateTempSubdirectory("lua-format-");
        var a=Path.Combine(dir.FullName,"a.lua"); var b=Path.Combine(dir.FullName,"b.lua");
        try
        {
            File.WriteAllText(a,"x=1",System.Text.Encoding.UTF8);
            Assert.Equal(0,Run("",a,"--output",b).Code);
            Assert.Equal("x = 1",File.ReadAllText(b));
            var summary=Run("",a,b,"--check","--json");
            Assert.Equal(1,summary.Code);
            using var doc=JsonDocument.Parse(summary.Text);
            Assert.Equal(2,doc.RootElement.GetProperty("total").GetInt32());
            Assert.Equal(a,Assert.Single(doc.RootElement.GetProperty("files").EnumerateArray()).GetString());
            Assert.Equal(a,Run("",a,b,"--list-different").Text.Trim());
            Assert.Equal("x=1",File.ReadAllText(a));
            Assert.Equal(0,Run("",a,b,"--write","--verify").Code);
            Assert.Equal("x = 1",File.ReadAllText(a));
            Assert.True(File.ReadAllBytes(a).AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble));
        }
        finally { File.Delete(a); File.Delete(b); dir.Delete(); }
    }
}
