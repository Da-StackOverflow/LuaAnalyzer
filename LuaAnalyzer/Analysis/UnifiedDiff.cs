using System.Text;
using System.Security.Cryptography;

namespace LuaAnalyzer.Analysis;

public static class UnifiedDiff
{
	private readonly record struct Edit(char Kind, string Text);

	private static string[] Lines(string source)
	{
		var lines = new List<string>();
		for (var start = 0; start < source.Length;)
		{
			var end = source.IndexOf('\n', start);
			if (end < 0)
			{
				end = source.Length;
			}
			else
			{
				end++;
			}

			lines.Add(source[start..end]);
			start = end;
		}

		return lines.ToArray();
	}

	private static List<Edit> Align(string[] a, string[] b)
	{
		var edits = new List<Edit>();
		// Bounded LCS for the middle; trim common edges before allocating the matrix.
		int x     = 0, y = 0, n = a.Length, m = b.Length;
		while (x < n && y < m && a[x] == b[y])
		{
			edits.Add(new(' ', a[x++]));
			y++;
		}

		while (n > x && m > y && a[n - 1] == b[m - 1])
		{
			n--;
			m--;
		}

		int top = x, left = y;
		if (x < n && y < m && (long)(n - x + 1) * (m - y + 1) <= 4000000)
		{
			var length = new int[n - x + 1, m - y + 1];
			for (var i = n - 1; i >= top; i--)

			{
				for (var j = m - 1; j >= left; j--)

				{
					length[i - top, j - left] = a[i] == b[j] ? 1 + length[i - top + 1, j - left + 1] : Math.Max(length[i - top + 1, j - left], length[i - top, j - left + 1]);
				}
			}

			while (x < n && y < m)
			{
				if (a[x] == b[y])
				{
					edits.Add(new(' ', a[x++]));
					y++;
				}
				else if (length[x - top + 1, y - left] >= length[x - top, y - left + 1])
				{
					edits.Add(new('-', a[x++]));
				}
				else
				{
					edits.Add(new('+', b[y++]));
				}
			}
		}

		while (x < n)
		{
			edits.Add(new('-', a[x++]));
		}

		while (y < m)
		{
			edits.Add(new('+', b[y++]));
		}

		while (x < a.Length)
		{
			edits.Add(new(' ', a[x++]));
		}

		return edits;
	}

	private static string Blob(string text)
	{
		var       data = Encoding.UTF8.GetBytes(text);
		using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
		hash.AppendData(Encoding.ASCII.GetBytes($"blob {data.Length}\0"));
		hash.AppendData(data);
		return Convert.ToHexStringLower(hash.GetHashAndReset());
	}

	public static string Render(string path, string before, string after, int context = 3, bool color = false, bool inline = false)
	{
		if (context is < 0 or > 10000)
		{
			throw new ArgumentOutOfRangeException(nameof(context));
		}

		before = before.Replace("\r\n", "\n");
		after  = after.Replace("\r\n", "\n");
		if (before == after)
		{
			return "";
		}

		var text = new StringBuilder();
		if (path != null)
		{
			path = path.Replace('\\', '/');
			if (path.IndexOfAny(['\n', '\r', '\t',]) >= 0)
			{
				throw new ArgumentException("Invalid patch path");
			}

			text.Append($"diff --git a/{path} b/{path}\nindex {Blob(before)}..{Blob(after)} 100644\n--- a/{path}\n+++ b/{path}\n");
		}
		else
		{
			text.Append("---\n+++\n");
		}

		var edits     = Align(Lines(before), Lines(after));
		var positions = new (int Old, int New)[edits.Count + 1];
		var groups    = new List<(int Start, int End)>();
		for (var i = 0; i < edits.Count; i++)
		{
			var p    = positions[i];
			var kind = edits[i].Kind;
			positions[i + 1] = (p.Old + (kind == '+' ? 0 : 1), p.New + (kind == '-' ? 0 : 1));
			if (kind == ' ')
			{
				continue;
			}

			int start = Math.Max(i - context, 0), end = Math.Min(i + context + 1, edits.Count);
			if (groups.Count > 0 && start <= groups[^1].End)
			{
				groups[^1] = (groups[^1].Start, end);
			}
			else
			{
				groups.Add((start, end));
			}
		}

		static string Range(int start, int end)
		{
			return (end - start) switch { 0 => $"{start},0", 1 => (start + 1).ToString(), _ => $"{start + 1},{end - start}", };
		}

		foreach (var (start, end) in groups)
		{
			var p = positions[start];
			var q = positions[end];
			text.Append($"@@ -{Range(p.Old, q.Old)} +{Range(p.New, q.New)} @@\n");
			for (var i = start; i < end; i++)
			{
				var (kind, line) = edits[i];
				var paint = color && kind != ' ';
				if (paint)
				{
					text.Append(kind == '-' ? "\x1b[31m" : "\x1b[32m");
				}

				text.Append(kind);
				var content = line.TrimEnd('\n');
				if (paint && inline)
				{
					var next  = kind == '-' ? i + 1 : i - 1;
					var other = next >= start && next < end && edits[next].Kind == (kind == '-' ? '+' : '-') ? edits[next].Text.TrimEnd('\n') : "";
					int l     = 0, r = 0, limit = Math.Min(content.Length, other.Length);
					while (l < limit && content[l] == other[l])
					{
						l++;
					}

					while (r < limit - l && content[^(r + 1)] == other[^(r + 1)])
					{
						r++;
					}

					if (l > 0 && char.IsHighSurrogate(content[l - 1]))
					{
						l--;
					}

					if (r > 0 && char.IsLowSurrogate(content[^r]))
					{
						r--;
					}

					content = content[..l] + (kind == '-' ? "\x1b[1;4;91m" : "\x1b[1;4;92m") + content[l..^r] + (kind == '-' ? "\x1b[22;24;31m" : "\x1b[22;24;32m") + content[^r..];
				}

				text.Append(content);
				if (paint)
				{
					text.Append("\x1b[0m");
				}

				text.Append('\n');
				if (!line.EndsWith('\n'))
				{
					text.Append("\\ No newline at end of file\n");
				}
			}
		}

		return text.ToString();
	}
}
