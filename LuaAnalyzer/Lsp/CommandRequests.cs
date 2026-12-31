using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private bool _applyEdits;

	private static JsonObject EditsFor(string uri, JsonArray edits)
	{
		return edits.Count == 0 ? new() : new JsonObject { ["changes"] = new JsonObject { [uri] = edits, }, };
	}

	private static JsonObject InsertAt(string uri, string text, int offset, string value)
	{
		var range = ToRange(text, new(offset, 0));
		return EditsFor(uri, new(JsonSerializer.SerializeToNode(new { range, newText = value, }, LspJson.Options)));
	}

	private JsonNode CommandEdit(JsonNode request)
	{
		if (!IsString(request?["command"], out var command) || request["arguments"] is not JsonArray args)
		{
			throw new JsonException();
		}

		string Arg(int i)
		{
			return i < args.Count && IsString(args[i], out var value) ? value : throw new JsonException();
		}

		string Key(int i)
		{
			var key = Arg(i);
			if (key.Length == 0 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')))
			{
				throw new JsonException();
			}

			return key;
		}

		if (command == "emmy.add.doctag")
		{
			return ConfigEdit(args.Count > 1 ? Arg(1) : null, "doc", "knownTags", Key(0));
		}

		if (command == "emmy.disable.code" && Arg(0) == "project")

		{
			return ConfigEdit(args.Count > 1 && IsString(args[1], out var origin) ? origin : null, "diagnostics", "disable", Key(3));
		}

		var uri     = Arg(command == "emmy.disable.code" ? 1 : 0);
		var service = ServiceFor(uri);
		if (service?.Workspace.FindFile(UriToPath(uri)) is not { Model: not null, } file)
		{
			throw new JsonException();
		}

		var text    = file.Text;
		var newline = text.Contains("\r\n") ? "\r\n" : "\n";
		var first   = text.StartsWith("#!", StringComparison.Ordinal) ? text.IndexOf('\n') + 1 : 0;
		if (command == "emmy.fix.format")
		{
			_service = service;
			var parameters = new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = uri, }, };
			if (args.Count > 1)
			{
				parameters["options"] = args[1]?.DeepClone();
			}

			return EditsFor(uri, FormatDocument(parameters).AsArray());
		}

		if (command == "emmy.disable.code")
		{
			var code   = Key(3);
			var action = Arg(0);
			if (action == "file")
			{
				return InsertAt(uri, text, first, $"---@diagnostic disable: {code}{newline}");
			}

			if (action != "line" || args[2] is not JsonObject range || range["start"]?["line"] is not JsonValue n || !n.TryGetValue<int>(out var line) || line < 0)
			{
				throw new JsonException();
			}

			var lines = text.Split('\n');
			if (line >= lines.Length)
			{
				throw new JsonException();
			}

			var start  = LineIndex.Parse(text).GetOffset(line, 0, text);
			var indent = new string(lines[line].TakeWhile(c => c is ' ' or '\t').ToArray());
			return InsertAt(uri, text, start, $"{indent}---@diagnostic disable-next-line: {code}{newline}");
		}

		if (command != "emmy.auto.require" || args.Count != 5)
		{
			throw new JsonException();
		}

		var module = service.Workspace.FindFile(UriToPath(Arg(1)) ?? throw new JsonException());
		if (module == null || module == file || string.IsNullOrEmpty(module.ModuleName) || service.Workspace.FindModule(module.ModuleName) != module)
		{
			throw new JsonException();
		}

		if (!module.Model.Builder.CanImport(service.Workspace, file.Path, module.Path))
		{
			return new JsonObject();
		}

		var member = Arg(4);
		var name   = member.Length == 0 ? Arg(3) : member;
		var check  = LuaParser.Parse("local " + name + " = 1");
		if (name.Length == 0 || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') ||
			!check.Root.DescendantsAndSelf().Any(n => n.SyntaxKind == LuaSyntaxKind.LocalName && n.NameText() == name))
		{
			throw new JsonException();
		}

		if (args[2]?.Deserialize<Position>(LspJson.Options) is not { } pos)
		{
			throw new JsonException();
		}

		var offset = ToOffset(text, pos);
		if (file.Model.RootScope.InnermostAt(offset).Lookup(name) is { Kind: SymbolKind.Local or SymbolKind.Param, })
		{
			return new JsonObject();
		}

		var block = file.Model.SyntaxTree.Root.FirstChild(LuaSyntaxKind.Block);
		if (block != null)

		{
			foreach (var statement in block.ChildNodes())
			{
				if (statement.Start >= offset)
				{
					break;
				}

				if (statement.SyntaxKind != LuaSyntaxKind.LocalStat || !statement.ChildNodes().Any(c => c.SyntaxKind == LuaSyntaxKind.RequireCallExpr))
				{
					continue;
				}

				var end = text.IndexOf('\n', Math.Max(statement.Start, statement.End - 1));
				if (end >= 0 && end < offset)
				{
					first = end + 1;
				}
			}
		}

		var settings = service.Workspace.Config;
		var loader   = settings.AutoRequireFunction;
		foreach (var part in loader.Split('.'))

		{
			if (part.Length == 0 || part.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') ||
				LuaParser.Parse($"local {part} = 1", service.Workspace.ParserConfig).HasSyntaxErrors)

			{
				throw new JsonException();
			}
		}

		var path = module.ModuleName.Replace(".", settings.AutoRequireSeparator);
		if (path.Any(char.IsControl))
		{
			throw new JsonException();
		}

		path = path.Replace("\\", "\\\\").Replace("\"", "\\\"");
		var suffix = member.Length == 0 ? "" : "." + member;
		return InsertAt(uri, text, first, $"local {name} = {loader}(\"{path}\"){suffix}{newline}");
	}

	private JsonObject ConfigEdit(string origin, string section, string key, string value)
	{
		if (_clientId == "vscode")
		{
			throw new JsonException("VS Code settings are compiled into AnalyzerConfig.cs.");
		}

		var root = origin == null ? _projects.Count == 1 ? _projects.Keys.Single() : null : Owner(UriToPath(origin), _projects.Keys);
		if (root == null)
		{
			throw new JsonException();
		}

		var path    = ProjectConfig.Find(root) ?? Path.Combine(root, ".emmyrc.json");
		var uri     = PathToUri(path);
		var literal = JsonSerializer.Serialize(value);
		if (!_openDocs.TryGetValue(uri, out var text))
		{
			if (!File.Exists(path))
			{
				var content = $"{{\n  \"{section}\": {{ \"{key}\": [{literal}] }}\n}}\n";
				var create  = new JsonObject { ["kind"] = "create", ["uri"] = uri, };
				var edit = new JsonObject
				{
					["textDocument"] = new JsonObject { ["uri"] = uri, ["version"] = null, },
					["edits"]        = InsertAt(uri, "", 0, content)["changes"][uri].DeepClone(),
				};
				return new() { ["documentChanges"] = new JsonArray(create, edit), };
			}

			text = File.ReadAllText(path);
		}

		// Insert at the opening delimiter so comments and trailing commas survive a JSONC edit.
		var bytes   = Encoding.UTF8.GetBytes(text);
		var options = new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, AllowDuplicateProperties = false, };
		var config  = JsonNode.Parse(bytes, documentOptions: options) as JsonObject ?? throw new JsonException();
		var reader  = new Utf8JsonReader(bytes, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, });
		reader.Read();
		var delimiter = (int)reader.BytesConsumed;

		JsonObject Add(string payload, bool comma)
		{
			return InsertAt(uri, text, Encoding.UTF8.GetCharCount(bytes.AsSpan(0, delimiter)), payload + (comma ? ", " : ""));
		}

		var target = config;
		if (config.ContainsKey(section))
		{
			target = config[section] as JsonObject ?? throw new JsonException();
			Seek(ref reader, section);
			delimiter = (int)reader.BytesConsumed;
		}
		else if (config.ContainsKey(section + "." + key))
		{
			key = section + "." + key;
		}
		else
		{
			return Add($"\"{section}\": {{\"{key}\": [{literal}]}}", config.Count > 0);
		}

		if (!target.ContainsKey(key))
		{
			return Add($"\"{key}\": [{literal}]", target.Count > 0);
		}

		if (target[key] is not JsonArray values)
		{
			throw new JsonException();
		}

		if (values.Any(x => IsString(x, out var s) && s == value))
		{
			return new();
		}

		Seek(ref reader, key);
		delimiter = (int)reader.BytesConsumed;
		return Add(literal, values.Count > 0);
	}

	private static void Seek(ref Utf8JsonReader reader, string key)
	{
		while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
		{
			var matches = reader.ValueTextEquals(key);
			reader.Read();
			if (matches)
			{
				return;
			}

			reader.Skip();
		}

		throw new JsonException();
	}
}
