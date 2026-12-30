using System.Text;
using System.Text.RegularExpressions;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public static class DocMarkdown
{
	private static string Escape(string s)
	{
		return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");
	}

	private static string Inline(string s, int depth = 0)
	{
		if (depth >= 24)
		{
			return Escape(s);
		}

		var html  = new StringBuilder();
		var start = 0;

		void Flush(int i)
		{
			html.Append(Escape(s[start..i]));
		}

		for (var i = 0; i < s.Length; i++)
		{
			var c = s[i];
			int end;
			if (c == '\\' && i + 1 < s.Length)
			{
				Flush(i);
				html.Append(Escape(s.Substring(++i, 1)));
			}
			else if (c == '`' && (end = s.IndexOf('`', i + 1)) >= 0)
			{
				Flush(i);
				html.Append("<code>" + Escape(s[(i + 1)..end]) + "</code>");
				i = end;
			}
			else if (c == '[' && (end = s.IndexOf(']', i + 1)) >= 0 && end + 1 < s.Length && s[end + 1] == '(' && s.IndexOf(')', end + 2) is int last && last >= 0)
			{
				Flush(i);
				var url     = s[(end + 2)..last].Trim();
				var label   = Escape(s[(i + 1)..end]);
				var allowed = !url.Any(char.IsControl) && (!url.Contains(':') || (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" or "mailto"));
				html.Append(allowed ? "<a href=\"" + Escape(url) + "\">" + label + "</a>" : label);
				i = last;
			}
			else if (c is '*' or '_')
			{
				var pair  = i + 1 < s.Length && s[i + 1] == c;
				var width = pair ? 2 : 1;
				end = i + width;
				while (end < s.Length && (s[end] != c || (end + 1 < s.Length && s[end + 1] == c) != pair))
				{
					end++;
				}

				if (end == s.Length)
				{
					continue;
				}

				Flush(i);
				var tag = pair ? "strong" : "em";
				html.Append($"<{tag}>" + Inline(s[(i + width)..end], depth + 1) + $"</{tag}>");
				i = end + width - 1;
			}
			else
			{
				continue;
			}

			start = i + 1;
		}

		Flush(s.Length);
		return html.ToString();
	}

	public static string Highlight(string language, string code)
	{
		var output = new StringBuilder();
		var cursor = 0;
		foreach (var token in DescriptionParser.CodeHighlights(code, language))
		{
			int a = token.Range.Start, b = token.Range.End;
			if (a < cursor || b <= a)
			{
				continue;
			}

			var css = token.Kind[12..^1] switch { "String" => "str", "Number" => "num", "Keyword" => "kw", "Operators" => "op", "Function" => "fn", "Variable" => "var", "Property" => "prop", var other => other.ToLowerInvariant(), };
			output.Append(Escape(code[cursor..a])).Append($"<span class=\"hl-{css}\">{Escape(code[a..b])}</span>");
			cursor = b;
		}

		return output.Append(Escape(code[cursor..])).ToString();
	}

	public static string Render(string text)
	{
		var    html      = new StringBuilder();
		var    code      = new StringBuilder();
		string lang      = null, list = null;
		var    paragraph = false;

		void Close()
		{
			if (paragraph)
			{
				html.Append("</p>");
			}

			paragraph = false;
			if (list != null)
			{
				html.Append($"</{list}>");
			}

			list = null;
		}

		void Fence()
		{
			html.Append($"<pre class=\"doc-code\"><code data-lang=\"{Escape(lang)}\">{Highlight(lang, code.ToString())}</code></pre>");
			code.Clear();
			lang = null;
		}

		foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
		{
			var line = raw.Trim();
			if (line.StartsWith("```", StringComparison.Ordinal))
			{
				Close();
				if (lang != null)
				{
					Fence();
				}
				else
				{
					lang = line.TrimStart('`').Trim();
				}

				continue;
			}

			if (lang != null)
			{
				code.Append(raw).Append('\n');
				continue;
			}

			if (line.Length == 0)
			{
				Close();
				continue;
			}

			var level = line.TakeWhile(c => c == '#').Count();
			if (level is >= 1 and <= 6 && level < line.Length)
			{
				Close();
				html.Append($"<h{level}>" + Inline(line[level..].TrimStart()) + $"</h{level}>");
				continue;
			}

			if (line[0] is '-' or '*' or '_' && line.All(c => c == line[0] || c is ' ' or '\t') && line.Count(c => c == line[0]) >= 3)
			{
				Close();
				html.Append("<hr>");
				continue;
			}

			if (line[0] == '>')
			{
				Close();
				html.Append("<blockquote>" + Inline(line[1..].Trim()) + "</blockquote>");
				continue;
			}

			var item = Regex.Match(line, @"^(?:[-*+]|[0-9]+\.) ");
			if (item.Success)
			{
				var tag = char.IsAsciiDigit(line[0]) ? "ol" : "ul";
				if (list != tag)
				{
					Close();
					list = tag;
					html.Append($"<{tag}>");
				}

				html.Append("<li>" + Inline(line[item.Length..].Trim()) + "</li>");
				continue;
			}

			if (list != null)
			{
				Close();
			}

			html.Append(paragraph ? " " : "<p>").Append(Inline(line));
			paragraph = true;
		}

		Close();
		if (lang != null)
		{
			Fence();
		}

		return html.ToString();
	}
}
