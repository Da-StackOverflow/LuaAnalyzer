using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LuaAnalyzer.Analysis;

internal static partial class HtmlSite
{
	// Compile the two upstream page templates once per export, before inserting API data.
	private static string CompilePage(string layout, string folder, string name, string fallback)
	{
		string Load(string file)
		{
			if (folder == null || !File.Exists(Path.Combine(folder, file)))
			{
				return UpstreamData.Read("template/html/" + file);
			}

			var path = Path.Combine(folder, file);
			if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
			{
				throw new IOException("Linked template: " + path);
			}

			return MarkdownSite.ExpandIncludes(folder, File.ReadAllText(path));
		}

		if (folder != null && File.Exists(Path.Combine(folder, "base.html")) && !File.Exists(Path.Combine(folder, name)))
		{
			return fallback;
		}

		var child = Load(name);
		if (!Regex.IsMatch(child, """^\s*\{%\s*extends\s+["']base\.html["']\s*%\}"""))
		{
			throw new FormatException("Expected extends base.html in " + name);
		}

		var macros = new Dictionary<string, (string[] Args, string Body)>();
		foreach (Match import in Regex.Matches(child, """\{%\s*import\s+["'](macros\.html)["']\s+as\s+(\w+)\s*%\}"""))

		{
			foreach (Match macro in Regex.Matches(Load(import.Groups[1].Value), @"(?s)\{%\s*macro\s+(\w+)\(([^)]*)\)\s*%\}(.*?)\{%\s*endmacro\s*%\}", RegexOptions.None, TimeSpan.FromSeconds(1)))

			{
				macros[import.Groups[2].Value + "::" + macro.Groups[1].Value] = (macro.Groups[2].Value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), macro.Groups[3].Value);
			}
		}

		var block     = new Regex(@"(?s)\{%\s*block\s+(title|content|sidebar|toc)\s*%\}(.*?)\{%\s*endblock(?:\s+\1)?\s*%\}", RegexOptions.None, TimeSpan.FromSeconds(2));
		var overrides = new Dictionary<string, string>();
		foreach (Match b in block.Matches(child))

		{
			if (!overrides.TryAdd(b.Groups[1].Value, b.Groups[2].Value))
			{
				throw new FormatException("Duplicate block in " + name);
			}
		}

