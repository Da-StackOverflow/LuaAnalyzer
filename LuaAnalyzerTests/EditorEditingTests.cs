using System.Text.Json.Nodes;

namespace LuaAnalyzer.Tests;

public partial class RequestPumpTests
{
	[Theory]
	[InlineData("x=1, x=1", true)]
	[InlineData("x=1, x=2", false)]
	[InlineData("x=f(), x=f()", false)]
	[InlineData("x=1, -- note\nx=1", false)]
	public async Task EditorEditingDuplicateLiteral(string fields, bool fix)
	{
		var range = new { start = new { line = 0, character = 9 }, end = new { line = 0, character = 10 } };
		var diagnostics = new[] { new { range, code = "duplicate-index", message = "duplicate" } };
		var replies = await Send(Init(), OpenMain("local t={" + fields + "}"), Message("textDocument/codeAction", 77, new { textDocument = new { uri = MainUri }, range, context = new { diagnostics } }));
		var changes = replies[^1]["result"].AsArray().Where(a => a["edit"] != null).ToArray();
		Assert.Equal(fix ? 1 : 0, changes.Length);
		if (fix)
		{
			var edit = changes[0]["edit"]["changes"][MainUri][0];
			Assert.Equal(9, (int)edit["range"]["start"]["character"]);
			Assert.Equal(14, (int)edit["range"]["end"]["character"]);
			Assert.Equal("", (string)edit["newText"]);
		}
	}

	[Fact]
	public async Task EditorEditingQuickFixAndScope()
	{
		var init = Init();
		init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
		var textDocument = new { uri = MainUri };
		var range = new { start = new { line = 1, character = 2 }, end = new { line = 1, character = 7 } };
		var diagnostics = new[] { new { range, code = "preferred-local-alias", message = "alias", data = new { preferredAlias = "log" } } };
		var replies = await Send(init, Ready(), OpenMain("-- 中文\r\n  print(1)\r\n"),
			Message("textDocument/codeAction", 71, new { textDocument, range, context = new { diagnostics } }),
			Message("textDocument/codeAction", 72, new { textDocument, range, context = new { diagnostics, only = new[] { "refactor" } } }),
			Execute("emmy.disable.code", "line", MainUri, range, "preferred-local-alias"));
		var actions = replies.Single(r => r["id"]?.ToString() == "71")["result"].AsArray();
		Assert.Equal(3, actions.Count);
		Assert.Equal("log", (string)actions[0]["edit"]["changes"][MainUri][0]["newText"]);
		Assert.Equal("line", (string)actions[1]["command"]["arguments"][0]);
		Assert.Equal("file", (string)actions[2]["command"]["arguments"][0]);
		Assert.Empty(replies.Single(r => r["id"]?.ToString() == "72")["result"].AsArray());
		Assert.Equal("  ---@diagnostic disable-next-line: preferred-local-alias\r\n", (string)replies[^1]["result"]["changes"][MainUri][0]["newText"]);
	}

	[Theory]
	[InlineData("formatting")]
	[InlineData("rangeFormatting")]
	[InlineData("onTypeFormatting")]
	public async Task EditorEditingFormat(string method)
	{
		var init = Init();
		init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
		var textDocument = new { uri = MainUri };
		var options = new { tabSize = 4, insertSpaces = false };
		var range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 9 } };
		object args = method switch
		{
			"rangeFormatting" => new { textDocument, options, range },
			"onTypeFormatting" => new { textDocument, options, ch = "\n", position = new { line = 1, character = 0 } },
			_ => new { textDocument, options }
		};
		var replies = await Send(init, Ready(), OpenMain("local x=1\nlocal y=2\n"), Message("textDocument/" + method, 73, args));
		var edits = replies.Single(r => r["id"]?.ToString() == "73")["result"].AsArray();
		Assert.NotEmpty(edits);
		var output = "local x=1\nlocal y=2\n";
		int Offset(JsonNode p) => (int)p["line"] * 10 + (int)p["character"];
		foreach (var edit in edits.OrderByDescending(e => Offset(e["range"]["start"])))
		{
			var start = Offset(edit["range"]["start"]);
			var end = Offset(edit["range"]["end"]);
			output = output[..start] + (string)edit["newText"] + output[end..];
		}
		Assert.Equal(method == "formatting" ? "local x = 1\nlocal y = 2\n" : "local x = 1\nlocal y=2\n", output);
	}
}
