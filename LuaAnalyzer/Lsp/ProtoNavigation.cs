using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private readonly ProtoIndex _proto = new();
	private JsonNode _protoCapabilities;

	private static string ProtoPath(string uri)
	{
		return uri?.EndsWith(".proto", StringComparison.OrdinalIgnoreCase) == true && UriToPath(uri) is { } path ? Path.GetFullPath(path) : null;
	}

	private async Task RegisterProtoAsync()
	{
		var registrations = new List<object>();
		var selector = new[] { new { scheme = "file", pattern = "**/*.proto" } };
		void Add(string method, object options)
		{
			registrations.Add(new { id = "proto-" + method, method, registerOptions = options });
		}

		foreach (var feature in new[] { "definition", "references", "hover", "documentSymbol" })
		{
			if (_protoCapabilities?[feature]?["dynamicRegistration"]?.GetValue<bool>() == true)
			{
				Add("textDocument/" + feature, new { documentSelector = selector });
			}
		}
		if (_protoCapabilities?["semanticTokens"]?["dynamicRegistration"]?.GetValue<bool>() == true)
		{
			Add("textDocument/semanticTokens", new
			{
				documentSelector = selector, full = true, range = false,
				legend = new { tokenTypes = ProtoLegend, tokenModifiers = Array.Empty<string>() },
			});
		}
		if (_protoCapabilities?["synchronization"]?["dynamicRegistration"]?.GetValue<bool>() == true)
		{
			Add("textDocument/didOpen", new { documentSelector = selector });
			Add("textDocument/didChange", new { documentSelector = selector, syncKind = 2 });
			Add("textDocument/didClose", new { documentSelector = selector });
		}
		if (_dynamicWatch && registrations.Count > 0)
		{
			Add(WatchMethod, new { watchers = new[] { new { globPattern = "**/*.proto", kind = 7 } } });
		}
		if (registrations.Count > 0)
		{
			await LspIo.WriteMessageAsync(_output, new()
			{
				Id = "proto-registration", Method = "client/registerCapability",
				Params = JsonSerializer.SerializeToNode(new { registrations }),
			}, CancellationToken.None);
		}
	}

	private JsonNode ProtoRequest(RpcMessage msg, string path)
	{
		lock (_proto)
		{
			var file = _proto.Get(path);
			if (file == null)
			{
				return null;
			}
			var roots = _projects.Keys.ToArray();
			if (msg.Method == "textDocument/semanticTokens/full")
			{
				return ProtoColors(file, roots);
			}
			var indices = new Dictionary<string, LineIndex>(CommandInputs.Paths);
			Range Span(ProtoIndex.Document doc, SourceRange span)
			{
				if (!indices.TryGetValue(doc.Path, out var lines))
				{
					indices[doc.Path] = lines = LineIndex.Parse(doc.Text);
				}
				var a = lines.GetLineCol(span.Start, doc.Text) ?? (0, 0);
				var b = lines.GetLineCol(span.End, doc.Text) ?? a;
				return new() { Start = new() { Line = a.Item1, Character = a.Item2 }, End = new() { Line = b.Item1, Character = b.Item2 } };
			}
			JsonNode Location(ProtoIndex.Document doc, SourceRange span) => JsonSerializer.SerializeToNode(new LocationDto { Uri = PathToUri(doc.Path), Range = Span(doc, span) }, LspJson.Options);
			if (_structure && msg.Method is "textDocument/documentSymbol" or "textDocument/foldingRange")
			{
				return ProtoStructure(file, msg.Method == "textDocument/foldingRange");
			}
			if (msg.Method == "textDocument/documentSymbol")
			{
				var symbols = new JsonArray();
				foreach (var s in file.Sites.Where(s => s.Kind is not ("use" or "import")))
				{
					var kind = s.Kind switch { "message" => 11, "enum" => 10, "value" => 22, "service" => 11, "rpc" => 6, _ => 8 };
					symbols.Add(new JsonObject { ["name"] = s.Name, ["kind"] = kind, ["containerName"] = s.Scope, ["location"] = Location(file, s.Range) });
				}
				return symbols;
			}
			if (msg.Params?["position"]?.Deserialize<Position>(LspJson.Options) is not { } position)
			{
				return null;
			}
			var offset = ToOffset(file.Text, position);
			var site = file.Sites.FirstOrDefault(s => s.Range.Start <= offset && offset < s.Range.End);
			if (site == null)
			{
				return null;
			}
			var (target, symbol) = _proto.Resolve(file, site, roots);
			if (target == null)
			{
				return null;
			}
			if (msg.Method == "textDocument/definition")
			{
				return DefinitionResult(Location(target, symbol?.Range ?? SourceRange.Empty));
			}
			if (msg.Method == "textDocument/hover" && symbol != null)
			{
				var name = symbol.Scope.Length == 0 ? symbol.Name : symbol.Scope + "." + symbol.Name;
				var label = symbol.Kind switch { "field" => symbol.Detail + " " + name, "value" => name + " = " + symbol.Detail, _ => symbol.Kind + " " + name };
				return JsonSerializer.SerializeToNode(new { contents = new { kind = _hoverFormat, value = _hoverFormat == "markdown" ? "```protobuf\n" + label + "\n```" : label } });
			}
			if (msg.Method is "textDocument/documentHighlight" or "textDocument/prepareRename" or "textDocument/rename")
			{
				if (symbol == null || site.Range.Length < symbol.Name.Length)
				{
					return null;
				}
				var highlight = msg.Method == "textDocument/documentHighlight";
				var qualified = symbol.Scope.Length == 0 ? symbol.Name : symbol.Scope + "." + symbol.Name;
				if (!highlight && (symbol.Kind is not ("message" or "enum") || target.Types.GetValueOrDefault(qualified) != symbol))
				{
					return null;
				}
				var leaf = new SourceRange(site.Range.End - symbol.Name.Length, symbol.Name.Length);
				if (msg.Method == "textDocument/prepareRename")
				{
					return offset < leaf.Start ? null : JsonSerializer.SerializeToNode(Span(file, leaf), LspJson.Options);
				}
				var replacement = (string)msg.Params["newName"];
				if (!highlight && (offset < leaf.Start || string.IsNullOrEmpty(replacement) || !char.IsAsciiLetter(replacement[0]) ||
					replacement.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') || replacement == symbol.Name ||
					replacement is "message" or "enum" or "service" or "rpc" or "import" or "package" or "syntax" or "option" or "oneof" or "map" or "repeated" or "optional" or "required" or "string" or "bytes" or "bool" or "float" or "double" or "int32" or "int64" or "uint32" or "uint64" or "sint32" or "sint64" or "fixed32" or "fixed64" or "sfixed32" or "sfixed64"))
				{
					return null;
				}
				var edits = new WorkspaceEditDto();
				var marks = new JsonArray();
				void Add(ProtoIndex.Document doc, SourceRange source)
				{
					if (highlight)
					{
						marks.Add(JsonSerializer.SerializeToNode(new { range = Span(doc, source), kind = 1 }, LspJson.Options));
						return;
					}
					var uri = PathToUri(doc.Path);
					if (!edits.Changes.TryGetValue(uri, out var list))
					{
						edits.Changes[uri] = list = new();
					}
					list.Add(new TextEditDto { Range = Span(doc, source), NewText = replacement });
				}
				if (!highlight || file == target)
				{
					Add(target, symbol.Range);
				}
				IEnumerable<ProtoIndex.Document> documents = highlight ? [file] : _proto.Documents(roots, file);
				foreach (var doc in documents)
				{
					_requestToken.ThrowIfCancellationRequested();
					foreach (var use in doc.Sites)
					{
						if (!highlight && use.Kind is not ("use" or "import") && use.Scope == symbol.Scope && use.Name == replacement)
						{
							return null;
						}
						if (use.Kind != "use" || !use.Name.Contains(symbol.Name, StringComparison.Ordinal))
						{
							continue;
						}
						var (owner, resolved) = _proto.Resolve(doc, use, roots);
						if (owner != target || resolved == null)
						{
							continue;
						}
						var full = resolved.Scope.Length == 0 ? resolved.Name : resolved.Scope + "." + resolved.Name;
						if (full != qualified && !full.StartsWith(qualified + ".", StringComparison.Ordinal))
						{
							continue;
						}
						var index = qualified.Length - symbol.Name.Length - (full.Length - use.Name.Length);
						if (index < 0)
						{
							continue;
						}
						var start = use.Range.Start + index;
						if (use.Range.Length != use.Name.Length || !doc.Text.AsSpan(start, symbol.Name.Length).SequenceEqual(symbol.Name))
						{
							return null;
						}
						Add(doc, new SourceRange(start, symbol.Name.Length));
					}
				}
				return highlight ? marks : JsonSerializer.SerializeToNode(edits, LspJson.Options);
			}
			if (msg.Method != "textDocument/references")
			{
				return null;
			}
			var result = new JsonArray();
			if (symbol != null && msg.Params["context"]?["includeDeclaration"]?.GetValue<bool>() == true)
			{
				result.Add(Location(target, symbol.Range));
			}
			foreach (var doc in _proto.Documents(roots, file))
			{
				_requestToken.ThrowIfCancellationRequested();
				foreach (var use in doc.Sites)
				{
					if (symbol == null ? use.Kind != "import" : use.Kind != "use" || !use.Name.EndsWith(symbol.Name, StringComparison.Ordinal))
					{
						continue;
					}
					if (_proto.Resolve(doc, use, roots) == (target, symbol))
					{
						result.Add(Location(doc, use.Range));
					}
				}
			}
			return result;
		}
	}
}
