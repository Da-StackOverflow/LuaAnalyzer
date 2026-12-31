using LuaAnalyzer.Analysis;
using System.Text.Json.Nodes;
using YamlDotNet.Serialization;
namespace LuaAnalyzer.Tests;

public class MaintenanceCommandTests
{
    [Theory]
    [InlineData("runtime","requirePattern","array")]
    [InlineData("strict","requirePath","boolean")]
    [InlineData("completion","enable","boolean")]
    [InlineData("workspace","moduleMap","array")]
    [InlineData("diagnostics","severity","object")]
    [InlineData("hint","paramHint","boolean")]
    public void Schema(string section,string key,string type)
    {
        var output=new StringWriter();
        Assert.Equal(0,MaintenanceCommand.Run(["--schema-json-gen"],output,TextWriter.Null));
        var props=JsonNode.Parse(output.ToString())["properties"];
        Assert.Equal(type,props[section]["properties"][key]["type"].ToString());
        Assert.Equal($"#/properties/{section}/properties/{key}",props[section+"."+key]["$ref"].ToString());
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void Cargo(bool apply,bool broken)
    {
        var root=Directory.CreateTempSubdirectory("lua-version-").FullName;
        try
        {
            var names=new[]{"emmylua_code_analysis","emmylua_doc_cli","emmylua_ls","emmylua_check","emmylua_formatter"};
            foreach(var name in names)
            {
                var dir=Directory.CreateDirectory(Path.Combine(root,"crates",name));
                File.WriteAllText(Path.Combine(dir.FullName,"Cargo.toml"),$"[package]\nname = '{name}'\nversion = '1.0.0' # keep\n");
            }
            var manifest=Path.Combine(root,"Cargo.toml");
            File.WriteAllText(manifest,broken ? "[broken" : "[workspace.dependencies]\nemmylua_formatter = { path = 'crates/emmylua_formatter', version = '1.0.0' }\nemmylua_code_analysis = { version = '1.0.0' }\nother = '1.0.0'\n");
            var args=new List<string>{"--edit-version","refs/tags/2.3.4",root};
            if(apply) args.Add("--apply");
            var errors=new StringWriter();
            var code=MaintenanceCommand.Run(args.ToArray(),TextWriter.Null,errors);
            Assert.True(code==(broken ? 2 : 0),errors.ToString());
            var expected=apply && !broken ? "2.3.4" : "1.0.0";
            foreach(var name in names) Assert.Contains($"version = '{expected}' # keep",File.ReadAllText(Path.Combine(root,"crates",name,"Cargo.toml")));
            if(!broken)
            {
                var content=File.ReadAllText(manifest);
                Assert.Equal(3,content.Split("version = '"+expected+"'").Length);
                Assert.Contains("other = '1.0.0'",content);
            }
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public void LocaleRoundTrip()
    {
        var root=Directory.CreateTempSubdirectory("lua-locales-").FullName;
        try
        {
            var src=Directory.CreateDirectory(Path.Combine(root,"std")).FullName;
            var old=Directory.CreateDirectory(Path.Combine(root,"old","io")).FullName;
            File.WriteAllText(Path.Combine(old,"zh_CN.yaml"),"iolib.open: 打开文件\n");
            File.WriteAllText(Path.Combine(src,"io.lua"),"--- @class iolib\nio = {}\n\n--- Open a file.\n---@param name string # File name\n---@return boolean # Success\nfunction io.open(name) end\n");
            var dest=Path.Combine(root,"new");
            var errors=new StringWriter();
            Assert.True(MaintenanceCommand.Run(["--std-i18n",src,dest,Path.Combine(root,"old")],TextWriter.Null,errors)==0,errors.ToString());
            string Read(string name)=>File.ReadAllText(Path.Combine(dest,"io",name+".yaml"));
            var reader=new DeserializerBuilder().Build();
            Assert.Equal("打开文件",reader.Deserialize<Dictionary<string,string>>(Read("zh_CN"))["iolib.open"]);
            var missing=reader.Deserialize<Dictionary<string,string>>(Read("missing"));
            Assert.False(missing.ContainsKey("iolib.open"));
            Assert.Equal("File name",missing["iolib.open.param.name"]);
            Assert.Equal("Success",missing["iolib.open.return.1"]);
            Assert.Contains("iolib.open",Read("meta"));
        }
        finally { Directory.Delete(root,true); }
    }

    [Theory]
    [InlineData(DiagnosticReport.Format.Text)]
    [InlineData(DiagnosticReport.Format.Github)]
    [InlineData(DiagnosticReport.Format.FlatJson)]
    [InlineData(DiagnosticReport.Format.Json)]
    [InlineData(DiagnosticReport.Format.Sarif)]
    public void Reports(DiagnosticReport.Format format)
    {
        var model=SemanticModel.Analyze("missing()",analyzerConfig:new AnalyzerConfig());
        var writer=new StringWriter();
        DiagnosticReport.Write([("demo.lua",model)],writer,format,chinese:true);
        var result=writer.ToString();
        if(format is not (DiagnosticReport.Format.Text or DiagnosticReport.Format.Github)) result=JsonNode.Parse(result).ToJsonString(new System.Text.Json.JsonSerializerOptions {Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
        Assert.Contains("未定义的全局变量",result);
        Assert.Contains("missing",result);
        Assert.Contains(model.Diagnostics,d=>d.Message.Contains("undefined global"));
    }
}
