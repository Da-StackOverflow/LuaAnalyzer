using System.Text.Json.Nodes;
using LuaAnalyzer.Lsp;

namespace LuaAnalyzer.Tests;

public partial class RequestPumpTests
{
	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task BackgroundDiagnosticStandardPush(bool pull)
	{
		var disk = Path.Combine(root.FullName, "unopened.lua");
		await File.WriteAllTextAsync(disk, "local =");
		var init = Init();
		init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
		var caps = new JsonObject { ["publishDiagnostics"] = new JsonObject { ["versionSupport"] = true } };
		if (pull)
		{
			caps["diagnostic"] = new JsonObject();
		}
		init.Params["capabilities"]["textDocument"] = caps;
		var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var start = new MemoryStream();
		using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
		foreach (var msg in new[] { init, Ready(), OpenMain("local =") })
		{
			await LspIo.WriteMessageAsync(start, msg, limit.Token);
		}
		using var input = new PhasedInput(ready.Task, done.Task, start.Length);
		using var output = new PushOutput(ready, done);
		start.WriteTo(input);
		await LspIo.WriteMessageAsync(input, Message("textDocument/didChange", null, new { textDocument = new { uri = MainUri, version = 2 }, contentChanges = new[] { new { text = "return 42" } } }), limit.Token);
		input.Position = 0;
		await server.RunAsync(input, output, limit.Token);
		output.Position = 0;
		var messages = new List<JsonNode>();
		while (await LspIo.ReadMessageAsync(output, limit.Token) is string raw)
		{
			messages.Add(JsonNode.Parse(raw));
		}
		Assert.Null(messages.First()["result"]["capabilities"]["diagnosticProvider"]);
		Assert.DoesNotContain(messages, m => (string)m["method"] is "luaAnalyzer/diagnostics" or "workspace/diagnostic/refresh");
		var reports = messages.Where(m => (string)m["method"] == "textDocument/publishDiagnostics").Select(m => m["params"]).ToList();
		Assert.Contains(reports, p => (string)p["uri"] == new Uri(disk).AbsoluteUri && p["diagnostics"].AsArray().Count > 0);
		Assert.Contains(reports, p => (string)p["uri"] == MainUri && (int?)p["version"] == 1 && p["diagnostics"].AsArray().Count > 0);
		Assert.Empty(reports.Last(p => (string)p["uri"] == MainUri)["diagnostics"].AsArray());
	}

	private sealed class PushOutput(TaskCompletionSource ready, TaskCompletionSource done) : MemoryStream
	{
		private bool _disk, _open;
		public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
		{
			await base.WriteAsync(buffer, ct);
			if (buffer.Span[0] != '{' || JsonNode.Parse(buffer.Span)?["params"] is not JsonObject p || p["diagnostics"] == null)
			{
				return;
			}
			_disk |= ((string)p["uri"]).EndsWith("/unopened.lua");
			_open |= (int?)p["version"] == 1;
			if (_disk && _open)
			{
				ready.TrySetResult();
			}
			if ((int?)p["version"] == 2)
			{
				done.TrySetResult();
			}
		}
	}

	[Theory]
	[InlineData("return { runFast = function() end }", true)]
	[InlineData("---@meta no-require\nreturn {}", false)]
	[InlineData("local function f() return {} end", false)]
	public async Task EditorCompletionUnopenedModule(string source, bool expected)
	{
		await File.WriteAllTextAsync(Path.Combine(root.FullName, "UniqueUtil.lua"), source);
		var init = Init();
		init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
		var query = Message("textDocument/completion", 19, new { textDocument = new { uri = MainUri }, position = new { line = 0, character = 15 }, context = new { triggerKind = 1 } });
		var replies = await Send(init, Ready(), OpenMain("return UniqueUt"), query);
		var items = replies.Single(r => r["id"]?.ToString() == "19")["result"]["items"].AsArray();
		Assert.Equal(expected, items.Any(i => (string)i["label"] == "UniqueUtil" && (string)i["command"]?["command"] == "emmy.auto.require"));
	}

	private sealed class PhasedInput(Task ready, Task done, long boundary) : MemoryStream
	{
		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
		{
			if (Position == boundary)
			{
				await ready.WaitAsync(ct);
			}
			if (Position < boundary)
			{
				buffer = buffer[..(int)Math.Min(buffer.Length, boundary - Position)];
			}
			var count = await base.ReadAsync(buffer, ct);
			if (count == 0)
			{
				await done.WaitAsync(ct);
			}
			return count;
		}
	}

