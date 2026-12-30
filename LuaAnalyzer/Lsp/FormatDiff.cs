using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Lsp;

public static class FormatDiff
{
	// Retain line endings in each line, so that EOF and CRLF edits round-trip.
	public static IReadOnlyList<LuaFormatter.Change> Compare(string source, string formatted)
	{
		if (source == formatted)
		{
			return [];
		}

		static int[] Starts(string text)
		{
			var list = new List<int> { 0, };
			for (var i = 0; i < text.Length; i++)

			{
				if (text[i] == '\n' || (text[i] == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')))
				{
					list.Add(i + 1);
				}
			}

			if (list[^1] != text.Length)
			{
				list.Add(text.Length);
			}

			return list.ToArray();
		}

		var a = Starts(source);
		var b = Starts(formatted);
		int i = 0, j = 0, n = a.Length - 1, m = b.Length - 1;

		bool Same(int x, int y)
		{
			return source.AsSpan(a[x], a[x + 1] - a[x]).SequenceEqual(formatted.AsSpan(b[y], b[y + 1] - b[y]));
		}

		var edits = new List<LuaFormatter.Change>();
		while (n > 0 && m > 0 && Same(n - 1, m - 1))
		{
			n--;
			m--;
		}

		while (i < n || j < m)
		{
			if (i < n && j < m && Same(i, j))
			{
				i++;
				j++;
				continue;
			}

			int x = i, y = j;
			if (i == n || j == m)
			{
				i = n;
				j = m;
			}
			else
			{
				var k = 1;
				for (; k <= 32; k++)
				{
					if (j + k < m && Same(i, j + k))
					{
						j += k;
						break;
					}

					if (i + k < n && Same(i + k, j))
					{
						i += k;
						break;
					}

					if (i + k < n && j + k < m && Same(i + k, j + k))
					{
						i += k;
						j += k;
						break;
					}
				}

				if (k > 32)
				{
					i++;
					j++;
				}
			}

			edits.Add(new(SourceRange.FromStartEnd(a[x], a[i]), formatted[b[y]..b[j]]));
		}

		return edits;
	}
}
