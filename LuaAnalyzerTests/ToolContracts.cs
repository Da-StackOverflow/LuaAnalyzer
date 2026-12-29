using LuaAnalyzer.Analysis;
using System.Text;
using System.Text.Json.Nodes;
using YamlDotNet.RepresentationModel;
namespace LuaAnalyzer.Tests;

public sealed class ToolContracts : IDisposable
{
    readonly DirectoryInfo root=Directory.CreateTempSubdirectory("lua-tools-");
    public void Dispose()=>root.Delete(true);
    string PathOf(string file)=>Path.Combine(root.FullName,file);
    string Put(string path,string text)
    {
        var file=PathOf(path);Directory.CreateDirectory(Path.GetDirectoryName(file));File.WriteAllText(file,text);return file;
    }
    static string Resource(string path)
    {
        var asm=typeof(CheckCommand).Assembly;
        var name=asm.GetManifestResourceNames().Single(n=>n.Replace('\\','/')=="Upstream/"+path);
        using var reader=new StreamReader(asm.GetManifestResourceStream(name));return reader.ReadToEnd();
    }
    static JsonObject Snapshot()=>JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"ToolLocales.json"))).AsObject();
    public static IEnumerable<object[]> Files()=>Snapshot().Select(p=>new object[]{p.Key});
    static void Compare(JsonNode expected,YamlNode actual)
    {
        if(expected is JsonArray seq)
        {
            var items=Assert.IsType<YamlSequenceNode>(actual).Children;
            Assert.Equal(seq.Count,items.Count);for(int i=0;i<seq.Count;i++)Compare(seq[i],items[i]);
        }
        else if(expected is JsonObject obj)
        {
            var map=Assert.IsType<YamlMappingNode>(actual);
            Assert.Equal(obj.Count,map.Children.Count);
            foreach(var (key,val) in obj)Compare(val,map.Children[new YamlScalarNode(key)]);
        }
        else
        {
            var s=Assert.IsType<YamlScalarNode>(actual).Value;
            if(expected==null)Assert.True(s is null or "" or "null" or "~");else Assert.Equal(expected.ToString(),s);
        }
    }
    [Theory,MemberData(nameof(Files))]
    public void LocaleExport(string file)
    {
        var module=file[..^4];var expected=Snapshot()[file];
        Put("std/"+file,Resource("std/"+file).ReplaceLineEndings("\r\n"));
        Put("old/"+module+"/zh_CN.yaml",Resource("std_i18n/"+module+"/zh_CN.yaml"));
        var error=new StringWriter();
        Assert.True(MaintenanceCommand.Run(["--std-i18n","--upstream",PathOf("std"),PathOf("out"),PathOf("old")],TextWriter.Null,error)==0,error.ToString());
        var dir=PathOf("out/"+module);
        Assert.Equal(new[]{"meta.yaml","zh_CN.yaml"},Directory.GetFiles(dir).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        foreach(var name in new[]{"meta","zh_CN"})
        {
            var yaml=new YamlStream();yaml.Load(new StringReader(File.ReadAllText(Path.Combine(dir,name+".yaml"))));
            Compare(expected[name=="meta"?"meta":"translations"],Assert.Single(yaml.Documents).RootNode);
        }
    }
    [Fact] public void SchemaOrder()
    {
        var text=SchemaAnnotations.ConvertUpstream("""{"title":"Config","type":"object","properties":{"name":{"type":"string"},"count":{"type":"integer"}},"required":["name"]}""");
        Assert.Contains("---@class schema.Config\n---@field count integer?\n---@field name string\n",text);
    }
    [Fact] public void CompleteSchema()
    {
        var text=SchemaAnnotations.ConvertUpstream(MaintenanceCommand.OriginalSchema());
        Assert.Equal("ffbd3bec9fa2001cecb404dead406f9478dbeef18916ffb21a9c06c3aa06e5d2",Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text))));
    }
    [Theory]
    [InlineData("emmylua_doc_cli","0.25.1")][InlineData("emmylua_check","0.25.1")]
    [InlineData("schema_to_emmylua","0.2.0")][InlineData("schema_json_gen","0.1.0")]
    [InlineData("edit_version","0.1.0")][InlineData("std_i18n","0.1.0")]
    public void Versions(string command,string version)=>Assert.Equal(version,MaintenanceCommand.ToolVersion(command));
    [Theory][InlineData("en")][InlineData("zh-CN")][InlineData("zh-HK")]
    public void Languages(string language)
    {
        Assert.False(string.IsNullOrWhiteSpace(ToolLocales.Lookup("keywords","for",language)));
        Assert.False(string.IsNullOrWhiteSpace(ToolLocales.Lookup("tags","class",language)));
        Assert.Equal(language=="en"?"Modify":"修改",ToolLocales.Lookup("action","Modify",language));
    }
    const string Sample="--- **Hello**\n--- ```lua\n--- local a=1\n--- ```\n---@class Demo.Box\n---@field x integer # value\nlocal Box={}\n--- Read\n---@see Demo.Box\n---@param a string # key\n---@return integer id # value\nfunction Box:read(a) return 1 end\nreturn Box\n";
    [Theory][InlineData("html")][InlineData("markdown")][InlineData("json")]
    public void Docs(string format)
    {
        var file=Put("demo.lua",Sample);var err=new StringWriter();
        string[] flags=format=="html"?[]:["-f",format];
        Assert.True(DocumentationCommand.Run(["--docs","--upstream",file,..flags,"-o",PathOf("site")],TextWriter.Null,err)==0,err.ToString());
        string Read(string path)=>File.ReadAllText(PathOf("site/"+path));
        if(format=="html")
        {
            var html=Read("class/Demo.Box.html");Assert.Contains("<strong>Hello</strong>",html);Assert.Contains("hl-kw",html);Assert.Contains("nav-item",html);Assert.Contains("class Demo.Box",Read("static/search-index.js"));
        }
        else if(format=="markdown")Assert.Contains("Demo.Box",Read("docs/types/Demo.Box.md"));
        else
        {
            var doc=JsonNode.Parse(Read("doc.json"));var type=Assert.Single(doc["types"].AsArray());
            Assert.Equal("LuaLatest",doc["config"]["runtime"]["version"].ToString());Assert.Null(type["visibility"]);
            Assert.Equal("**Hello**\n```lua\nlocal a=1\n```",type["description"].ToString());
            var method=type["members"].AsArray().Single(m=>m["name"].ToString()=="read");
            Assert.Equal("a",Assert.Single(method["params"].AsArray())["name"].ToString());Assert.Equal("id",method["returns"][0]["name"].ToString());Assert.Equal("Demo.Box",method["tag_content"][0]["content"].ToString());
        }
    }
    [Theory][InlineData("text")][InlineData("github")][InlineData("json")][InlineData("sarif")]
    public void Reports(string format)
    {
        var file=Put("bad.lua","missing()\n");var output=new StringWriter();
        Assert.Equal(1,CheckCommand.Run(["--check","--upstream",file,"-f",format],output,TextWriter.Null));
        var text=output.ToString();Assert.Contains("undefined global variable: missing",text);
        if(format=="text"){Assert.Contains("1 | missing()",text);Assert.Contains("Check failed",text);}
        if(format=="github")Assert.Contains("::error file=,line=1,col=1",text);
        if(format=="sarif")Assert.Equal("emmylua_check",JsonNode.Parse(text)["runs"][0]["tool"]["driver"]["name"].ToString());
        if(format=="json")Assert.Equal(file.Replace('\\','/'),JsonNode.Parse(text)[0]["file"].ToString());
    }
    [Theory][InlineData("# Title","<h1>Title</h1>")][InlineData("- a\n- b","<ul><li>a</li><li>b</li></ul>")][InlineData("1. one","<ol><li>one</li></ol>")][InlineData("> note","<blockquote>note</blockquote>")][InlineData("***","<hr>")][InlineData("`<x>`","<p><code>&lt;x&gt;</code></p>")]
    public void Markdown(string source,string html)=>Assert.Equal(html,DocMarkdown.Render(source));
}
