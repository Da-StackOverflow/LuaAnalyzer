using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using LuaAnalyzer.Lsp;
using System.Text.Json;
using System.Text;
using Xunit;
namespace LuaAnalyzer.Tests;

public class SeverityTests
{
    [Theory]
    [InlineData("syntax-error",1)]
    [InlineData("doc-syntax-error",1)]
    [InlineData("undefined-global",1)]
    [InlineData("annotation-usage-error",1)]
    [InlineData("local-const-reassign",1)]
    [InlineData("iter-variable-reassign",1)]
    [InlineData("unused",4)]
    [InlineData("deprecated",4)]
    [InlineData("duplicate-require",4)]
    [InlineData("unreachable-code",4)]
    [InlineData("preferred-local-alias",4)]
    [InlineData("redefined-local",4)]
    [InlineData("param-type-mismatch",2)]
    [InlineData("custom-error",2)]
    public void Levels(string code,int expected) => Assert.Equal(expected,(int)AnalyzerConfig.Default.GetSeverity(code));

    [Fact]
    public void Versions()
    {
        var old = AnalyzerConfig.AnalyzerDefaults(LuaLanguageLevel.Lua54);
        Assert.False(old.IsDiagnosticEnabled("iter-variable-reassign"));
        Assert.True(AnalyzerConfig.AnalyzerDefaults(LuaLanguageLevel.Lua55).IsDiagnosticEnabled("iter-variable-reassign"));
        Assert.True(old.IsDiagnosticEnabled("undefined-global"));
        Assert.False(old.IsDiagnosticEnabled("unknown-doc-tag"));
    }

    [Fact]
    public void OverrideSurvivesFileEnable()
    {
        var config = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string>{"unused"}, Severities = new Dictionary<string, DiagnosticSeverity>{{"unused", DiagnosticSeverity.Information}} };
        var model = SemanticModel.Analyze("---@diagnostic enable: unused\nlocal x=1",analyzerConfig:config);
        Assert.Equal(3,(int)Assert.Single(model.Diagnostics,d=>d.Code=="unused").Severity);
        Assert.False(config.IsDiagnosticEnabled("unused"));
    }

    [Fact]
    public async Task PublishLevels()
    {
        var rootUri = new Uri(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString())).AbsoluteUri;
        var uri = rootUri + "/test.lua";
        using var input = new MemoryStream();
        using var output = new MemoryStream();
        void Send(string method,object args,int? id=null)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new {jsonrpc="2.0",id,method,@params=args});
            input.Write(Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n"));
            input.Write(bytes);
        }
        Send("initialize",new {rootUri},1);
        Send("textDocument/didOpen",new {textDocument=new {uri,languageId="lua",version=1,text="local x=missingSymbol\nassert(false)"}});
        input.Position=0;
        await new LspServer().RunAsync(input,output);
        output.Position=0;
        while(await LspIo.ReadMessageAsync(output,default) is string body)
        {
            var obj=JsonSerializer.Deserialize<JsonElement>(body);
            if(!obj.TryGetProperty("method",out var method)||method.GetString()!="textDocument/publishDiagnostics") continue;
            var items=obj.GetProperty("params").GetProperty("diagnostics").EnumerateArray().ToArray();
            foreach(var (code,value) in new[]{("unused",4),("undefined-global",1),("unnecessary-assert",2)})
                Assert.Equal(value,Assert.Single(items,d=>d.GetProperty("code").GetString()==code).GetProperty("severity").GetInt32());
            return;
        }
        Assert.Fail("Missing publishDiagnostics");
    }
}
