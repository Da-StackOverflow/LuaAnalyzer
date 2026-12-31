using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace LuaAnalyzer.Analysis;

public static partial class ApiDocumentation
{
	// Serialize declared settings rather than the resolved search paths and internal diagnostic defaults.
	private static JsonObject DocumentConfig(AnalyzerConfig config, object settings)
	{
		var result = JsonSerializer.SerializeToNode(settings).AsObject();
		result["runtime"]                             = JsonNode.Parse("""{"version":"LuaLatest","requireLikeFunction":[],"frameworkVersions":[],"extensions":[],"requirePattern":[],"nonstandardSymbol":[],"special":{}}""");
		result["workspace"]                           = JsonNode.Parse("""{"ignoreDir":[],"ignoreGlobs":[],"library":[],"packages":[],"workspaceRoots":[],"preloadFileSize":0,"encoding":"utf-8","moduleMap":[],"reindexDuration":5000,"enableReindex":false}""");
		result["diagnostics"]["disable"]              = new JsonArray();
		result["diagnostics"]["enables"]              = new JsonArray();
		result["diagnostics"]["severity"]             = new JsonObject();
		result["strict"]["docBaseConstMatchBaseType"] = true;
		result["signature"]                           = new JsonObject { ["detailSignatureHelper"] = true, };
		result["references"]["fuzzySearch"]           = true;
		result["references"]["shortStringSearch"]     = false;
		result["resource"]                            = new JsonObject { ["paths"]       = new JsonArray(), };
		result["codeAction"]                          = new JsonObject { ["insertSpace"] = null, };
		result["hover"]["customDetail"]               = null;
		result["doc"]["privateName"]                  = new JsonArray();
		result["doc"]["syntax"]                       = "md";
		result["format"]                              = new JsonObject { ["externalTool"] = null, ["externalToolRangeFormat"] = null, ["useDiff"] = false, };

		void Set(string group, string key, JsonNode val)
		{
			if (result[group] is JsonObject section && section.ContainsKey(key))
			{
				section[key] = val?.DeepClone();
			}
		}

		if (config.SourceSettings != null)
		{
			foreach (var (key, value) in config.SourceSettings)
			{
				var dot = key.IndexOf('.');
				if (dot > 0)
				{
					Set(key[..dot], key[(dot + 1)..], value);
				}
				else if (value is JsonObject group)
				{
					foreach (var (field, node) in group)
					{
						Set(key, field, node);
					}
				}
			}
		}

		return result;
	}

	// Site templates also consume signature and optional-field information not present in the wire format.
	private static JsonObject ProjectItem(object value, SourceNotes source, bool site, string[] moduleNotes = null)
	{
		var root = JsonSerializer.SerializeToNode(value).AsObject();

		void Visit(JsonObject entry, string[] docs = null)
		{
			var loc = entry["loc"];
			if (loc is JsonArray locations)
			{
				loc = locations.FirstOrDefault();
			}

			docs ??= loc?["line"] is { } line ? source.BeforeLine(line.GetValue<int>() - 1) : [];
			var kind        = entry["type"]?.ToString();
			var description = entry["description"]?.ToString();
			if (kind == "class" && !string.IsNullOrEmpty(description))

			{
				description = Regex.Replace(description.ReplaceLineEndings("\n"), @"(?m)^[ \t]*---[ ]?", "");
			}

			description          ??= SourceNotes.Description(docs);
			entry["description"] =   string.IsNullOrWhiteSpace(description) ? null : description;
			if (entry["visibility"]?.ToString() is null or "public")
			{
				entry["visibility"] = docs.FirstOrDefault(x => x is "@private" or "@protected" or "@package")?[1..];
			}

			var deprecated = docs.FirstOrDefault(x => x == "@deprecated" || x.StartsWith("@deprecated "));
			entry["deprecated"] = deprecated != null || entry["deprecated"]?.GetValue<bool>() == true;
			var reason = deprecated?[11..].Trim() ?? entry["deprecation_reason"]?.ToString();
			entry["deprecation_reason"] = string.IsNullOrEmpty(reason) ? null : reason;
			var tags = new JsonArray();
			foreach (var tag in docs.Where(x => x.StartsWith("@see ") || x.StartsWith("@source ")))
			{
				var split = tag.IndexOf(' ');
				tags.Add(new JsonObject { ["tag_name"] = tag[1..split], ["content"] = tag[(split + 1)..].Trim(), });
			}

			entry["tag_content"] = tags.Count == 0 ? null : tags;
			if (kind == "alias")
			{
				entry["members"] ??= new JsonArray();
			}

			if (kind == "enum")
			{
				entry["generics"] ??= new JsonArray();
			}

			if (kind == "field")
			{
				entry["literal"] ??= null;
				entry["typ"]     ??= entry["literal"]?.ToString() ?? "unknown";
			}

			if (entry["members"] is JsonArray members)
			{
				foreach (var member in members)
				{
					Visit(member.AsObject());
				}
			}

			if (entry["returns"] is JsonArray returns)
			{
				var rows = docs.Where(d => d.StartsWith("@return ")).ToArray();
				for (var i = 0; i < returns.Count; i++)
				{
					var tag   = rows.ElementAtOrDefault(i)?.Split('#')[0].Trim() ?? "";
					var match = Regex.Match(tag, @"^@return\s+\S+\s+([\p{L}_]\w*)$");
					returns[i]["name"] = match.Success ? match.Groups[1].Value : null;
				}
			}

			if (entry["is_meth"]?.GetValue<bool>() == true && entry["params"] is JsonArray { Count: > 0, } parameters && parameters[0]["name"]?.ToString() == "self")
			{
				parameters.RemoveAt(0);
			}

			if (site)
			{
				return;
			}

			foreach (var key in new[] { "is_interface", "indexers", "operators", "signature", "optional", "return_variants", })
			{
				entry.Remove(key);
			}

			if (kind == "fn")
			{
				entry.Remove("typ");
			}

			if (entry["params"] is JsonArray args)
			{
				foreach (var arg in args)
				{
					arg.AsObject().Remove("optional");
					arg.AsObject().Remove("vararg");
				}
			}

			if (entry["generics"] is JsonArray vars)
			{
				foreach (var item in vars)
				{
					item.AsObject().Remove("default");
				}
			}
		}

		Visit(root, moduleNotes);
		return root;
	}
}
