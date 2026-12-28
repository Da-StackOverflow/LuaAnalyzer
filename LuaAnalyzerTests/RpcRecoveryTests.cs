using LuaAnalyzer.Lsp;
using System.Text;
using System.Text.Json.Nodes;
namespace LuaAnalyzer.Tests;

public class RpcRecoveryTests
{
    const string Shutdown="""{"jsonrpc":"2.0","method":"shutdown","id":9}""";
    static async Task<List<JsonNode>> Exchange(params string[] frames)
    {
        using var input=new MemoryStream(); using var output=new MemoryStream();
        foreach(var frame in frames)
        {
            var bytes=Encoding.UTF8.GetBytes(frame);
            input.Write(Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n")); input.Write(bytes);
        }
        input.Position=0; await new LspServer().RunAsync(input,output); output.Position=0;
        var result=new List<JsonNode>();
        while(await LspIo.ReadMessageAsync(output,default) is string raw) result.Add(JsonNode.Parse(raw));
        return result;
    }
    [Theory]
    [InlineData("{",-32700)]
    [InlineData("null",-32600)]
    [InlineData("[]",-32600)]
    [InlineData("{\"jsonrpc\":\"2.0\",\"method\":5}",-32600)]
    [InlineData("{\"jsonrpc\":\"1.0\",\"method\":\"test\"}",-32600)]
    public async Task BadEnvelope(string frame,int code)
    {
        var r=await Exchange(frame,Shutdown); Assert.Equal(2,r.Count);
        Assert.True(r[0].AsObject().ContainsKey("id")); Assert.Null(r[0]["id"]);
        Assert.Equal(code,(int)r[0]["error"]["code"]); Assert.Equal(9,(int)r[1]["id"]);
    }
    [Theory]
    [InlineData("unknown", "{}",-32601)]
    [InlineData("emmy/annotator","{\"uri\":1}",-32602)]
    [InlineData("emmy/gutter/detail","{}",-32602)]
    [InlineData("textDocument/hover","{\"textDocument\":false}",-32602)]
    [InlineData("textDocument/definition","[]",-32602)]
    public async Task PreserveId(string method,string args,int code)
    {
        var frame=new JsonObject { ["method"]=method,["jsonrpc"]="2.0",["id"]="请求一",["params"]=JsonNode.Parse(args) };
        var r=await Exchange(frame.ToJsonString(),Shutdown); Assert.Equal(2,r.Count);
        Assert.Equal("请求一",(string)r[0]["id"]); Assert.Equal(code,(int)r[0]["error"]["code"]);
        Assert.False(r[0].AsObject().ContainsKey("result")); Assert.True(r[1].AsObject().ContainsKey("result"));
    }
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task ExitStatusDependsOnShutdown(bool shutdown, int expected)
    {
        const string exit = """{"jsonrpc":"2.0","method":"exit"}""";
        using var input = new MemoryStream();
        using var output = new MemoryStream();
        foreach (var frame in shutdown ? new[] { Shutdown, exit } : new[] { exit })
        {
            var bytes = Encoding.UTF8.GetBytes(frame);
            input.Write(Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n"));
            input.Write(bytes);
        }
        input.Position = 0;
        var server = new LspServer();
        await server.RunAsync(input, output);
        Assert.Equal(expected, server.ExitCode);
    }

    [Fact] public async Task ExitStopsReading()
    {
        var r=await Exchange(Shutdown,"""{"jsonrpc":"2.0","method":"unknown","id":10}""","""{"jsonrpc":"2.0","method":"exit"}""",Shutdown);
        Assert.Equal(2,r.Count); Assert.Equal(-32600,(int)r[1]["error"]["code"]);
    }
    [Fact] public async Task IgnoreRepliesAndUnknownNotifications()
    {
        var r=await Exchange("""{"jsonrpc":"2.0","id":2,"result":null}""","""{"jsonrpc":"2.0","method":"$/other"}""",Shutdown);
        Assert.Equal(9,(int)Assert.Single(r)["id"]);
    }
}
