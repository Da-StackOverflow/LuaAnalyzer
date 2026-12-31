using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private bool _structure;
	private sealed record EntrySite(string Name, int Kind, SourceRange Selection, SourceRange Body, string Container = "");
	private readonly ConditionalWeakTable<SemanticModel, List<EntrySite>> _luaSites = new();
	private readonly ConditionalWeakTable<ProtoIndex.Document, LineIndex> _protoLines = new();

	private static Range SiteRange(LineIndex lines, string text, SourceRange span)
	{
		Position At(int offset)
		{
			var (line, column) = lines.GetLineCol(Math.Min(offset, text.Length), text) ?? (0, 0);
			return new Position { Line = line, Character = column };
		}
		return new Range { Start = At(span.Start), End = At(span.End) };
	}

	private static int ProtoKind(string kind) => kind switch
	{
		"message" => 5, "enum" => 10, "value" => 22, "service" => 11, "rpc" => 6, "oneof" => 19, _ => 8
	};

	private static List<EntrySite> LuaSites(SemanticModel model)
	{
		var list = new List<EntrySite>();
		var starts = new HashSet<int>();
		var block = model.SyntaxTree.Root.FirstChild(LuaSyntaxKind.Block);
		if (block != null)
		{
			foreach (var node in block.ChildNodes())
			{
				if (node.SyntaxKind is not (LuaSyntaxKind.FuncStat or LuaSyntaxKind.LocalFuncStat or LuaSyntaxKind.AssignStat or LuaSyntaxKind.LocalStat) || node.FirstChild(LuaSyntaxKind.ClosureExpr) == null)
				{
					continue;
				}
				var name = node.ChildNodes().FirstOrDefault(n => n.SyntaxKind is LuaSyntaxKind.IndexExpr or LuaSyntaxKind.NameExpr or LuaSyntaxKind.LocalName);
				if (name?.FirstToken(LuaTokenKind.TkName) is not { } token)
				{
					continue;
				}
				var label = name.GetText().Trim();
				if (label.Length > 0 && starts.Add(token.Start))
				{
					list.Add(new(label, name.SyntaxKind == LuaSyntaxKind.IndexExpr ? 6 : 12, token.Range, node.Range));
				}
			}
		}
		foreach (var s in model.RootScope.Symbols)
		{
			if (s.Syntax != null && !string.IsNullOrWhiteSpace(s.Name) && starts.Add(s.Range.Start))
			{
				var body = s.Syntax.Parent?.SyntaxKind is LuaSyntaxKind.LocalStat or LuaSyntaxKind.LocalFuncStat or LuaSyntaxKind.FuncStat or LuaSyntaxKind.AssignStat ? s.Syntax.Parent.Range : s.Range;
				list.Add(new(s.Name, s.Type is FunctionType ? 12 : 13, s.Range, body));
			}
		}
		foreach (var c in model.Classes)
		{
			var end = c.Fields.Select(f => f.Range.End).Append(c.Range.End).Max();
			var start = c.Fields.Select(f => f.Range.Start).Append(c.Range.Start).Min();
			list.Add(new(c.Name, 5, c.Range, new SourceRange(start, end - start)));
			foreach (var field in c.Fields)
			{
				list.Add(new(field.Name, 8, field.Range, field.Range, c.Name));
			}
		}
		list.AddRange(model.Enums.Select(e => new EntrySite(e.Name, 10, e.Range, e.Range)));
		list.AddRange(model.Aliases.Select(a => new EntrySite(a.Name, 26, a.Range, a.Range)));
		return list;
	}

	private JsonNode LuaOutline(LuaFile file)
	{
		var result = new List<DocumentSymbolDto>();
		var classes = new Dictionary<string, DocumentSymbolDto>();
		foreach (var site in _luaSites.GetValue(file.Model, LuaSites).OrderBy(s => s.Body.Start).ThenByDescending(s => s.Body.Length))
		{
			if (string.IsNullOrWhiteSpace(site.Name))
			{
				continue;
			}
			var item = new DocumentSymbolDto { Name = site.Name, Kind = site.Kind, Range = SiteRange(file.Lines, file.Text, site.Body), SelectionRange = SiteRange(file.Lines, file.Text, site.Selection) };
			if (site.Kind == 5)
			{
				classes[site.Name] = item;
			}
			if (classes.TryGetValue(site.Container, out var parent))
			{
				(parent.Children ??= []).Add(item);
			}
			else
			{
				result.Add(item);
			}
		}
		return JsonSerializer.SerializeToNode(result, LspJson.Options);
	}

	private JsonNode SearchStructure(string query)
	{
		var result = new JsonArray();
		if (string.IsNullOrWhiteSpace(query))
		{
			return result;
		}
		var hits = new List<(int Rank, string Name, int Kind, string Path, string Container, SourceRange Span, LuaFile Lua, ProtoIndex.Document Proto)>();
		void Match(string name, int kind, string container, SourceRange selection, LuaFile lua, ProtoIndex.Document proto)
		{
			if (string.IsNullOrEmpty(name))
			{
				return;
			}
			var at = name.IndexOf(query, StringComparison.OrdinalIgnoreCase);
			if (at < 0 && query.Contains('.') && container.Length > 0 && (container + "." + name).Contains(query, StringComparison.OrdinalIgnoreCase))
			{
				at = 1;
			}
			if (at >= 0)
			{
				hits.Add((at > 0 ? 2 : name.Length == query.Length ? 0 : 1, name, kind, lua?.Path ?? proto.Path, container, selection, lua, proto));
			}
		}
		foreach (var service in _projects.Values.Distinct())
		{
			foreach (var file in service.Workspace.Files)
			{
				_requestToken.ThrowIfCancellationRequested();
				if (file.Model == null || file.CompactData && !file.HasDetails)
				{
					continue;
				}
				foreach (var item in _luaSites.GetValue(file.Model, LuaSites))
				{
					Match(item.Name, item.Kind, item.Container, item.Selection, file, null);
				}
			}
		}
		lock (_proto)
		{
			foreach (var doc in _proto.IndexedDocuments(_projects.Keys.ToArray()))
			{
				_requestToken.ThrowIfCancellationRequested();
				foreach (var site in doc.Sites)
				{
					if (site.Kind is not ("use" or "import"))
					{
						Match(site.Name, ProtoKind(site.Kind), site.Scope, site.Range, null, doc);
					}
				}
			}
		}
		foreach (var h in hits.OrderBy(h => h.Rank).ThenBy(h => h.Name.Length).ThenBy(h => h.Name, StringComparer.Ordinal).Take(500))
		{
			_requestToken.ThrowIfCancellationRequested();
			var lines = h.Lua?.Lines ?? _protoLines.GetValue(h.Proto, d => LineIndex.Parse(d.Text));
			var location = new { uri = PathToUri(h.Path), range = SiteRange(lines, h.Lua?.Text ?? h.Proto.Text, h.Span) };
			result.Add(JsonSerializer.SerializeToNode(new { name = h.Name, kind = h.Kind, containerName = h.Container, location }, LspJson.Options));
		}
		return result;
	}

	private JsonNode ProtoStructure(ProtoIndex.Document file, bool folding)
	{
		var lines = _protoLines.GetValue(file, d => LineIndex.Parse(d.Text));
		var stack = new Stack<(int Start, int Owner)>();
		var ends = new Dictionary<int, int>();
		var folds = new JsonArray();
		var owner = -1;
		var keyword = false;
		void Fold(int start, int end, string kind = null)
		{
			var span = SiteRange(lines, file.Text, new SourceRange(start, end - start));
			if (span.End.Line > span.Start.Line)
			{
				folds.Add(new JsonObject { ["startLine"] = span.Start.Line, ["endLine"] = span.End.Line, ["kind"] = kind });
			}
		}
		foreach (var token in ProtoIndex.Lex(file.Text))
		{
			_requestToken.ThrowIfCancellationRequested();
			var word = token.Value;
			if (word.StartsWith('/'))
			{
				if (folding && word.StartsWith("/*", StringComparison.Ordinal))
				{
					Fold(token.Index, token.Index + token.Length, "comment");
				}
				continue;
			}
			if (keyword)
			{
				owner = token.Index;
			}
			keyword = word is "message" or "enum" or "service" or "oneof" or "rpc";
			if (word == "{")
			{
				stack.Push((token.Index, owner));
				owner = -1;
			}
			else if (word == "}" && stack.TryPop(out var open))
			{
				ends[open.Owner] = token.Index + 1;
				if (folding)
				{
					Fold(open.Start, token.Index + 1);
				}
			}
			else if (word == ";")
			{
				owner = -1;
			}
		}
		if (folding)
		{
			return folds;
		}
		var symbols = new List<DocumentSymbolDto>();
		var parents = new Stack<(int End, DocumentSymbolDto Node)>();
		foreach (var s in file.Sites)
		{
			if (s.Kind is "import" or "use")
			{
				continue;
			}
			while (parents.Count > 0 && parents.Peek().End <= s.Range.Start)
			{
				parents.Pop();
			}
			var end = ends.GetValueOrDefault(s.Range.Start, s.Range.End);
			var item = new DocumentSymbolDto { Name = s.Name, Kind = ProtoKind(s.Kind), SelectionRange = SiteRange(lines, file.Text, s.Range), Range = SiteRange(lines, file.Text, new SourceRange(s.Range.Start, end - s.Range.Start)) };
			(parents.Count > 0 ? (parents.Peek().Node.Children ??= []) : symbols).Add(item);
			if (end > s.Range.End)
			{
				parents.Push((end, item));
			}
		}
		return JsonSerializer.SerializeToNode(symbols, LspJson.Options);
	}
}
