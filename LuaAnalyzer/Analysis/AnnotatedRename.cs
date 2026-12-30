using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class LanguageService
{
	private static void AddRename(WorkspaceEdit edit, string path, SourceRange range, string replacement)
	{
		path ??= "";
		if (!edit.Changes.TryGetValue(path, out var changes))
		{
			edit.Changes[path] = changes = [];
		}

		if (!changes.Any(x => x.Range == range))
		{
			changes.Add(new() { FilePath = path, Range = range, NewText = replacement, });
		}
	}

	private static WorkspaceEdit RenameIntegerIndex(SemanticModel model, string text, int offset, string path, string replacement)
	{
		if (!replacement.All(char.IsAsciiDigit) || !long.TryParse(replacement, out var number))
		{
			return null;
		}

		var sites = new List<(int Owner, SourceRange Key, long Number)>();
		var root  = model.SyntaxTree.Root;
		foreach (var node in root.Descendants())
		{
			if (node.SyntaxKind is not (IndexExpr or TableFieldAssign or DocTagField))
			{
				continue;
			}

			var left = node.ChildTokens().FirstOrDefault(t => t.Text == "[");
			if (left == null)
			{
				continue;
			}

			var start = left.End;
			while (start < node.End && char.IsWhiteSpace(text[start]))
			{
				start++;
			}

			var end = start;
			while (end < node.End && char.IsAsciiDigit(text[end]))
			{
				end++;
			}

			if (!long.TryParse(text.AsSpan(start, end - start), out var key))
			{
				continue;
			}

			var close = end;
			while (close < node.End && char.IsWhiteSpace(text[close]))
			{
				close++;
			}

			if (close >= node.End || text[close] != ']')
			{
				continue;
			}

			int? owner = null;
			if (node.SyntaxKind == IndexExpr && node.ChildNodes().FirstOrDefault() is { SyntaxKind: NameExpr, } receiver)

			{
				owner = model.ResolveNameAt(receiver.Start)?.Range.Start;
			}
			else if (node.SyntaxKind == TableFieldAssign && node.Parent?.Parent is { SyntaxKind: LocalStat, } decl && decl.ChildrenOfKind(LocalName).Count() == 1)

			{
				owner = decl.FirstChild(LocalName)?.FirstToken(TkName)?.Start;
			}
			else if (node.SyntaxKind == DocTagField)

			{
				owner = root.Descendants().FirstOrDefault(n => n.SyntaxKind == LocalStat && n.Start >= node.End && model.Builder.FindLeadingDocs(n).Any(d => d.Start <= node.Start && node.End <= d.End))?.FirstChild(LocalName)?.FirstToken(TkName)?.Start;
			}

			if (owner.HasValue)
			{
				sites.Add((owner.Value, new(start, end - start), key));
			}
		}

		var hit = sites.FirstOrDefault(s => s.Key.Start <= offset && offset <= s.Key.End);
		if (hit.Key.End == 0 || sites.Any(s => s.Owner == hit.Owner && s.Number == number && number != hit.Number))
		{
			return null;
		}

		var edit = new WorkspaceEdit();
		foreach (var site in sites.Where(s => s.Owner == hit.Owner && s.Number == hit.Number))
		{
			AddRename(edit, path, site.Key, replacement);
		}

		return edit;
	}

	private WorkspaceEdit RenameAnnotatedSymbol(SemanticModel model, string text, int offset, string path, string replacement)
	{
		var root = model.SyntaxTree.Root;

		static bool At(SyntaxToken token, int pos)
		{
			return token != null && token.Start <= pos && pos <= token.End;
		}

		var edit = new WorkspaceEdit();
		foreach (var fn in root.Descendants().Where(n => n.SyntaxKind is LocalFuncStat or FuncStat))
		{
			var args = fn.FirstChild(ClosureExpr)?.FirstChild(ParamList);
			if (args == null)
			{
				continue;
			}

			foreach (var doc in model.Builder.FindLeadingDocs(fn).SelectMany(d => d.ChildrenOfKind(DocTagParam)))
			{
				var name = doc.FirstToken(TkName);
				if (name == null)
				{
					continue;
				}

				var param = args.ChildrenOfKind(ParamName).Select(p => p.FirstToken(TkName)).FirstOrDefault(t => t?.Text == name.Text);
				if (param == null || (!At(name, offset) && !At(param, offset) && !(offset >= fn.Start && offset < fn.End && model.ResolveNameAt(offset)?.Range.Start == param.Start)))
				{
					continue;
				}

				var refs = FindReferencesInModel(model, text, param.Start, path, replacement);
				if (refs.Count == 0)
				{
					return null;
				}

				foreach (var loc in refs)
				{
					AddRename(edit, loc.FilePath, loc.Range, replacement);
				}

				AddRename(edit, path, name.Range, replacement);
				return edit;
			}
		}

		static IEnumerable<SyntaxToken> Names(SyntaxNode tree)
		{
			return tree.Descendants().Where(n => n.SyntaxKind is DocTagClass or DocTagEnum or DocTagAlias or DocTagInterface or TypeName or TypeGeneric).Select(n => n.FirstToken(TkName)).Where(t => t != null);
		}

		static string Prefix(SyntaxNode tree)
		{
			return tree.Descendants().FirstOrDefault(n => n.SyntaxKind == DocTagNamespace)?.FirstToken(TkName) is { } ns ? ns.Text + "." : "";
		}

		var token = Names(root).FirstOrDefault(t => At(t, offset));
		if (token != null)
		{
			var prefix = Prefix(root);
			if (!Names(root).Any(t => t.Parent.SyntaxKind is DocTagClass or DocTagEnum or DocTagAlias or DocTagInterface && t.Text == token.Text))
			{
				return null;
			}

			var full = prefix + token.Text;
			foreach (var (tree, file) in Workspace.Files.Where(f => f.Model != null && !CommandInputs.Paths.Equals(f.Path, path)).Select(f => (f.Model.SyntaxTree.Root, f.Path)).Prepend((root, path)))
			{
				var local = Prefix(tree);
				foreach (var name in Names(tree))
				{
					if (name.Text == full)
					{
						AddRename(edit, file, name.Range, prefix + replacement);
					}
					else if (local == prefix && name.Text == token.Text)
					{
						AddRename(edit, file, name.Range, replacement);
					}
				}
			}

			return edit;
		}

		var members = new List<(string Owner, SyntaxToken Key)>();
		foreach (var fn in root.Descendants().Where(n => n.SyntaxKind == FuncStat))
		{
			var receiver = fn.FirstChild(IndexExpr)?.FirstChild(NameExpr);
			if (receiver == null || !fn.FirstChild(IndexExpr).ChildTokens().Any(t => t.Text == ":"))
			{
				continue;
			}

			var owner = model.ResolveNameAt(receiver.Start)?.Range.Start.ToString() ?? receiver.GetText();
			foreach (var index in fn.Descendants().Where(n => n.SyntaxKind == IndexExpr && n.ChildNodes().FirstOrDefault()?.GetText() == "self"))

			{
				if (index.FirstToken(TkName) is { } key && model.ResolveNameAt(index.Start)?.Kind is null or SymbolKind.Param)
				{
					members.Add((owner, key));
				}
			}
		}

		var selected = members.FirstOrDefault(m => At(m.Key, offset));
		if (selected.Key == null || members.Count(m => m.Owner == selected.Owner && m.Key.Text == selected.Key.Text) < 2)
		{
			return null;
		}

		foreach (var m in members.Where(m => m.Owner == selected.Owner && m.Key.Text == selected.Key.Text))
		{
			AddRename(edit, path, m.Key.Range, replacement);
		}

		return edit;
	}
}
