using System.Text.Json.Nodes;

namespace LuaAnalyzer.Tests;

public partial class RequestPumpTests
{
	[Fact]
	public async Task EditorAnnotationMemberCountsAndHintRange()
	{
		var init = Init();
		init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
		const string text = "local a,b = {},{}\r\nfunction a.run(count) end\r\nfunction b.run(count) end\r\na.run(1)\r\nb.run(2)\r\na.run(3)";
		var uri = MainUri;
		var textDocument = new { uri };
		var open = Message("textDocument/didOpen", null, new { textDocument = new { uri, languageId = "lua", version = 1, text } });
		var range = new { start = new { line = 3, character = 0 }, end = new { line = 4, character = 0 } };
		var edit = Message("textDocument/didChange", null, new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = text.Replace("a.run(3)", "b.run(3)") } } });
		var replies = await Send(init, Ready(), open, Message("textDocument/codeLens", 91, new { textDocument }), Message("textDocument/inlayHint", 92, new { textDocument, range }), edit, Message("textDocument/codeLens", 93, new { textDocument }));
		JsonArray Result(int id) => replies.Single(r => r["id"]?.ToString() == id.ToString())["result"].AsArray();
		int[] Lines(int id, int lens) => Result(id)[lens]["command"]["arguments"][2].AsArray().Select(x => (int)x["range"]["start"]["line"]).ToArray();
		Assert.Equal(new[] { 3, 5 }, Lines(91, 0));
		Assert.Equal(new[] { 4 }, Lines(91, 1));
		Assert.Equal(new[] { 3 }, Lines(93, 0));
		Assert.Equal(new[] { 4, 5 }, Lines(93, 1));
		var hint = Assert.Single(Result(92));
		Assert.Equal(3, (int)hint["position"]["line"]);
		Assert.Equal("count:", (string)hint["label"][0]["value"]);
		Assert.Equal(1, (int)hint["label"][0]["location"]["range"]["start"]["line"]);
	}
}
