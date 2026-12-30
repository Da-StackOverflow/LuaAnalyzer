using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
	internal InlayHint EnumHint(LuaType type, SyntaxNode arg)
	{
		if (arg.SyntaxKind != LiteralExpr || Constant(arg.ChildTokens().FirstOrDefault()) is not { } value)
		{
			return null;
		}

		if (type is NullableType nullable)
		{
			type = nullable.Inner;
		}

		if (type is not NamedType named)
		{
			return null;
		}

		var e = _enums.FirstOrDefault(t => t.Name == named.Name) ?? _globals?.FindEnum(named.Name);
		if (e == null || !e.ConstantNames.TryGetValue(value, out var member))
		{
			return null;
		}

		var label = $"{e.Name}.{member}";
		return new() { Offset = arg.End, Kind = 2, Label = label, Tooltip = $"{label} = {arg.GetText()}", };
	}

	private readonly Dictionary<(int Start, Point Context), (int Table, long Key, int End)> _indexUses = [];

	private void RecordIndexHint(SyntaxNode node, State state)
	{
		var parts = Operands(node).Take(2).ToArray();
		if (parts.Length != 2 || parts[1].SyntaxKind != LiteralExpr || parts[1].FirstToken(TkInt) is not { } token)
		{
			return;
		}

		_indexUses.Remove((node.Start, _flowPoint));
		if (long.TryParse(token.Text, out var key) && TableIdentity(parts[0], state) is int table)

		{
			_indexUses[(node.Start, _flowPoint)] = (table, key, token.End);
		}
	}

	internal IEnumerable<InlayHint> IndexHints()
	{
		if (_indexUses.Count == 0)
		{
			yield break;
		}

		var root    = _tree.Root;
		var text    = root.GetText();
		var aliases = new Dictionary<(int Table, long Key), string>();
		var fields = root.DescendantsAndSelf().Where(n => n.SyntaxKind == TableFieldAssign)
						 .Select(n => (Node: n, Key: KeyToken(n), Value: Operands(n).LastOrDefault())).Where(f => f.Key != null && f.Value != null).ToArray();
		foreach (var comment in root.DescendantsAndSelf().Where(n => n.SyntaxKind == Comment))
		{
			var attribute = comment.DescendantsAndSelf().FirstOrDefault(n => n.SyntaxKind == DocAttributeUse && n.FirstChild(TypeName)?.NameText() == "index_alias");
			var literal   = attribute?.FirstChild(DocAttributeCallArgList)?.FirstChild(LiteralExpr);
			if (Constant(literal?.ChildTokens().FirstOrDefault()) is not string alias || string.IsNullOrWhiteSpace(alias))
			{
				continue;
			}

			var field = fields.Where(f => f.Value.End <= comment.Start).OrderByDescending(f => f.Value.End).FirstOrDefault();
			if (field.Node == null || !Trailing(text[field.Value.End..comment.Start]))
			{
				field = fields.Where(f => f.Key.Start >= comment.End).OrderBy(f => f.Key.Start).FirstOrDefault();
				if (field.Node == null || text[comment.End..field.Key.Start].Trim() != "[")
				{
					continue;
				}
			}

			if (field.Key.TokenKind == TkInt && long.TryParse(field.Key.Text, out var key))
			{
				aliases[(field.Node.Parent.Start, key)] = alias;
			}
		}

		foreach (var group in _indexUses.Values.GroupBy(u => u.End))
		{
			var names = group.Select(u => aliases.GetValueOrDefault((u.Table, u.Key))).Distinct().ToArray();
			if (names.Length == 1 && names[0] != null)

			{
				yield return new() { Offset = group.Key, Kind = 1, Label = ": " + names[0], Tooltip = $"[{group.First().Key}] {names[0]}", };
			}
		}

		static bool Trailing(string gap)
		{
			return gap.IndexOfAny(['\r', '\n',]) < 0 && gap.Trim() is "" or "," or ";";
		}
	}
}
