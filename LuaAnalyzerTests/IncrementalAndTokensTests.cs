using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Lsp;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Tests;

public class IncrementalAndTokensTests
{
    [Fact]
    public void ApplyChangeReplacesRange()
    {
        const string text = "local a = 1\nlocal b = 2\n";
        var index = LineIndex.Parse(text);
        var change = new TextDocumentContentChangeEvent
        {
            Range = new LuaAnalyzer.Lsp.Range
            {
                Start = new Position { Line = 1, Character = 10 },
                End = new Position { Line = 1, Character = 11 },
            },
            Text = "99",
        };
        var next = LspServer.ApplyChange(text, change);
        Assert.Equal("local a = 1\nlocal b = 99\n", next);
        _ = index;
    }

    [Fact]
    public void ApplyChangeFullDocument()
    {
        var next = LspServer.ApplyChange("old", new TextDocumentContentChangeEvent { Text = "new" });
        Assert.Equal("new", next);
    }

    [Fact]
    public async Task NullHoverResultStillHasResultProperty()
    {
        var msg = new RpcMessage
        {
            JsonRpc = "2.0",
            Id = JsonValue.Create(1),
            Result = null,
        };
        using var stream = new MemoryStream();
        await LspIo.WriteMessageAsync(stream, msg, CancellationToken.None);
        var raw = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        var json = raw[(raw.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..];
        Assert.Contains("\"result\":null", json.Replace(" ", ""));
        Assert.Contains("\"id\":1", json.Replace(" ", ""));
    }

    [Fact]
    public void EncodeTokensAreRelative()
    {
        var tokens = new List<SemanticToken>
        {
            new() { Range = new(0, 5), Type             = SemanticTokenType.Keyword },
            new() { Range = new(6, 1), Type = SemanticTokenType.Variable },
        };
        var data = LspServer.EncodeTokens("local a", tokens);
        Assert.Equal(10, data.Count);
        Assert.Equal(0, data[0]);
        Assert.Equal(0, data[1]);
        Assert.Equal(5, data[2]);
        Assert.Equal((int)SemanticTokenType.Keyword, data[3]);
    }
}
