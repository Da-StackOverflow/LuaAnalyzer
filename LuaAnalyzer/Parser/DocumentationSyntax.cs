using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Parser;

public static class DocumentationSyntax
{
	public static SyntaxNode CommentOwner(this SyntaxNode comment, string source)
	{
		if (comment?.SyntaxKind != Comment || comment.Parent == null)
		{
			return null;
		}

		var siblings = comment.Parent.ChildNodes().Where(n => n.SyntaxKind != Comment);
		var previous = siblings.LastOrDefault(n => n.End <= comment.Start);
		if (previous != null && !source.AsSpan(previous.End, comment.Start - previous.End).ContainsAny('\n', '\r'))
		{
			return previous;
		}

		return siblings.FirstOrDefault(n => n.Start >= comment.End);
	}

	public static string DescriptionText(this SyntaxNode node)
	{
		var raw = node.GetText();
		if (raw.StartsWith("--[", StringComparison.Ordinal))
		{
			return LuaTokenValues.String(raw[2..]).Trim();
		}

		if (raw.StartsWith("--", StringComparison.Ordinal) && !raw.StartsWith("---", StringComparison.Ordinal))
		{
			return raw[2..].Trim();
		}

		var desc = new DescriptionParser(raw);
		return string.Join("\n", desc.ContentLines.Select(r => raw[r.Start..r.End]));
	}

	public static (string Name, bool Constant, SyntaxNode Constraint, SyntaxNode Default) GenericParts(this SyntaxNode node)
	{
		if (node.SyntaxKind != DocGenericParameter)
		{
			throw new ArgumentException("Expected generic parameter", nameof(node));
		}

		var equal = node.FirstToken(TkDocMatch)?.Start ?? int.MaxValue;
		var types = node.ChildNodes().Where(n => n.SyntaxKind != Comment);
		return (node.FirstToken(TkName)?.Text, node.FirstToken(TkDocConst) != null, types.FirstOrDefault(n => n.End <= equal), types.FirstOrDefault(n => n.Start > equal));
	}
}
