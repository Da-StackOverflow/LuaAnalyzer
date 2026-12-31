using LuaAnalyzer.Analysis;
using LuaAnalyzer.Lsp;
using LuaAnalyzer.Parser;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace LuaAnalyzer.Tests;

public sealed class CommandIntegrationTests : IDisposable
{
    readonly string root=Directory.CreateTempSubdirectory("LuaCli-").FullName;
    readonly StringWriter output=new(), error=new();
    string Put(string name,string text)
    {
        var path=Path.Combine(root,name);File.WriteAllText(path,text);return path;
    }
    public void Dispose()=>Directory.Delete(root,true);

	[Theory]
	[InlineData("error")]
	[InlineData("info")]
	[InlineData("debug")]
	public async Task ServerTraceOnlyInDebug(string level)
	{
		var path = Path.Combine(root, "server.log");
		var options = new System.Diagnostics.ProcessStartInfo("dotnet")
		{
			UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
			ArgumentList = { typeof(LspServer).Assembly.Location, "--lsp", "--log-level", level, "--log-path", path }
		};
		options.CreateNoWindow = true;
		using var process = System.Diagnostics.Process.Start(options);
		var trace = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuaAnalyzer", "Performance", $"requests-{process.Id}.log");
		var started = process.StartTime.ToUniversalTime();
		const string body = "{\"jsonrpc\":\"2.0\",\"method\":\"initialize\",\"id\":1,\"params\":{\"capabilities\":{}}}";
		await process.StandardInput.WriteAsync($"Content-Length: {body.Length}\r\n\r\n{body}");
		process.StandardInput.Close();
		var output = process.StandardOutput.ReadToEndAsync();
		var errors = process.StandardError.ReadToEndAsync();
		await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
		Assert.Empty(await errors);
		Assert.Contains("capabilities", await output);
		Assert.Equal(level == "debug", File.Exists(path));
		if (level == "debug")
		{
			Assert.Contains("Starting stdio", File.ReadAllText(path));
			Assert.Contains("initialize", File.ReadAllText(trace));
		}
		else
		{
			Assert.True(File.GetLastWriteTimeUtc(trace) < started);
		}
	}

    [Theory]
    [InlineData("--communication=udp")]
    [InlineData("--port=65536")]
    [InlineData("--port=0")]
    [InlineData("--ip=0.0.0.0")]
    [InlineData("--log-level=other")]
    [InlineData("--log-path=")]
    [InlineData("--unknown")]
    [InlineData("-c=tcp --communication=stdio")]
    public async Task ValidateBeforeOpeningStreams(string flags)
    {
        Assert.Equal(2,await ServerCommand.RunAsync(["--lsp",..flags.Split(' ')],error));
        Assert.NotEmpty(error.ToString());
    }

    [Theory]
    [InlineData("--severity=")]
    [InlineData("--ignore=a,,b")]
    [InlineData("-c=,b")]
    [InlineData("--output-format=xml")]
    public void InvalidCheck(string option)
    {
        Assert.Equal(2,CheckCommand.Run(["--check",option,Put("main.lua","return 1")],output,error));
        Assert.Empty(output.ToString());Assert.NotEmpty(error.ToString());
    }

    [Theory]
    [InlineData("--luajit2")]
    [InlineData("--luajit3")]
    [InlineData("--lua54")]
    public void SharedInputs(string version)
    {
        var a=Put("a.lua","return {value=42}");var b=Put("b.lua","return require('a').value");
        Assert.Equal(0,CheckCommand.Run(["--check",version,"--json","--severity=error","--verbose",a,b,a],output,error));
        Assert.Empty(JsonNode.Parse(output.ToString()).AsArray());Assert.Contains("Files analyzed: 2",error.ToString());
    }

    [Theory]
    [InlineData("--ignore")]
    [InlineData("--exclude")]
    public void FilterAndDeduplicate(string flag)
    {
        var a=Put("a.lua","return 1");Put("b.lua","return 2");Put("c.lua","return 3");
        Assert.Equal(0,DocumentationCommand.Run(["--docs",root,a,"-f=JSON","--include=a.lua,b.lua",flag+"=b.lua","--verbose"],output,error));
        var modules=JsonNode.Parse(output.ToString())["modules"].AsArray();
        Assert.Equal("a.lua",Assert.Single(modules)["file"].GetValue<string>());Assert.Contains("Files documented: 1",error.ToString());
    }

