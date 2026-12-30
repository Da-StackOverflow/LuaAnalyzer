using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Serialization;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

internal static class StandardLocales
{
	private static string Guard(string text)
	{
		var hash = 0xcbf29ce484222325;
		foreach (var b in Encoding.UTF8.GetBytes(text))
		{
			hash = unchecked((hash ^ b) * 0x100000001b3UL);
		}

		return hash.ToString("x16");
	}

	private sealed record Block(int First, int End, string Symbol, string Version, string Anchor);

	private static string Payload(string line)
	{
		return line.TrimStart()[3..].TrimStart();
	}

	private static List<Block> Collect(string[] lines, HashSet<int> comments)
	{
		var blocks  = new List<Block>();
		var mapping = new Dictionary<string, string>();
		for (var i = 0; i < lines.Length;)
		{
			var begin = i;
			while (i < lines.Length && comments.Contains(i) && lines[i].TrimStart().StartsWith("---", StringComparison.Ordinal))
			{
				i++;
			}

			if (begin == i)
			{
				i++;
				continue;
			}

			var raw    = string.Join('\n', lines[begin..i]);
			var anchor = lines.Skip(i).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim() ?? "";
			var decl   = Regex.Match(i < lines.Length ? lines[i].Trim() : "", @"^(local\s+)?(?:function\s+([\w.:]+)\s*\(|([\w.]+)\s*=)");
			var tag    = Regex.Match(raw,                                     @"(?m)^[ \t]*---\s*@(class|alias|enum)\s+(?:\([^)]*\)\s*)?([\w.*]+)");
			var symbol = decl.Success ? decl.Groups[2].Value + decl.Groups[3].Value : tag.Groups[2].Value;
			if (symbol.Length == 0)
			{
				continue;
			}

			if (decl.Success && !decl.Groups[1].Success && tag.Groups[1].Value == "class")
			{
				mapping[symbol] = tag.Groups[2].Value;
			}

			var version = Regex.Replace(Regex.Match(raw, @"(?m)^[ \t]*---\s*@version[ \t]+(.+)$").Groups[1].Value, @"\s+", "");
			blocks.Add(new(begin, i, symbol, version, anchor));
		}

		for (var i = 0; i < blocks.Count; i++)
		{
			var block  = blocks[i];
			var symbol = block.Symbol;
			var first  = symbol.Split('.')[0];
			if (mapping.TryGetValue(first, out var mapped))
			{
				symbol = mapped + symbol[first.Length..];
			}

			blocks[i] = block with { Symbol = symbol.Replace(':', '.'), };
		}

		foreach (var group in blocks.Select((b, i) => (b, i)).GroupBy(x => x.b.Symbol).Where(g => g.Count() > 1))
		{
			var number = 0;
			var used   = new Dictionary<string, int>();
			foreach (var (b, i) in group)
			{
				var suffix = b.Version.Length > 0 ? "@" + b.Version : "@@" + (++number);
				var n      = used[suffix] = used.GetValueOrDefault(suffix) + 1;
				blocks[i] = b with { Symbol = b.Symbol + suffix + (n > 1 ? "@@" + n : ""), };
			}
		}

		return blocks;
	}

