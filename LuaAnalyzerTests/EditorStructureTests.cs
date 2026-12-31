using System.Text.Json.Nodes;

namespace LuaAnalyzer.Tests;

public partial class RequestPumpTests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task EditorStructureOutlineSearchAndFolding(bool proto)
	{
		var init = Init();
		init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
		init.Params["capabilities"]["experimental"] = new JsonObject { ["luaAnalyzerStructure"] = true };
		var uri = proto ? new Uri(Path.Combine(root.FullName, "activity.proto")).AbsoluteUri : MainUri;
		var text = proto ? "message Team {\n message Formation {\n int32 code = 1; // }\n }\n}" : "local Team = {}\nfunction Team:Formation()\n return 1\nend";
		var open = Message("textDocument/didOpen", null, new { textDocument = new { uri, languageId = proto ? "proto" : "lua", version = 1, text } });
		var args = new { textDocument = new { uri } };
		var edit = Message("textDocument/didChange", null, new { textDocument = new { uri, version = 2 }, contentChanges = new[] { new { text = text.Replace("Formation", "Updated") } } });
		var replies = await Send(init, Ready(), open, Message("textDocument/documentSymbol", 81, args), Message("workspace/symbol", 82, new { query = "formation" }), Message("textDocument/foldingRange", 83, args), edit, Message("workspace/symbol", 84, new { query = "formation" }), Message("workspace/symbol", 85, new { query = "Updated" }));
		JsonArray Result(int id) => replies.Single(r => r["id"]?.ToString() == id.ToString())["result"].AsArray();
		var symbol = proto ? Result(81)[0]["children"][0] : Result(81).Single(s => (string)s["name"] == "Team:Formation");
		Assert.Equal(1, (int)symbol["selectionRange"]["start"]["line"]);
		Assert.Equal(3, (int)symbol["range"]["end"]["line"]);
		Assert.Equal(uri, (string)Assert.Single(Result(82))["location"]["uri"]);
		Assert.Contains(Result(83), f => (int)f["startLine"] == 1 && (int)f["endLine"] == 3);
		Assert.Empty(Result(84));
		Assert.Single(Result(85));
	}
}