		var frame  = block.Replace(layout, b => overrides.TryGetValue(b.Groups[1].Value, out var body) ? body.Replace("{{ super() }}", b.Groups[2].Value) : b.Groups[2].Value);
		var budget = 16000000;
		return Regex.Replace(frame, @"\{\{\s*(\w+::\w+)\(([^)]*)\)\s*\}\}", call =>
		{
			if (!macros.TryGetValue(call.Groups[1].Value, out var macro))
			{
				throw new FormatException("Unknown HTML macro: " + call.Groups[1].Value);
			}

			var args = new Dictionary<string, string>();
			foreach (var arg in call.Groups[2].Value.Split(',', StringSplitOptions.RemoveEmptyEntries))
			{
				var pair = arg.Split('=', 2, StringSplitOptions.TrimEntries);
				if (pair.Length != 2 || !macro.Args.Contains(pair[0]) || !Regex.IsMatch(pair[1], """^(?:[\w.]+|"[^"{}]*")$""") || !args.TryAdd(pair[0], pair[1]))
				{
					throw new FormatException("Invalid macro argument: " + arg);
				}
			}

			if (args.Count != macro.Args.Length || args.Values.Any(v => v.Length > 256) || (budget -= macro.Body.Length) < 0)
			{
				throw new FormatException("Invalid macro expansion");
			}

			// Only substitute names in expression positions, never in literal HTML.
			return Regex.Replace(macro.Body, @"(\{\{\s*|\{%\s*if\s+|\{%\s*for\s+\w+\s+in\s+)(\w+)", m => m.Groups[1].Value + args.GetValueOrDefault(m.Groups[2].Value, m.Groups[2].Value));
		}, RegexOptions.None, TimeSpan.FromSeconds(2));
	}

	private static JsonObject NavigationModel(List<Page> pages)
	{
		var nav = new JsonObject();
		foreach (var category in new[] { "type", "module", "global", })
		{
			var items     = new JsonArray();
			var groups    = new JsonArray();
			var selection = pages.Where(p => (p.Kind is "module" or "global" ? p.Kind : "type") == category).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase);
			foreach (var group in selection.GroupBy(p => p.Name.Length > 0 && char.IsAsciiLetter(p.Name[0]) ? char.ToUpperInvariant(p.Name[0]).ToString() : "#").OrderBy(g => g.Key == "#" ? "~" : g.Key, StringComparer.Ordinal))
			{
				var entries = new JsonArray();
				foreach (var p in group)
				{
					var item = new JsonObject { ["name"] = p.Name, ["short_name"] = p.Name, ["href"] = p.Href, ["kind"] = p.Kind, ["kind_letter"] = p.Kind[..1].ToUpperInvariant(), };
					items.Add(item);
					entries.Add(item.DeepClone());
				}

				groups.Add(new JsonObject { ["letter"] = group.Key, ["anchor"] = group.Key == "#" ? "num" : group.Key, ["items"] = entries, });
			}

			nav[category + "s"]       = items;
			nav[category + "_groups"] = groups;
		}

		return nav;
	}

	private static JsonObject PageModel(Page page, string title, Func<string, string> typeText, HashSet<JsonNode> trusted)
	{
		JsonNode Html(string value)
		{
			var node = JsonValue.Create(value);
			trusted.Add(node);
			return node;
		}

		JsonObject Describe(JsonNode item, bool member)
		{
			var doc       = item.DeepClone().AsObject();
			var signature = item["signature"] ?? item;
			var name      = item["name"]?.ToString() ?? "";
			doc["short_name"] = name.Split('.').Last();
			if (!member && name.Contains('.') && doc["namespace"] == null)
			{
				doc["namespace"] = name[..name.LastIndexOf('.')];
			}

			if (item["description"] is { } description)
			{
				doc["description"] = Html(DocMarkdown.Render(description.ToString()));
			}

			doc["deprecated"] = item["deprecated"]?.GetValue<bool>() == true ? item["deprecation_reason"]?.ToString() ?? "Deprecated" : null;
			var display       = (item["literal"] ?? item["typ"])?.ToString();
			var signatureText = (member ? H(name) + ": " : "") + typeText(display);
			doc["display"] = signatureText.Length == 0 ? null : Html("<pre class=\"signature\"><code>" + signatureText + "</code></pre>");
			if (item["bases"] is JsonArray bases)
			{
				doc["supers"] = Html(string.Join(", ", bases.Select(b => typeText(b.ToString()))));
			}

			if (signature["overloads"] is JsonArray overloads)
			{
				doc["overloads"] = new JsonArray(overloads.Select(o => Html(typeText(o.ToString()))).ToArray());
			}

			foreach (var key in new[] { "params", "returns", })

			{
				if (signature[key] is JsonArray values)
				{
					var rows = new JsonArray();
					foreach (var v in values)
					{
						rows.Add(new JsonObject { ["name"] = v["name"]?.DeepClone(), ["description"] = v["desc"] is { } detail ? Html(DocMarkdown.Render(detail.ToString())) : null, ["type_html"] = Html(typeText(v["typ"]?.ToString())), });
					}

					doc[key] = rows;
				}
			}

			return doc;
		}

		var result = Describe(page.Item, false);
		result["kind"]        = page.Kind;
		result["kind_letter"] = page.Kind[..1].ToUpperInvariant();
		result["title"]       = page.Name + " – " + title;
		var methods = new JsonArray();
		var fields  = new JsonArray();
		if (page.Item["members"] is JsonArray members)

		{
			foreach (var m in members)
			{
				(m["type"]?.ToString() == "fn" ? methods : fields).Add(Describe(m, true));
			}
		}

		result["methods"] = methods;
		result["fields"]  = fields;
		return result;
	}
}
