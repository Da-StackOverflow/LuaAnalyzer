using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
	private SyntaxNode StableTableSource(SyntaxNode expr, int end)
	{
		if (expr?.SyntaxKind is TableArrayExpr or TableObjectExpr)
		{
			return expr;
		}

		if (expr?.SyntaxKind != NameExpr || VisibleDeclaration(expr) is not { Kind: SymbolKind.Local, } sym ||
			!StableBetween(sym, sym.Range.End, end) || Initializer(sym) is not { } init || init.Start >= expr.Start)
		{
			return null;
		}

		return init;
	}

	private object ConstantIndex(SyntaxNode key)
	{
		if (key == null)
		{
			return null;
		}

		if (LiteralKey(key) is { } literal)
		{
			return literal;
		}

		if (key.SyntaxKind == NameExpr && VisibleDeclaration(key)?.Type is LiteralType constant)
		{
			return constant.Value;
		}

		if (key.SyntaxKind == IndexExpr && IndexKey(key) is string field &&
			StableTableSource(Operands(key).FirstOrDefault(), key.Start) is { SyntaxKind: TableObjectExpr, } source)
		{
			var entry = source.ChildrenOfKind(TableFieldAssign).LastOrDefault(f => f.FirstToken(TkName)?.Text == field);
			if (entry?.FirstChild(LiteralExpr) is { } val)
			{
				return LiteralKey(val);
			}
		}

		return null;
	}

	private LuaType[] LiteralPairs(SyntaxNode receiver)
	{
		if (StableTableSource(receiver, receiver.Start) is not { SyntaxKind: TableArrayExpr or TableObjectExpr, } source)
		{
			return null;
		}

		var  keys    = new List<LuaType>();
		var  values  = new List<LuaType>();
		long ordinal = 0;
		foreach (var field in source.ChildNodes().Where(f => f.SyntaxKind is TableFieldAssign or TableFieldValue))
		{
			var parts = Operands(field).ToArray();
			var key   = field.SyntaxKind == TableFieldValue ? ++ordinal : parts.Length == 2 ? ConstantIndex(parts[0]) : null;
			if (field.SyntaxKind == TableFieldAssign && (parts.Length != 2 || parts[0].SyntaxKind != IndexExpr))
			{
				return null;
			}

			if (key is not (long or int) || parts.LastOrDefault() is not { SyntaxKind: LiteralExpr, } leaf || LiteralKey(leaf) is not { } value)
			{
				return null;
			}

			keys.Add(new LiteralType(key));
			values.Add(new LiteralType(value));
		}

		return keys.Count == 0 ? null : [LuaType.UnionOf(keys.ToArray()), LuaType.UnionOf(values.ToArray()),];
	}

	private LuaType ProjectLiteralIndex(SyntaxNode table, SyntaxNode index, LuaType receiver, Scope scope)
	{
		if (index.SyntaxKind == NameExpr && receiver is NamedType or GenericType && InferExpr(index, scope) is UnionType domain && domain.Types.All(t => t is LiteralType { Value: string, }))
		{
			var members  = ClassMembers.Resolve(receiver, k => _classByName.GetValueOrDefault(k) ?? _globals?.FindClass(k), FindTypeAlias);
			var selected = domain.Types.Cast<LiteralType>().Select(k => members.FirstOrDefault(m => m.Name == (string)k.Value)).ToArray();
			if (selected.All(f => f != null))
			{
				return LuaType.UnionOf(selected.Select(f => f.Optional ? new NullableType(f.Type) : f.Type).ToArray());
			}
		}

		var source = StableTableSource(table, index.Start);
		if (source?.SyntaxKind == TableObjectExpr && index.SyntaxKind == NameExpr && (receiver is ObjectType || receiver.Equals(LuaType.Table)))
		{
			var key    = ConstantIndex(index);
			var values = new List<LuaType>();
			foreach (var field in source.ChildrenOfKind(TableFieldAssign))
			{
				var parts    = Operands(field).ToArray();
				var fieldKey = parts.Length == 2 ? ConstantIndex(parts[0]) : field.FirstToken(TkName)?.Text;
				if (key != null && Equals(key, fieldKey) && parts.Length == 2 && parts[1].SyntaxKind == LiteralExpr)
				{
					return InferLiteral(parts[1]);
				}

				if (fieldKey is not string || parts.LastOrDefault() is not { SyntaxKind: LiteralExpr, } leaf || LiteralKey(leaf) is not { } value)
				{
					return null;
				}

				values.Add(new LiteralType(value));
			}

			if (key == null && values.Count > 0 && InferExpr(index, scope).Equals(LuaType.String))
			{
				return new NullableType(LuaType.UnionOf(values.ToArray()));
			}
		}

		if (source?.SyntaxKind != IndexExpr || ConstantIndex(index) is not long position || position < 1 || position > int.MaxValue)
		{
			return null;
		}

		var visited = new HashSet<int>();

		IEnumerable<SyntaxNode> Tables(SyntaxNode expression, int depth)
		{
			if (depth > 16 || StableTableSource(expression, index.Start) is not { } node || !visited.Add(node.Start))
			{
				yield break;
			}

			if (node.SyntaxKind is TableArrayExpr or TableObjectExpr)
			{
				yield return node;
				yield break;
			}

			if (node.SyntaxKind != IndexExpr || Operands(node).ToArray() is not [var parent, var subscript,] || ConstantIndex(subscript) != null)
			{
				yield break;
			}

			foreach (var container in Tables(parent, depth + 1))

			{
				foreach (var f in container.ChildNodes().Where(f => f.SyntaxKind is TableFieldValue or TableFieldAssign))

				{
					if (Operands(f).LastOrDefault() is { SyntaxKind: TableArrayExpr or TableObjectExpr, } child)
					{
						yield return child;
					}
				}
			}
		}

		var candidates = Tables(table, 0).Select(t => t.ChildrenOfKind(TableFieldValue).ElementAtOrDefault((int)position - 1)?.FirstChild(LiteralExpr)).ToArray();
		return candidates.Length > 1 && candidates.All(c => c != null && LiteralKey(c) != null) ? LuaType.UnionOf(candidates.Select(c => (LuaType)new LiteralType(LiteralKey(c))).ToArray()) : null;
	}
}
