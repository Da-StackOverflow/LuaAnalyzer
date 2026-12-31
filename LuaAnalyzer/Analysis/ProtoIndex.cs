using System.Text.RegularExpressions;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

internal sealed class ProtoIndex
{
	internal sealed record Site(string Name, string Scope, SourceRange Range, string Kind, string Detail = "");
	internal sealed record Document(string Path, string Text, List<Site> Sites)
	{
		internal readonly Site[] Imports = Sites.Where(s => s.Kind == "import").ToArray();
		internal readonly Dictionary<string, Site> Types = Sites.Where(s => s.Kind is "message" or "enum")
			.GroupBy(s => Join(s.Scope, s.Name)).ToDictionary(g => g.Key, g => g.Count() == 1 ? g.First() : null);
	}

	internal IEnumerable<Document> IndexedDocuments(string[] roots)
	{
		EnsureIndex(roots, null);
		return _indexed.Values;
	}

	internal IEnumerable<Document> Documents(string[] roots, Document current)
	{
		var paths = new HashSet<string>(_buffers, CommandInputs.Paths);
		if (current != null)
		{
			paths.Add(current.Path);
		}
		var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
		foreach (var root in roots.Where(Directory.Exists))
		{
			paths.UnionWith(Directory.EnumerateFiles(root, "*.proto", options));
		}
		return paths.Select(Get).OfType<Document>();
	}
	private readonly Dictionary<string, Document> _files = new(CommandInputs.Paths);
	private readonly HashSet<string> _buffers = new(CommandInputs.Paths);
	private static readonly Regex Tokens = new("//[^\\r\\n]*|/\\*[\\s\\S]*?(?:\\*/|$)|\"(?:\\\\.|[^\"\\\\])*\"|'(?:\\\\.|[^'\\\\])*'|[A-Za-z_][A-Za-z_0-9]*|[0-9]+|\\S", RegexOptions.CultureInvariant);
	private static string Join(string scope, string name) => scope.Length == 0 ? name : scope + "." + name;

	internal static IEnumerable<Match> Lex(string text)
	{
		return Tokens.Matches(text).Cast<Match>();
	}

	internal static Document Parse(string path, string text)
	{
		var tokens = Tokens.Matches(text).Cast<Match>().Where(m => !m.Value.StartsWith('/') && m.Value != "\uFEFF").ToArray();
		var sites = new List<Site>();
		var scope = "";
		var context = "";
		var stack = new Stack<(string Scope, string Kind)>();
		string Word(int n) => n >= 0 && n < tokens.Length ? tokens[n].Value : "";
		bool Id(int n) => Word(n) is [var first, ..] && (char.IsAsciiLetter(first) || first == '_');
		SourceRange Span(int a, int b) => new(tokens[a].Index, tokens[b].Index + tokens[b].Length - tokens[a].Index);
		string Type(ref int i, bool reference = true)
		{
			var start = i;
			if (Word(i) == ".")
			{
				i++;
			}

			if (!Id(i))
			{
				return "";
			}

			var name = (i == start ? "" : ".") + Word(i++);
			while (Word(i) == "." && Id(i + 1))
			{
				name += "." + Word(i + 1);
				i += 2;
			}

			if (reference && name is not ("double" or "float" or "int32" or "int64" or "uint32" or "uint64" or "sint32" or "sint64" or "fixed32" or "fixed64" or "sfixed32" or "sfixed64" or "bool" or "string" or "bytes"))
			{
				sites.Add(new(name, scope, Span(start, i - 1), "use"));
			}

			return name;
		}

		for (var i = 0; i < tokens.Length;)
		{
			var start = i;
			var word = Word(i++);
			if (word == "}")
			{
				if (stack.TryPop(out var parent))
				{
					(scope, context) = parent;
				}
				continue;
			}
			if (word == ";")
			{
				continue;
			}
			if (word == "package")
			{
				scope = Type(ref i, false);
				continue;
			}
			if (word == "import")
			{
				var pub = Word(i) == "public";
				if (Word(i) is "public" or "weak")
				{
					i++;
				}
				if (Word(i) is ['\"' or '\'', ..] literal && literal.Length >= 2)
				{
					sites.Add(new(literal[1..^1], scope, Span(i, i), "import", pub ? "public" : ""));
					i++;
				}
				continue;
			}
			if (word is "message" or "enum" or "service" or "oneof" or "extend" or "rpc" && Id(i) || word == "extend" && Word(i) == ".")
			{
				var name = Word(i);
				if (word == "extend")
				{
					Type(ref i);
				}
				else
				{
					sites.Add(new(name, scope, Span(i, i), word));
					i++;
				}
				if (word == "rpc")
				{
					while (i < tokens.Length && Word(i) is not (";" or "{" or "}"))
					{
						if (Word(i++) == "(")
						{
							if (Word(i) == "stream")
							{
								i++;
							}
							Type(ref i);
						}
					}
				}
				if (Word(i) == "{")
				{
					stack.Push((scope, context));
					if (word is "message" or "service" or "enum")
					{
						scope = Join(scope, name);
					}
					context = word;
					i++;
				}
				continue;
			}
			if (context == "enum" && Id(start) && Word(i) == "=")
			{
				sites.Add(new(word, scope, Span(start, start), "value", Word(i + 1) == "-" ? "-" + Word(i + 2) : Word(i + 1)));
			}
			else if (context is "message" or "oneof" or "extend" && word is not ("option" or "reserved" or "extensions"))
			{
				var j = word is "optional" or "required" or "repeated" ? i : start;
				if (Word(j) == "map" && Word(j + 1) == "<")
				{
					j += 2;
					Type(ref j);
					if (Word(j) == ",")
					{
						j++;
						Type(ref j);
					}
					if (Word(j) == ">")
					{
						j++;
					}
				}
				else
				{
					Type(ref j);
				}
				if (Id(j) && Word(j + 1) == "=" && j > start)
				{
					sites.Add(new(Word(j), scope, Span(j, j), "field", text[tokens[start].Index..tokens[j].Index].Trim()));
				}
			}
			var depth = 0;
			while (i < tokens.Length && (depth > 0 || Word(i) is not (";" or "}")))
			{
				var token = Word(i++);
				if (token == "{")
				{
					depth++;
				}
				else if (token == "}")
				{
					depth--;
				}
			}
		}
		return new(path, text, sites);
	}