	private static List<object> Analyze(string text, Dictionary<string, string> english, TextWriter log)
	{
		var original       = text;
		var lines          = Regex.Split(text, "\r\n|\n|\r");
		var physicalStarts = new int[lines.Length];
		var row            = 0;
		foreach (Match m in Regex.Matches(original, "\r\n|\n|\r"))
		{
			physicalStarts[++row] = m.Index + m.Length;
		}

		text = string.Join('\n', lines);
		var starts = new int[lines.Length];
		for (var i = 1; i < lines.Length; i++)
		{
			starts[i] = starts[i - 1] + lines[i - 1].Length + 1;
		}

		int Row(int offset)
		{
			var i = Array.BinarySearch(starts, offset);
			return i >= 0 ? i : ~i - 1;
		}

		int Bytes(int row, int col)
		{
			return Encoding.UTF8.GetByteCount(lines[row].AsSpan(0, col));
		}

		var comments     = new LuaLexer(text, ParserConfig.Default.LexerConfig).Tokenize().Where(t => t.Kind == LuaTokenKind.TkShortComment).Select(t => Row(t.Range.Start)).ToHashSet();
		var descriptions = LuaParser.Parse(text).Root.Descendants().Where(n => n.SyntaxKind == LuaSyntaxKind.DocDescription).GroupBy(n => Row(n.Start)).ToDictionary(g => g.Key, g => g.First().Start - starts[g.Key]);
		var result       = new List<object>();
		foreach (var block in Collect(lines, comments))
		{
			int begin   = block.First, end = block.End;
			var entries = new List<object[]>();
			var indent  = lines[begin][..(lines[begin].Length - lines[begin].TrimStart().Length)];

			void Add(string suffix, string selector, int a, int col, int b, int last, string value, bool doc = false, string prefix = "")
			{
				value = value.Trim();
				if (value.Length == 0)
				{
					return;
				}

				var key = block.Symbol + suffix;
				if (!english.TryAdd(key, value))
				{
					log.WriteLine("Conflicting key: " + key);
					return;
				}

				var slice = original[(physicalStarts[a] + col)..(physicalStarts[b] + last)];
				var entry = new List<object> { key, selector, doc ? "doc" : "tail", new[] { a, Bytes(a, col), b, Bytes(b, last), }, Guard(slice), };
				if (prefix.Length > 0)
				{
					entry.Add(prefix);
				}

				entries.Add(entry.ToArray());
			}

			bool Tag(int i)
			{
				return Payload(lines[i]).StartsWith('@') || Payload(lines[i]).StartsWith('|');
			}

			void Paragraph(int a, int b, string suffix, string selector)
			{
				var value = string.Join('\n', lines[a..b].Select(l => l.TrimStart()[3..]).Select(l => l.StartsWith(' ') ? l[1..] : l));
				Add(suffix, selector, a, 0, b < end ? b : b - 1, b < end ? 0 : lines[b - 1].Length, value, true, indent);
			}

			var    ret     = 0;
			string context = "", suffix = "", selector = "";
			var    main    = false;
			for (var j = begin; j < end; j++)
			{
				var raw  = lines[j];
				var line = Payload(raw);
				if (!Tag(j))
				{
					var first = j;
					while (j + 1 < end && !Tag(j + 1))
					{
						j++;
					}

					if (selector.Length > 0)
					{
						Paragraph(first, j + 1, suffix, selector);
					}
					else if (!main)
					{
						Paragraph(first, j + 1, "", "d");
						main = true;
					}

					continue;
				}

				suffix = selector = "";
				if (line.StartsWith('|'))
				{
					var literal = Regex.Match(line, """^\|[+>\-]?\s*(?:["'`]([^"'`]+)["'`]|([^\s#]+))\s*#""");
					if (!literal.Success)
					{
						continue;
					}

					var id       = literal.Groups[1].Value + literal.Groups[2].Value;
					var isReturn = context == "return";
					var column   = raw.IndexOf('#', raw.Length - line.Length + literal.Length - 1) + 1;
					Add(isReturn ? $".return.{ret}.{id}" : ".item." + id, isReturn ? $"ri:{ret}:{id}" : "i:" + id, j, column, j, raw.Length, raw[column..], false, " ");
					continue;
				}

				var tag = Regex.Match(line, @"^@(\w+)\b(?:\s+(?:(?:private|public|protected|package)\s+)?([\w.]+))?");
				context = tag.Groups[1].Value;
				var name = tag.Groups[2].Value;
				if (context == "param" && name == "...")
				{
					continue;
				}

				if (context == "param")
				{
					suffix   = ".param." + name;
					selector = "p:" + name;
				}
				else if (context == "field")
				{
					suffix   = ".field." + name;
					selector = "f:" + name;
				}
				else if (context == "return")
				{
					ret++;
					suffix   = ".return." + ret;
					selector = "r:" + ret;
				}
				else
				{
					continue;
				}

				if (!descriptions.TryGetValue(j, out var col) || col < raw.IndexOf('@') + tag.Length)
				{
					continue;
				}

				var content = raw[col..];
				Add(suffix, selector, j, col, j, raw.Length, content.TrimStart('#', '@'), false, "");
				selector = "";
			}

			if (entries.Count == 0)
			{
				continue;
			}

			var guard = lines[begin..end].Select(Payload).Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0);
			var group = new Dictionary<string, object>();
			if (!string.IsNullOrEmpty(block.Anchor))
			{
				group["a"] = block.Anchor;
			}

			group["g"] = guard;
			group["r"] = new[] { begin, Bytes(begin, indent.Length), end - 1, Bytes(end - 1, lines[end - 1].Length), };
			group["e"] = entries;
			result.Add(group);
		}

