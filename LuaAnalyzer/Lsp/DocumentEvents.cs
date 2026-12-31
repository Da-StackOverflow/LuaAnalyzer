using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private          bool                     _pullDiagnostics, _refreshDiagnostics, _definitionLinks, _parameterOffsets;
	private readonly Dictionary<string, long> _due       = new(StringComparer.OrdinalIgnoreCase);
	private const    string                   ReindexKey = "reindex";

	private void Schedule(string key, ulong ms)
	{
		_due[key] = Environment.TickCount64 + (long)Math.Min(ms, (ulong)int.MaxValue);
	}

	private async Task FlushDue(string key)
	{
		_due.Remove(key);
		if (key == ReindexKey)
		{
			await ReloadAsync();
		}
		else if (_openDocs.ContainsKey(key))
		{
			await PublishDiagnosticsAsync(key);
		}
	}

	private Task RefreshPull()
	{
		return !_pullDiagnostics || !_refreshDiagnostics || !_initialized ? Task.CompletedTask : LspIo.WriteMessageAsync(_output, new() { Id = "refresh-" + Guid.NewGuid().ToString("N"), Method = "workspace/diagnostic/refresh", }, CancellationToken.None);
	}

	private async Task ChangedAsync(string uri, bool opening, bool saving = false)
	{
		if (_background != null)
		{
			QueueDiagnostic(uri);
			return;
		}
		var owner  = ServiceFor(uri);
		var config = owner?.Workspace.Config;
		if (config?.EnableReindex == true && (saving || _due.ContainsKey(ReindexKey)))

		{
			Schedule(ReindexKey, Math.Max(1000UL, config.ReindexDuration));
		}

		if (_pullDiagnostics)
		{
			await RefreshPull();
			return;
		}

		IEnumerable<string> targets = owner?.Workspace.LargeEditorWorkspace == true ? [uri] : _openDocs.Keys;
		foreach (var target in targets)
		{
			if (!opening && ServiceFor(target) != owner)
			{
				continue;
			}

			if (!opening && !saving && _initialized && config?.DiagnosticInterval is > 0)

			{
				Schedule(target, config.DiagnosticInterval);
			}
			else
			{
				_due.Remove(target);
				await PublishDiagnosticsAsync(target);
			}
		}
	}

	private sealed record RenameOffer(string Id, JsonObject Changes, Dictionary<string, string> Sources);

	private bool MatchesSnapshot(string uri, string expected)
	{
		try
		{
			return Doc(uri).Text == expected;
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException)
		{
			return false;
		}
	}

	private RenameOffer _renameOffer;

	private async Task AnswerRename(JsonObject reply)
	{
		var offer = _renameOffer;
		_renameOffer = null;
		if (offer.Sources.Any(entry => !MatchesSnapshot(entry.Key, entry.Value)))
		{
			return;
		}

		if (reply.ContainsKey("error") || reply["result"] is not JsonObject action || !IsString(action["title"], out var title) || title != "Update imports")
		{
			return;
		}

		await LspIo.WriteMessageAsync(_output, new()
		{
			Id     = "imports-" + Guid.NewGuid().ToString("N"), Method = "workspace/applyEdit",
			Params = new JsonObject { ["label"] = "Update Lua imports", ["edit"] = new JsonObject { ["changes"] = offer.Changes, }, },
		}, CancellationToken.None);
	}

	private async Task FilesRenamed(JsonArray files)
	{
		var moves = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var file in files)
		{
			if (file is not JsonObject pair || !IsString(pair["oldUri"], out var a) || !IsString(pair["newUri"], out var b) ||
				!Uri.TryCreate(a, UriKind.Absolute, out var old) || !old.IsFile || !Uri.TryCreate(b, UriKind.Absolute, out var next) || !next.IsFile)
			{
				return;
			}

			if (UriToPath(old.AbsoluteUri) is string from && UriToPath(next.AbsoluteUri) is string to)

			{
				moves[Folder(from)] = Folder(to);
			}
		}

		string Moved(string path)
		{
			path = Folder(path);
			var root = Owner(path, moves.Keys);
			if (moves.TryGetValue(path, out var exact))
			{
				return exact;
			}

			return root == null ? path : Path.Combine(moves[root], Path.GetRelativePath(root, path));
		}

		var changes = new JsonObject();
		var sources = new Dictionary<string, string>();
		if (_applyEdits)
		{
			foreach (var (service, uri, model) in OwnedDocuments())
			{
				var ws    = service.Workspace;
				var text  = model.SyntaxTree.Root.GetText();
				var edits = new JsonArray();
				foreach (var call in model.SyntaxTree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.RequireCallExpr))
				{
					if (model.Builder.ShadowsRequire(call) || SemanticModel.ReadRequireModule(call) is not string name || ws.FindModule(name) is not { } module)
					{
						continue;
					}

					var dest = Moved(module.Path);
					if (dest == Folder(module.Path) || ServiceFor(PathToUri(dest)) != service)
					{
						continue;
					}

					var updated = ws.InferModuleName(dest).Replace(".", ws.Config.AutoRequireSeparator);
					var token   = call.FirstDescendantToken(LuaTokenKind.TkString) ?? call.FirstDescendantToken(LuaTokenKind.TkLongString);
					if (token == null || SemanticModel.UnquoteLuaString(token.Text) != name || string.IsNullOrEmpty(updated) || updated == name)
					{
						continue;
					}

					var quote   = token.Text[0] == '\'' ? "'" : "\"";
					var newText = quote + updated.Replace("\\", "\\\\").Replace(quote, "\\" + quote) + quote;
					edits.Add(JsonSerializer.SerializeToNode(new { range = ToRange(text, token.Range), newText, }, LspJson.Options));
				}

				if (edits.Count > 0)
				{
					var target = PathToUri(Moved(UriToPath(uri)));
					changes[target] = edits;
					sources[target] = text;
				}
			}
		}

		var pending = _openDocs.Where(x => Uri.TryCreate(x.Key, UriKind.Absolute, out var u) && u.IsFile)
							   .Select(x => (Old: x.Key, New: PathToUri(Moved(UriToPath(x.Key))), Text: x.Value, Version: _versions[x.Key]))
							   .Where(x => Folder(UriToPath(x.Old)) != Folder(UriToPath(x.New))).ToArray();
		foreach (var item in pending)
		{
			_openDocs.Remove(item.Old);
			_versions.Remove(item.Old);
			_tokenSnapshots.Remove(item.Old);
			await PublishDiagnosticsAsync(item.Old, true);
		}

		foreach (var item in pending)
		{
			if (_openDocs.TryAdd(item.New, item.Text))
			{
				_versions[item.New] = item.Version;
			}
		}

		await ReloadAsync();
		if (changes.Count == 0)
		{
			return;
		}

		_renameOffer = new("rename-" + Guid.NewGuid().ToString("N"), changes, sources);
		await LspIo.WriteMessageAsync(_output, new()
		{
			Id     = _renameOffer.Id, Method = "window/showMessageRequest",
			Params = JsonSerializer.SerializeToNode(new { type = 3, message = "Update require paths for renamed Lua modules?", actions = new[] { new { title = "Update imports", }, new { title = "Cancel", }, }, }),
		}, CancellationToken.None);
	}
}
