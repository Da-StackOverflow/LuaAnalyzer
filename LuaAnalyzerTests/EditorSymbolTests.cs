using System.Text.Json.Nodes;

namespace LuaAnalyzer.Tests;

public partial class RequestPumpTests
{
	[Theory]
	[InlineData("message", false)]
	[InlineData("enum", false)]
	[InlineData("message", true)]
	public async Task EditorSymbolProtoPublicWorkspace(string kind, bool ambiguous)
	{
		var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "common"));
		var target = Path.Combine(folder.FullName, "activity_arena_common.proto");
		var declaration = kind + " ActivityArenaFormation {}";
		await File.WriteAllTextAsync(target, declaration);
		if (ambiguous)
		{
			await File.WriteAllTextAsync(Path.Combine(root.FullName, "other.proto"), declaration);
		}
		var uri = new Uri(Path.Combine(root.FullName, "activityarena.proto")).AbsoluteUri;
		const string text = "message SetActivityArenaFormations { message Request { repeated ActivityArenaFormation items = 3; } }";
		var open = Message("textDocument/didOpen", null, new { textDocument = new { uri, languageId = "proto", version = 1, text } });
		var args = new { textDocument = new { uri }, position = new { line = 0, character = text.IndexOf("ActivityArenaFormation items", StringComparison.Ordinal) + 2 }, context = new { includeDeclaration = true } };
		var change = Message("textDocument/didOpen", null, new { textDocument = new { uri = new Uri(target).AbsoluteUri, languageId = "proto", version = 1, text = "message Changed {}" } });
		var replies = await Send(Init(), open, Message("textDocument/definition", 61, args), Message("textDocument/references", 62, args), change, Message("textDocument/definition", 63, args));
		JsonNode Result(int id) => replies.Single(r => r["id"]?.ToString() == id.ToString())["result"];
		if (ambiguous)
		{
			Assert.Null(Result(61));
			Assert.EndsWith("other.proto", (string)Result(63)["uri"]);
			return;
		}
		Assert.Equal(new Uri(target).AbsoluteUri, (string)Result(61)["uri"]);
		Assert.Equal(2, Result(62).AsArray().Count);
		Assert.Null(Result(63));
	}

	[Fact]
	public async Task EditorSymbolGlobalRenameAndReferences()
	{
		var init = Init();
		init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
		var path = Path.Combine(root.FullName, "consumer.lua");
		await File.WriteAllTextAsync(path, "print(GlobalMarker)\nlocal function shadow(GlobalMarker) return GlobalMarker end\nlocal GlobalMarker = 7\nprint(GlobalMarker)\n-- GlobalMarker");
		var args = new { textDocument = new { uri = MainUri }, position = new { line = 1, character = 8 }, context = new { includeDeclaration = false }, newName = "NextMarker" };
		var replies = await Send(init, Ready(), OpenMain("GlobalMarker = 1\nprint(GlobalMarker)"), Message("textDocument/prepareRename", 41, args), Message("textDocument/rename", 42, args), Message("textDocument/references", 43, args), Message("textDocument/documentHighlight", 44, args));
		JsonNode Result(int id) => replies.Single(r => r["id"]?.ToString() == id.ToString())["result"];
		Assert.True(Result(41) != null, string.Join("\n", replies.Select(r => r.ToJsonString())));
		Assert.Equal(1, (int)Result(41)["start"]["line"]);
		Assert.Equal(2, Result(42)["changes"][MainUri].AsArray().Count);
		var edit = Assert.Single(Result(42)["changes"][new Uri(path).AbsoluteUri].AsArray());
		Assert.Equal(0, (int)edit["range"]["start"]["line"]);
		Assert.Equal("NextMarker", (string)edit["newText"]);
		Assert.Equal(2, Result(43).AsArray().Count);
		Assert.Equal(2, Result(44).AsArray().Count);
	}

	[Theory]
	[InlineData("Actor", true)]
	[InlineData("Existing", false)]
	[InlineData("int32", false)]
	[InlineData("2bad", false)]
	public async Task EditorSymbolProtoRename(string newName, bool allowed)
	{
		var target = Path.Combine(root.FullName, "types.proto");
		await File.WriteAllTextAsync(target, "package game; message Player { message Inner {} } message Existing {}");
		var uri = new Uri(Path.Combine(root.FullName, "test.proto")).AbsoluteUri;
		const string text = "import \"types.proto\";\nmessage Team { .game.Player first = 1; game.Player.Inner second = 2; } // Player";
		var open = Message("textDocument/didOpen", null, new { textDocument = new { uri, languageId = "proto", version = 1, text } });
		var args = new { textDocument = new { uri }, position = new { line = 1, character = 23 }, newName };
		var replies = await Send(Init(), open, Message("textDocument/prepareRename", 50, args), Message("textDocument/documentHighlight", 51, args), Message("textDocument/rename", 52, args));
		JsonNode Result(int id) => replies.Single(r => r["id"]?.ToString() == id.ToString())["result"];
		Assert.Equal(21, (int)Result(50)["start"]["character"]);
		Assert.Equal(2, Result(51).AsArray().Count);
		if (!allowed)
		{
			Assert.Null(Result(52));
			return;
		}
		var changes = Result(52)["changes"];
		Assert.Single(changes[new Uri(target).AbsoluteUri].AsArray());
		Assert.Equal(2, changes[uri].AsArray().Count);
		foreach (var edit in changes[uri].AsArray())
		{
			var start = (int)edit["range"]["start"]["character"];
			var end = (int)edit["range"]["end"]["character"];
			Assert.Equal("Player", text.Split('\n')[1][start..end]);
			Assert.Equal(newName, (string)edit["newText"]);
		}
	}
}
