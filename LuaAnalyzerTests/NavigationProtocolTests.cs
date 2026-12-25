using System.Text;
using System.Text.Json;
using LuaAnalyzer.Lsp;
using Xunit;

namespace LuaAnalyzer.Tests;

public class NavigationProtocolTests
{
    [Fact]
    public async Task ReadsUtf8FramesByByteLength()
    {
        using var input = new MemoryStream();
        string[] bodies = ["{\"text\":\"中文𐐀\"}", "{}"];
        foreach (var body in bodies)
            input.Write(Encoding.UTF8.GetBytes($"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}"));
        input.Position = 0;
        foreach (var body in bodies) Assert.Equal(body, await LspIo.ReadMessageAsync(input, default));
        Assert.Null(await LspIo.ReadMessageAsync(input, default));
    }

    [Fact]
    public async Task NavigateUnsavedDocument()
    {
        var rootUri = new Uri(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString())).AbsoluteUri;
        var uri = rootUri + "/nav.lua";
        var textDocument = new { uri };
        var position = new { line = 1, character = 9 };
        using var input = new MemoryStream();
        using var output = new MemoryStream();
        void Send(object message)
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(message);
            input.Write(Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"));
            input.Write(body);
        }
        Send(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { rootUri } });
        Send(new { jsonrpc = "2.0", method = "textDocument/didOpen", @params = new { textDocument = new { uri, languageId = "lua", version = 1, text = "local function f(value)\r\n  return value\r\nend\r\n" } } });
        Send(new { jsonrpc = "2.0", id = 2, method = "textDocument/foldingRange", @params = new { textDocument } });
        Send(new { jsonrpc = "2.0", id = 3, method = "textDocument/selectionRange", @params = new { textDocument, positions = new[] { position, new { line = 0, character = 0 } } } });
        Send(new { jsonrpc = "2.0", id = 4, method = "textDocument/documentHighlight", @params = new { textDocument, position } });
        input.Position = 0;
        await new LspServer().RunAsync(input, output);
        var replies = new Dictionary<int, JsonElement>();
        foreach (var part in Encoding.UTF8.GetString(output.ToArray()).Split("Content-Length:", StringSplitOptions.RemoveEmptyEntries))
        {
            var obj = JsonSerializer.Deserialize<JsonElement>(part.Split("\r\n\r\n", 2)[1]);
            if (obj.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.Number)
            {
                Assert.False(obj.TryGetProperty("error", out var err), err.ToString());
                replies[id.GetInt32()] = obj.GetProperty("result");
            }
        }
        Assert.Equal(2, replies[2][0].GetProperty("endLine").GetInt32());
        Assert.Equal(2, replies[3].GetArrayLength());
        Assert.Equal(9, replies[3][0].GetProperty("range").GetProperty("start").GetProperty("character").GetInt32());
        Assert.True(replies[3][0].TryGetProperty("parent", out _));
        Assert.Equal(2, replies[4].GetArrayLength());
    }
}
