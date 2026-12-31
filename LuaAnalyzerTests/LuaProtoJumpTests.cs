using System.Text.Json.Nodes;

namespace LuaAnalyzer.Tests;

public partial class RequestPumpTests
{
	[Fact]
	public async Task LuaProtoJumpPrefersUniqueMessageAndRefreshes()
	{
		var uri = MainUri;
		var proto = uri + ".proto";
		const string text = "NetProtoID = {AbandonResourceGrid = 604}\nlocal Other = {AbandonResourceGrid = 1}\nprint(NetProtoID.AbandonResourceGrid)\nprint(Other.AbandonResourceGrid)";
		const string schema = "package map;\nmessage AbandonResourceGrid {}";
		var lua = Message("textDocument/didOpen", null, new { textDocument = new { uri, languageId = "lua", version = 1, text } });
		var open = Message("textDocument/didOpen", null, new { textDocument = new { uri = proto, languageId = "proto", version = 1, text = schema } });
		var change = Message("textDocument/didChange", null, new { textDocument = new { uri = proto, version = 2 }, contentChanges = new[] { new { text = "message Other {}" } } });
		var duplicate = Message("textDocument/didOpen", null, new { textDocument = new { uri = uri + "2.proto", languageId = "proto", version = 1, text = schema.Replace("map;", "other;") } });
		var close = Message("textDocument/didClose", null, new { textDocument = new { uri = uri + "2.proto" } });
		var jump = (int id, int line) => Message("textDocument/definition", id, new { textDocument = new { uri }, position = new { line, character = 20 } });
		var replies = await Send(Init(), Ready(), lua, open, jump(71, 2), jump(72, 3), duplicate, jump(73, 2), close, jump(74, 2), change, jump(75, 2));
		JsonNode Target(int id) => replies.Single(r => r["id"]?.ToString() == id.ToString())["result"];
		Assert.EndsWith(".proto", (string)Target(71)["uri"]);
		Assert.Equal(1, (int)Target(71)["range"]["start"]["line"]);
		Assert.Equal(8, (int)Target(71)["range"]["start"]["character"]);
		Assert.EndsWith(".lua", (string)Target(72)["uri"]);
		Assert.EndsWith(".lua", (string)Target(73)["uri"]);
		Assert.True(JsonNode.DeepEquals(Target(71), Target(74)));
		Assert.EndsWith(".lua", (string)Target(75)["uri"]);
	}
}
