using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private readonly Dictionary<string, int> _versions = new(StringComparer.OrdinalIgnoreCase);

	private IEnumerable<(LanguageService Service, string Uri, SemanticModel Model)> OwnedDocuments()
	{
		foreach (var service in _projects.Values.Distinct())

		{
			foreach (var file in service.Workspace.Files.OrderBy(f => f.Path, StringComparer.Ordinal))
			{
				_requestToken.ThrowIfCancellationRequested();
				var uri = PathToUri(file.Path);
				if (file.Model != null && ServiceFor(uri) == service)
				{
					yield return (service, uri, file.Model);
				}
			}
		}
	}

	private JsonNode ResolveNavigation(string method, JsonNode args)
	{
		if (args is not JsonObject original || original["range"] is not JsonObject range ||
			original["data"] is not JsonObject data || !IsString(data["uri"], out var uri) || !IsString(data["name"], out _))

		{
			throw new JsonException();
		}

		var lens     = method == "codeLens/resolve";
		var property = lens ? "command" : "target";
		var resolved = (JsonObject)original.DeepClone();
		resolved.Remove(property);
		var service = ServiceFor(uri);
		if (service?.Workspace.FindFile(UriToPath(uri))?.Model == null)
		{
			return resolved;
		}

		var request    = new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri, }, };
		var candidates = lens ? FunctionNavigation("textDocument/codeLens", request) : DocumentLinks(request);
		foreach (var candidate in candidates.AsArray())
		{
			_requestToken.ThrowIfCancellationRequested();
			if (!JsonNode.DeepEquals(candidate["range"], range) || !JsonNode.DeepEquals(candidate["data"], data))
			{
				continue;
			}

			resolved[property] = candidate[property].DeepClone();
			break;
		}

		return resolved;
	}

	private JsonNode WorkspaceSymbols(JsonNode args)
	{
		if (!IsString(args?["query"], out var query))
		{
			throw new JsonException();
		}

		if (_structure)
		{
			return SearchStructure(query);
		}
		var comparison = query.Any(char.IsUpper) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
		var globals    = new JsonArray();
		var types      = new List<JsonNode>();
		var seen       = new HashSet<(LanguageService, string)>();
		foreach (var (service, uri, model) in OwnedDocuments())
		{
			var text = model.SyntaxTree.Root.GetText();

			JsonObject Entry(string name, int kind, SourceRange site, bool deprecated)
			{
				var location = new { uri, range          = ToRange(text, site), };
				var entry    = new JsonObject { ["name"] = name, ["kind"] = kind, ["location"] = JsonSerializer.SerializeToNode(location, LspJson.Options), };
				if (deprecated)
				{
					entry["tags"] = new JsonArray(1);
				}

				return entry;
			}

			foreach (var s in Declarations(model.RootScope))
			{
				_requestToken.ThrowIfCancellationRequested();
				if (s.Kind != SymbolKind.Global || s.Syntax == null || !s.Name.Contains(query, comparison))
				{
					continue;
				}

				var kind = s.Type switch { FunctionType => 12, LiteralType => 14, _ => 13, };
				globals.Add(Entry(s.Name, kind, s.Range, model.Builder.DeprecatedSites.ContainsKey(s.Range.Start)));
			}

			var declarations = model.Classes.Select(c => (c.Name, c.Range)).Concat(model.Aliases.Select(a => (a.Name, a.Range)))
									.Concat(model.Enums.Select(e => (e.Name, e.Range)));
			foreach (var (name, site) in declarations)
			{
				_requestToken.ThrowIfCancellationRequested();
				if (name.Contains(query, comparison) && seen.Add((service, name)))

				{
					types.Add(Entry(name, 5, site, model.Builder.DeprecatedTypes.ContainsKey(name)));
				}
			}
		}

		foreach (var entry in types)
		{
			globals.Add(entry);
		}

		return globals;
	}

	private List<DiagnosticDto> DiagnosticItems(string text, IEnumerable<SemanticDiagnostic> diagnostics)
	{
		return diagnostics.Select(d => new DiagnosticDto
		{
			Range = ToRange(text, d.Range), Code = d.Code, Message = DiagnosticMessages.Render(d, _locale), Severity = (int)d.Severity,
			Data  = d.Code == "preferred-local-alias" && d.Message?.Split('\'') is [_, var alias, ..,] ? new JsonObject { ["preferredAlias"] = alias, } : null,
			Tags  = d.Code switch { "unused" or "unreachable-code" => [1,], "deprecated" => [2,], _ => null, },
		}).ToList();
	}

	private sealed record CachedReport(string Uri, string Id, JsonNode Items);
	private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SemanticModel, CachedReport> _editorReports = new();

	private JsonObject Report(LanguageService service, string uri, SemanticModel model, string previous)
	{
		if (model != null && service.Workspace.LargeEditorWorkspace)
		{
			var cached = _editorReports.GetValue(model, m =>
			{
				var full = BuildReport(service, uri, m, null);
				return new CachedReport(uri, (string)full["resultId"], full["items"]);
			});
			if (cached.Uri == uri)
			{
				return previous == cached.Id
					? new() { ["kind"] = "unchanged", ["resultId"] = cached.Id }
					: new() { ["kind"] = "full", ["resultId"] = cached.Id, ["items"] = cached.Items.DeepClone() };
			}
		}
		return BuildReport(service, uri, model, previous);
	}

	private JsonObject BuildReport(LanguageService service, string uri, SemanticModel model, string previous)
	{
		var text = model is { Diagnostics.Count: > 0 } ? model.SyntaxTree.Root.GetText() : string.Empty;
		var items = model == null || service.Workspace.LibraryOf(UriToPath(uri)) != null ? new() : DiagnosticItems(text, model.Diagnostics);
		var bytes = JsonSerializer.SerializeToUtf8Bytes(new { uri, items, }, LspJson.Options);
		var id    = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
		if (previous == id)
		{
			return new() { ["kind"] = "unchanged", ["resultId"] = id, };
		}

		return new() { ["kind"] = "full", ["resultId"] = id, ["items"] = JsonSerializer.SerializeToNode(items, LspJson.Options), };
	}

	private JsonNode PullDocument(JsonNode args)
	{
		var uri   = (string)args["textDocument"]["uri"];
		var model = _service?.Workspace.FindFile(UriToPath(uri))?.Model;
		if (args["previousResultId"] != null && !IsString(args["previousResultId"], out _))
		{
			throw new JsonException();
		}

		return Report(_service, uri, model, (string)args["previousResultId"]);
	}

	private JsonNode PullWorkspace(JsonNode args)
	{
		var previous = new Dictionary<string, string>(StringComparer.Ordinal);
		if (args?["previousResultIds"] is not (null or JsonArray))
		{
			throw new JsonException();
		}

		if (args?["previousResultIds"] is JsonArray ids)

		{
			foreach (var item in ids)
			{
				if (item is not JsonObject obj || !IsString(obj["uri"], out var uri) || !IsString(obj["value"], out var value))
				{
					throw new JsonException();
				}

				previous[uri] = value;
			}
		}

		var items = new JsonArray();
		foreach (var (service, uri, model) in OwnedDocuments())
		{
			previous.Remove(uri, out var id);
			var report = Report(service, uri, model, id);
			report["uri"]     = uri;
			report["version"] = _versions.TryGetValue(uri, out var version) ? version : null;
			items.Add(report);
		}

		foreach (var uri in previous.Keys)

		{
			items.Add(new JsonObject { ["uri"] = uri, ["version"] = null, ["kind"] = "full", ["items"] = new JsonArray(), });
		}

		return new JsonObject { ["items"] = items, };
	}
}
