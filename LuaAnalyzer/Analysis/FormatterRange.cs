using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;

namespace LuaAnalyzer.Analysis;

public static partial class LuaFormatter
{
	public static Change FormatRange(string source, SourceRange selection, ParserConfig config = null, int width = 4, bool spaces = true, int maxLineWidth = 120, Layout layout = null, SyntaxNode chunk = null)
	{
		if (selection.Start < 0 || selection.End > source.Length)
		{
			throw new ArgumentOutOfRangeException(nameof(selection));
		}

		chunk ??= LuaParser.Parse(source, config).Root;
		var enclosing = chunk.Descendants().Where(n => n.Start <= selection.Start && n.End >= selection.End)
							 .OrderBy(n => n.Range.Length);
		var unit     = enclosing.FirstOrDefault(n => n.SyntaxKind is TableArrayExpr or TableObjectExpr or TableEmptyExpr or CallArgList or ParamList || n.SyntaxKind.ToString().EndsWith("Stat", StringComparison.Ordinal));
		int a        = unit?.Start ?? selection.Start, b = unit?.End ?? selection.End;
		var fragment = unit?.SyntaxKind is TableArrayExpr or TableObjectExpr or TableEmptyExpr or CallArgList or ParamList;
		if (!fragment)
		{
			while (a > 0 && source[a - 1] is not ('\r' or '\n'))
			{
				a--;
			}

			if (b > 0 && source[b - 1] is not ('\r' or '\n'))
			{
				while (b < source.Length && source[b] is not ('\r' or '\n'))
				{
					b++;
				}

				if (b < source.Length && source[b] == '\r')
				{
					b++;
				}

				if (b < source.Length && source[b] == '\n')
				{
					b++;
				}
			}
		}

		var range       = SourceRange.FromStartEnd(a, b);
		// Keep the surrounding chunk for indentation and width calculations, but never rewrite its neighbors.
		var edits       = Edits(source, config, width, spaces, range, maxLineWidth, layout);
		var replacement = new System.Text.StringBuilder(source[a..b]);
		foreach (var edit in edits.OrderByDescending(x => x.Range.Start))
		{
			if (edit.Range.Start < a || edit.Range.End > b || (fragment && edit.Range.Length == 0 && (edit.Range.Start == a || edit.Range.Start == b)))
			{
				continue;
			}

			replacement.Remove(edit.Range.Start - a, edit.Range.Length).Insert(edit.Range.Start - a, edit.Text);
		}

		return new(range, replacement.ToString());
	}
}