	private sealed class PhaseOutput(TaskCompletionSource ready, TaskCompletionSource done) : MemoryStream
	{
		public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
		{
			await base.WriteAsync(buffer, ct);
			if (buffer.Span[0] == '{' && JsonNode.Parse(buffer.Span)?["params"] is JsonObject p && (int?)p["remaining"] == 0)
			{
				((bool)p["incremental"] ? done : ready).TrySetResult();
			}
		}
	}

	[Theory]
	[InlineData("local counter = 42\nreturn 1", 1)]
	[InlineData("return 'changed'", 2)]
	public async Task BackgroundDiagnosticStopsAtUnchangedInterface(string text, int expected)
	{
		await File.WriteAllTextAsync(Path.Combine(root.FullName, "middle.lua"), "local x = require('main')\nreturn 7");
		await File.WriteAllTextAsync(Path.Combine(root.FullName, "last.lua"), "return require('middle')");
		var init = Init();
		init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
		var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var start = new MemoryStream();
		using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
		foreach (var msg in new[] { init, Ready(), OpenMain("return 1"), Message("luaAnalyzer/startDiagnostics", null, new {}) })
		{
			await LspIo.WriteMessageAsync(start, msg, limit.Token);
		}
		using var input = new PhasedInput(ready.Task, done.Task, start.Length);
		using var output = new PhaseOutput(ready, done);
		start.WriteTo(input);
		await LspIo.WriteMessageAsync(input, Message("textDocument/didChange", null, new { textDocument = new { uri = MainUri, version = 2 }, contentChanges = new[] { new { text } } }), limit.Token);
		input.Position = 0;
		await server.RunAsync(input, output, limit.Token);
		output.Position = 0;
		var reports = new List<JsonNode>();
		while (await LspIo.ReadMessageAsync(output, limit.Token) is string raw)
		{
			if (JsonNode.Parse(raw)?["params"] is JsonObject p && (bool?)p["incremental"] == true && (int?)p["remaining"] == 0)
			{
				reports.Add(p);
			}
		}
		Assert.Equal(expected, (int)Assert.Single(reports)["completed"]);
	}

	[Theory]
	[InlineData("local =", true)]
	[InlineData("return 42", false)]
	public async Task BackgroundDiagnosticVersionAndUnopenedFiles(string text, bool broken)
	{
		var disk = Path.Combine(root.FullName, "unopened.lua");
		await File.WriteAllTextAsync(disk, "local =");
		var init = Init();
		init.Params["clientInfo"] = new JsonObject { ["name"] = "Visual Studio Code" };
		var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
		using var input = new IdleInput(release.Task);
		using var output = new DeadlineOutput(release, "\"remaining\":0");
		using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
		var edit = Message("textDocument/didChange", null, new { textDocument = new { uri = MainUri, version = 2 }, contentChanges = new[] { new { text } } });
		foreach (var message in new[] { init, Ready(), OpenMain("return 1"), edit, Message("luaAnalyzer/startDiagnostics", null, new {}), Message("luaAnalyzer/colorPalette", 98, new {}) })
		{
			await LspIo.WriteMessageAsync(input, message, limit.Token);
		}
		input.Position = 0;
		await server.RunAsync(input, output, limit.Token);
		output.Position = 0;
		var messages = new List<JsonNode>();
		while (await LspIo.ReadMessageAsync(output, limit.Token) is string raw)
		{
			messages.Add(JsonNode.Parse(raw));
		}
		Assert.Contains(messages, m => m["result"]?["legend"] != null);
		var reports = messages.Where(m => (string)m["method"] == "luaAnalyzer/diagnostics").Select(m => m["params"]).ToList();
		Assert.Contains(reports, r => (int?)r["remaining"] == 0 && (int?)r["failed"] == 0);
		Assert.Contains(reports, r => (string)r["uri"] == new Uri(disk).AbsoluteUri && r["items"].AsArray().Count > 0);
		var main = Assert.Single(reports, r => (string)r["uri"] == MainUri);
		Assert.Equal(2, (int)main["version"]);
		Assert.Equal(broken, main["items"].AsArray().Count > 0);
	}
}
