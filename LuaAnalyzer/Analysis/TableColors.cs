using System.Runtime.CompilerServices;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class LanguageService
{
	private sealed class TableShape
	{
		internal int Start;
		internal string Module;
		internal bool Local;
		internal bool IsEnum;
		internal HashSet<string> Constants;
		internal readonly Dictionary<string, TableShape> Members = new(StringComparer.Ordinal);
	}

	private sealed class TableNames
	{
		internal readonly Dictionary<string, TableShape> Names = new(StringComparer.Ordinal);
		internal readonly Dictionary<int, TableShape> Fields = new();
		internal readonly Dictionary<int, TableShape> EnumKeys = new();
		internal TableShape Export;

		private static IEnumerable<SyntaxNode> Values(SyntaxNode n) => n.ChildNodes().Where(x => SemanticModel.IsExpression(x.SyntaxKind));

		private static bool Constant(SyntaxNode value)
		{
			var negative = value?.SyntaxKind == UnaryExpr && value.FirstToken(TkMinus) != null;
			if (negative)
			{
				value = Values(value).FirstOrDefault();
			}
			return value?.SyntaxKind == LiteralExpr && value.ChildTokens().Any(t => t.TokenKind is TkInt or TkFloat || !negative && t.TokenKind is TkString or TkLongString);
		}

		private TableShape ReadTable(SyntaxNode value, int depth = 0)
		{
			if (depth > 32 || value?.SyntaxKind is not (TableObjectExpr or TableEmptyExpr or TableArrayExpr))
			{
				return null;
			}
			var shape = new TableShape();
			var named = false;
			var simple = true;
			foreach (var field in value.ChildNodes())
			{
				if (field.SyntaxKind == TableFieldValue)
				{
					simple = false;
				}
				if (field.SyntaxKind != TableFieldAssign)
				{
					continue;
				}
				var key = SemanticBuilder.KeyToken(field);
				if (key?.TokenKind is not (TkName or TkString or TkLongString))
				{
					simple = false;
					continue;
				}
				named = true;
				var item = Values(field).LastOrDefault();
				simple &= Constant(item);
				if (ReadTable(item, depth + 1) is { } nested)
				{
					shape.Members[SemanticModel.UnquoteLuaString(key.Text)] = nested;
					Fields[key.Start] = nested;
				}
			}
			shape.IsEnum = named && simple;
			if (shape.IsEnum)
			{
				shape.Constants = new(StringComparer.Ordinal);
				foreach (var field in value.ChildrenOfKind(TableFieldAssign))
				{
					var key = SemanticBuilder.KeyToken(field);
					shape.Constants.Add(SemanticModel.UnquoteLuaString(key.Text));
					EnumKeys[key.Start] = shape;
				}
			}
			return shape;
		}

		internal TableNames(SemanticModel model)
		{
			if (model.SyntaxTree.Root.FirstChild(Block) is not { } block)
			{
				return;
			}
			foreach (var stat in block.ChildNodes())
			{
				if (stat.SyntaxKind == ReturnStat)
				{
					var result = Values(stat).FirstOrDefault();
					Export = result?.SyntaxKind == NameExpr ? Names.GetValueOrDefault(result.NameText()) : ReadTable(result);
					continue;
				}
				if (stat.SyntaxKind is not (LocalStat or AssignStat or FuncStat))
				{
					continue;
				}
				var local = stat.SyntaxKind == LocalStat;
				var values = Values(stat).ToArray();
				var left = local ? stat.FirstChild(LocalName) : values.FirstOrDefault();
				var right = values.ElementAtOrDefault(local ? 0 : 1);
				if (left?.SyntaxKind == IndexExpr && left.ChildNodes().FirstOrDefault() is { SyntaxKind: NameExpr } receiver && Names.TryGetValue(receiver.NameText(), out var owner))
				{
					owner.IsEnum = false;
					if (SemanticBuilder.NavigationKey(left) is { } key && ReadTable(right) is { } member)
					{
						owner.Members[SemanticModel.UnquoteLuaString(key.Text)] = member;
					}
					continue;
				}
				if (left?.SyntaxKind is not (NameExpr or LocalName) || left.FirstToken(TkName) is not { } name)
				{
					continue;
				}
				var shape = right?.SyntaxKind == RequireCallExpr && SemanticModel.ReadRequireModule(right) is { } module
					? new TableShape { Module = module } : ReadTable(right);
				if (shape != null)
				{
					shape.Local = local;
					shape.Start = name.Start;
					Names[name.Text] = shape;
				}
			}
		}
	}

	private static readonly ConditionalWeakTable<SemanticModel, TableNames> ColorTables = new();
	private static TableNames Tables(SemanticModel model) => ColorTables.GetValue(model, static m => new TableNames(m));

	private SemanticTokenType? TableColor(SemanticModel model, SyntaxNode node, SyntaxToken token, Dictionary<string, TableShape> resolved)
	{
		if (node.SyntaxKind == TableFieldAssign)
		{
			if (Tables(model).EnumKeys.GetValueOrDefault(token.Start)?.IsEnum == true)
			{
				return SemanticTokenType.EnumMember;
			}
			return Tables(model).Fields.TryGetValue(token.Start, out var nested) ? nested.IsEnum ? SemanticTokenType.Enum : SemanticTokenType.Class : null;
		}
		if (node.SyntaxKind is not (NameExpr or LocalName or IndexExpr) || token.Text == "self")
		{
			return null;
		}
		var root = node.SyntaxKind == IndexExpr ? node.ChildNodes().FirstOrDefault() : node;
		string member = null;
		if (root?.SyntaxKind == IndexExpr)
		{
			member = SemanticBuilder.NavigationKey(root)?.Text;
			if (member == null)
			{
				return null;
			}
			root = root.ChildNodes().FirstOrDefault();
		}
		if (root?.SyntaxKind is not (NameExpr or LocalName) || root.FirstToken(TkName) is not { } id)
		{
			return null;
		}
		var names = Tables(model);
		var own = names.Names.GetValueOrDefault(id.Text);
		if (root.SyntaxKind == LocalName && own?.Start != id.Start || root.SyntaxKind == NameExpr && model.ResolveNameAt(id.Start) is { Kind: SymbolKind.Local or SymbolKind.Param } binding && binding.Range.Start != own?.Start)
		{
			return null;
		}
		if (!resolved.TryGetValue(id.Text, out var shape))
		{
			shape = own;
			if (shape == null && FileSymbols(model).FindValue(id.Text)?.FilePath is { } path && Workspace.FindFile(path)?.Model is { } source)
			{
				shape = Tables(source).Names.GetValueOrDefault(id.Text);
			}
			if (shape?.Module is { } module)
			{
				shape = Workspace.FindModule(module)?.Model is { } imported ? Tables(imported).Export : null;
			}
			else if (shape?.Local == true && shape != names.Export && !shape.IsEnum)
			{
				shape = null;
			}
			resolved[id.Text] = shape;
		}
		if (node.SyntaxKind == IndexExpr)
		{
			if (member != null)
			{
				shape = shape?.Members.GetValueOrDefault(member);
			}
			if (shape?.IsEnum == true && shape.Constants.Contains(token.Text))
			{
				return SemanticTokenType.EnumMember;
			}
			shape = shape?.Members.GetValueOrDefault(token.Text);
		}
		return shape == null ? null : shape.IsEnum ? SemanticTokenType.Enum : SemanticTokenType.Class;
	}
}