	private string[] _roots;
	private readonly Dictionary<string, List<Document>> _types = new(StringComparer.Ordinal);
	private readonly HashSet<string> _dirty = new(CommandInputs.Paths);
	private readonly Dictionary<string, Document> _indexed = new(CommandInputs.Paths);
	internal int Revision { get; private set; }

	private int _messageRevision = -1;
	private readonly Dictionary<string, (Document File, Site Symbol)> _messages = new(StringComparer.Ordinal);

	internal (Document File, Site Symbol) UniqueMessage(string name, string[] roots)
	{
		EnsureIndex(roots, null);
		if (_messageRevision != Revision)
		{
			_messages.Clear();
			foreach (var doc in _indexed.Values)
			{
				foreach (var site in doc.Sites)
				{
					if (site.Kind == "message" && !_messages.TryAdd(site.Name, (doc, site)))
					{
						_messages[site.Name] = default;
					}
				}
			}
			_messageRevision = Revision;
		}
		return _messages.GetValueOrDefault(name);
	}

	private void Index(Document doc)
	{
		_indexed[doc.Path] = doc;
		foreach (var name in doc.Types.Keys)
		{
			if (!_types.TryGetValue(name, out var entries))
			{
				_types[name] = entries = [];
			}
			entries.Add(doc);
		}
	}

	internal void EnsureIndex(string[] roots, Document current)
	{
		if (_roots == null || !_roots.SequenceEqual(roots, CommandInputs.Paths))
		{
			_types.Clear();
			_indexed.Clear();
			foreach (var doc in Documents(roots, current))
			{
				Index(doc);
			}
			_roots = roots;
			_dirty.Clear();
			Revision++;
		}
		if (_dirty.Count == 0)
		{
			return;
		}
		foreach (var path in _dirty)
		{
			if (_indexed.Remove(path, out var old))
			{
				foreach (var name in old.Types.Keys)
				{
					var entries = _types[name];
					entries.Remove(old);
					if (entries.Count == 0)
					{
						_types.Remove(name);
					}
				}
			}
			if (Get(path) is { } doc)
			{
				Index(doc);
			}
		}
		_dirty.Clear();
		Revision++;
	}

	internal void Update(string path, string text)
	{
		_buffers.Add(path);
		if (!_files.TryGetValue(path, out var file) || file.Text != text)
		{
			_files[path] = Parse(path, text);
			_dirty.Add(path);
		}
	}

	internal void Invalidate(string path, bool close = false)
	{
		if (close)
		{
			_buffers.Remove(path);
		}
		if (!_buffers.Contains(path))
		{
			_files.Remove(path);
			_dirty.Add(path);
		}
	}

	internal Document Get(string path)
	{
		if (_files.TryGetValue(path, out var file))
		{
			return file;
		}
		try
		{
			return File.Exists(path) ? _files[path] = Parse(path, File.ReadAllText(path)) : null;
		}
		catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private Document Import(Document file, string name, string[] roots)
	{
		if (!name.EndsWith(".proto", StringComparison.OrdinalIgnoreCase) || name.Contains(':') || name.Contains('\\') || name.Contains('\0') || name.Split('/').Any(s => s is "" or "." or ".."))
		{
			return null;
		}
		foreach (var root in roots.Prepend(Path.GetDirectoryName(file.Path)))
		{
			if (Get(Path.GetFullPath(Path.Combine(root, name))) is { } imported)
			{
				return imported;
			}
		}
		return null;
	}

	internal (Document File, Site Symbol) Resolve(Document file, Site site, string[] roots)
	{
		if (site.Kind == "import")
		{
			return (Import(file, site.Name, roots), null);
		}
		if (site.Kind != "use")
		{
			return (file, site);
		}
		var visible = new List<Document> { file };
		var seen = new HashSet<string>(CommandInputs.Paths) { file.Path };
		for (var i = 0; i < visible.Count; i++)
		{
			foreach (var item in visible[i].Imports)
			{
				if (item.Kind == "import" && (i == 0 || item.Detail == "public") && Import(visible[i], item.Name, roots) is { } imported && seen.Add(imported.Path))
				{
					visible.Add(imported);
				}
			}
		}
		var scope = site.Name.StartsWith('.') ? "" : site.Scope;
		while (true)
		{
			var key = Join(scope, site.Name.TrimStart('.'));
			(Document File, Site Symbol) hit = default;
			foreach (var doc in visible)
			{
				if (!doc.Types.TryGetValue(key, out var symbol))
				{
					continue;
				}
				if (hit.File != null || symbol == null)
				{
					return default;
				}
				hit = (doc, symbol);
			}
			if (hit.File != null)
			{
				return hit;
			}
			EnsureIndex(roots, file);
			if (_types.TryGetValue(key, out var providers))
			{
				if (providers.Count == 1 && providers[0].Types[key] is { } definition)
				{
					return (providers[0], definition);
				}
				return default;
			}
			if (scope.Length == 0)
			{
				return default;
			}
			scope = scope[..Math.Max(0, scope.LastIndexOf('.'))];
		}
	}
}
