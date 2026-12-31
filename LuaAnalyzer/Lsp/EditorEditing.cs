using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	// Only collapse adjacent identical literal writes. Never drop calls, comments or computed keys.
	private static SourceRange? DuplicateLiteralEdit(SyntaxNode root, string text, SourceRange diagnostic)
	{
		var node = root;
		while (node != null && (node.SyntaxKind != TableFieldAssign || SemanticBuilder.KeyToken(node)?.Start != diagnostic.Start))
		{
			node = node.ChildNodes().FirstOrDefault(n => n.Start <= diagnostic.Start && n.End >= diagnostic.End);
		}
		if (node == null || SemanticBuilder.KeyToken(node)?.TokenKind != LuaTokenKind.TkName || node.ChildNodes().LastOrDefault()?.SyntaxKind != LiteralExpr)
		{
			return null;
		}
		var value = text[node.Start..node.End];
		if (value.Contains("--", StringComparison.Ordinal))
		{
			return null;
		}
		var fields = node.Parent.ChildNodes().Where(n => n.SyntaxKind is TableFieldValue or TableFieldAssign).ToArray();
		var index = Array.FindIndex(fields, n => n.Start == node.Start);
		for (var i = Math.Max(0, index - 1); i <= index && i + 1 < fields.Length; i++)
		{
			var a = fields[i];
			var b = fields[i + 1];
			if (text[a.Start..a.End] == value && text[b.Start..b.End] == value && text[a.End..b.Start].Trim() is "," or ";")
			{
				return SourceRange.FromStartEnd(a.Start, b.Start);
			}
		}
		return null;
	}
}