		return result;
	}

	private static string Locale(Dictionary<string, string> english, Dictionary<string, string> translations)
	{
		var yaml = new StringBuilder();
		foreach (var (key, source) in english)
		{
			var name = "'" + key.Replace("'", "''") + "'";
			if (!translations.TryGetValue(key, out var value) || string.IsNullOrWhiteSpace(value))
			{
				foreach (var line in source.Split('\n'))
				{
					yaml.Append("# ").Append(line).Append('\n');
				}

				yaml.Append(name).Append(": \"\"\n\n");
			}
			else
			{
				yaml.Append(name).Append(value.EndsWith('\n') ? ": |\n" : ": |-\n");
				foreach (var line in value.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'))
				{
					yaml.Append("  ").Append(line).Append('\n');
				}

				yaml.Append('\n');
			}
		}

		return yaml.Length == 0 ? "{}\n" : yaml.ToString();
	}

	public static void Export(string source, string dest, string locales, TextWriter log, bool upstream = false)
	{
		if (Directory.Exists(dest) || File.Exists(dest))
		{
			throw new IOException("Expected a new output directory");
		}

		if (locales != null && !Directory.Exists(locales))
		{
			throw new DirectoryNotFoundException(locales);
		}

		var yaml    = new SerializerBuilder().Build();
		var read    = new DeserializerBuilder().WithDuplicateKeyChecking().Build();
		var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false, };
		var files   = Directory.GetFiles(source, "*.lua", options).Order(StringComparer.Ordinal).ToArray();
		if (files.Length == 0)
		{
			throw new IOException("No Lua sources");
		}

		var outputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var file in files)
		{
			string relative = Path.GetRelativePath(source, file).Replace('\\', '/'), module = relative[..^4];
			if (module.Split('/').Any(p => p is "" or "." or ".."))
			{
				throw new IOException("Invalid module path");
			}

			var old          = locales == null ? null : Path.Combine(locales, module, "zh_CN.yaml");
			var translations = File.Exists(old) ? read.Deserialize<Dictionary<string, string>>(File.ReadAllText(old)) ?? new() : new();
			var english      = new Dictionary<string, string>();
			var blocks       = Analyze(File.ReadAllText(file), english, log);
			var missing      = english.Where(p => string.IsNullOrWhiteSpace(translations.GetValueOrDefault(p.Key))).ToDictionary();

			void Emit(string name, string data)
			{
				outputs.Add(Path.Combine(module, name + ".yaml"), data);
			}

			Emit("meta",  yaml.Serialize(new { v = 2, f = relative, b = upstream && blocks.Count == 0 ? null : blocks, }));
			Emit("zh_CN", Locale(english, translations));
			if (!upstream)
			{
				Emit("en",      yaml.Serialize(english));
				Emit("missing", yaml.Serialize(missing));
			}

			log.WriteLine($"{relative}: {english.Count} keys, {missing.Count} missing");
		}

		string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dest)), stage = root + ".stage-" + Guid.NewGuid().ToString("N");
		Directory.CreateDirectory(stage);
		try
		{
			foreach (var (file, content) in outputs)
			{
				var path = Path.Combine(stage, file);
				Directory.CreateDirectory(Path.GetDirectoryName(path));
				File.WriteAllText(path, content);
			}

			SitePublication.Publish(stage, root);
		}
		catch
		{
			if (Directory.Exists(stage))
			{
				Directory.Delete(stage, true);
			}

			throw;
		}
	}
}