    [Theory]
    [InlineData("html")]
    [InlineData("markdown")]
    public void SiteName(string format)
    {
        Assert.Equal(0,DocumentationCommand.Run(["--docs",Put("x.lua","return 1"),"--output-format="+format,"--site-name=<API>"],output,error));
        Assert.Contains("&lt;API&gt;",output.ToString());Assert.DoesNotContain("<API>",output.ToString());
        if(format=="html") Assert.Contains("<title>&lt;API&gt;</title>",output.ToString());
    }

    [Theory]
    [InlineData("--json --html")]
    [InlineData("--json --site-name=X")]
    [InlineData("--include=a,")]
    [InlineData("--output=")]
    [InlineData("--output=x --output=y")]
    public void InvalidDocs(string options)
    {
        Assert.Equal(2,DocumentationCommand.Run(["--docs",root,..options.Split(' ')],output,error));
        Assert.Empty(output.ToString());Assert.NotEmpty(error.ToString());
    }

    [Theory]
    [InlineData("always",true)]
    [InlineData("never",false)]
    public void InlineDiff(string color,bool ansi)
    {
        Assert.Equal(1,FormatterCommand.Run(["--format","--check","--inline","--color="+color,"--level=lua-jit2"],new StringReader("a=1\n"),output,error));
        Assert.Equal(ansi,output.ToString().Contains("\u001b[4m"));
    }
    [Theory]
    [InlineData("always")]
    [InlineData("auto")]
    [InlineData("never")]
    public void JsonHasNoColor(string color)
    {
        Assert.Equal(1,FormatterCommand.Run(["--format","--check","--json","--color="+color],new StringReader("a=1\n"),output,error));
        Assert.Equal(1,JsonNode.Parse(output.ToString())["changed"].GetValue<int>());
    }
    [Fact]
    public void ProjectConfigurationIsNotAnApiModule()
    {
        Put(".emmyrc.lua","return {runtime={version='Lua54'}}");Put("a.lua","return 1");
        Assert.Equal(0,DocumentationCommand.Run(["--docs",root,"--json"],output,error));
        Assert.Equal("a.lua",Assert.Single(JsonNode.Parse(output.ToString())["modules"].AsArray())["file"].GetValue<string>());
    }
    [Fact]
    public void LayeredConfig()
    {
        Put(".luarc.json","""{"runtime.version":"Lua51","diagnostics.diagnosticInterval":33}""");
        Put(".emmyrc.json","""{"runtime":{"version":"Lua54"}}""");
        Put(".emmyrc.lua","-- data only\nreturn { workspace={enableReindex=true,ignoreDir={'vendor'}}, ['runtime.version']='Lua55'; }");
        var settings=ProjectConfig.Load(root);
        Assert.Equal(LuaLanguageLevel.Lua55,settings.RuntimeVersion);Assert.Equal(33UL,settings.DiagnosticInterval);
        Assert.True(settings.EnableReindex);Assert.Contains("vendor",settings.IgnoreDir);
    }
    [Theory]
    [InlineData("return require('options')")]
    [InlineData("return {} print(1)")]
    [InlineData("return {workspace={")]
    [InlineData("return {name='abc',1}")]
    public void RejectExecutableOrInvalidLua(string value)
    {
        Put(".emmyrc.lua",value);Assert.Throws<JsonException>(()=>ProjectConfig.Load(root));
    }
    [Fact]
    public void ConfigSchemaNoOverwrite()
    {
        var file=Path.Combine(root,"sub","schema.json");string[] args=["--schema-json-gen","--output="+file];
        Assert.Equal(0,MaintenanceCommand.Run(args,output,error));var original=File.ReadAllText(file);
        Assert.NotNull(JsonNode.Parse(original)["properties"]);Assert.Equal(2,MaintenanceCommand.Run(args,output,error));Assert.Equal(original,File.ReadAllText(file));
    }
}
