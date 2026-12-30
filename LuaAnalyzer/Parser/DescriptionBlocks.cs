using System.Text.RegularExpressions;
using LuaAnalyzer.Analysis;

namespace LuaAnalyzer.Parser;

public sealed partial class DescriptionParser
{
	public static IEnumerable<DescriptionItem> CodeHighlights(string code, string language)
	{
		var parser = new DescriptionParser(code, true);
		var body   = new List<Line>();
		var start  = 0;
		foreach (var line in code.Split('\n'))
		{
			body.Add(new(line.TrimEnd('\r'), start));
			start += line.Length + 1;
		}

		parser.Highlight(body, language.ToLowerInvariant() switch { "sh" or "bash" => "shell", "proto" => "protobuf", "vimscript" => "vim", var other => other, });
		return parser.Items.Where(i => i.Kind.StartsWith("CodeBlockHl(", StringComparison.Ordinal));
	}

	private void Highlight(IEnumerable<Line> body, string language)
	{
		var longString = false;
		foreach (var line in body)
		{
			var off = line.Start;
			var s   = line.Text;
			if (language is "lua" or "luajit")
			{
				var i = 0;
				if (longString)
				{
					var end = s.IndexOf("]]", StringComparison.Ordinal);
					longString = end < 0;
					i          = longString ? s.Length : end + 2;
					Add("CodeBlockHl(String)", off, off + i);
				}

				foreach (Match match in Regex.Matches(s[i..], "--.*|\\[\\[.*?(?:\\]\\]|$)|\"(?:\\\\.|[^\"])*\"|'(?:\\\\.|[^'])*'|[a-zA-Z_]\\w*|\\d+(?:\\.\\d+)?|[^\\s\\w'\"\\[]+|\\["))
				{
					var v = match.Value;
					var a = off + i + match.Index;
					if (v.StartsWith("[["))
					{
						longString = !v.EndsWith("]]");
					}

					var kind = v switch
					{
						"function" or "end" or "local" or "for" or "do" or "in" or "repeat" or "until" or "while" or "return" or "if" or "else" or "then" or "elseif" or "break" or "goto" or "and" or "or" or "not" or "nil" or "true" or "false" => "Keyword",
						_ when v.StartsWith("--")                                                                                                                                                                                                  => "Comment", _ when v.StartsWith("[[") || v[0] is '\'' or '"' => "String",
						_ when char.IsDigit(v[0])                                                                                                                                                                                                  => "Number", _ when char.IsLetter(v[0]) || v[0] == '_'         => s[(i + match.Index + v.Length)..].TrimStart().StartsWith('(') ? "Function" : "Variable", _ => "Operators",
					};
					Add($"CodeBlockHl({kind})", a, a + v.Length);
				}
			}
			else if (language is "sql" or "json" or "protobuf" or "shell" or "vim")

			{
				foreach (var (range, type) in ExampleLexer.Scan(s, language, default))
				{
					Add($"CodeBlockHl({(type == SemanticTokenType.Operator ? "Operators" : type.ToString())})", off + range.Start, off + range.End);
				}
			}
			else
			{
				Code(off, line.End);
			}
		}
	}

	private bool Option(Line l)
	{
		var opt = Regex.Match(l.Text, @"^:([\w-]+):(?:\s+(.*))?$");
		if (!opt.Success)
		{
			return false;
		}

		Mark(l.Start, l.Start + 1);
		var end = l.Start + 1 + opt.Groups[1].Length;
		Add("Arg", l.Start + 1, end);
		Mark(end, end + 1);
		if (opt.Groups[2].Success)
		{
			Code(l.Start + opt.Groups[2].Index, l.End);
		}

		return true;
	}

	private int EndAt(int i)
	{
		return i < lines.Count ? lines[i].Start : lines[^1].End;
	}

	private void MarkdownBlocks()
	{
		var fences = new Stack<(int Start, int Width)>();
		for (var i = 0; i < lines.Count; i++)
		{
			var l = lines[i];
			var s = l.Text;
			var a = l.Start;
			if (s.Length == 0)
			{
				continue;
			}

			var header = Regex.Match(s, @"^#{1,6}(?=\s|$)");
			if (header.Success)
			{
				Scope(a, l.End);
				Mark(a, a + header.Length);
				Inline(l.Skip(header.Length));
				continue;
			}

			if (myst && s == "$$")
			{
				var j = i + 1;
				while (j < lines.Count && !lines[j].Text.StartsWith("$$"))
				{
					j++;
				}

				if (j < lines.Count)
				{
					Scope(a, lines[j].End);
					Mark(a, l.End);
					for (var k = i + 1; k < j; k++)
					{
						Code(lines[k].Start, lines[k].End);
					}

					Mark(lines[j].Start, lines[j].Start + 2);
					Add("Arg", Math.Min(lines[j].Start + 3, lines[j].End), lines[j].End);
					i = j;
					continue;
				}
			}

			var fence = Regex.Match(s, "^(`{3,}|~{3,}|:{3,})(.*)$");
			if (fence.Success && !fence.Groups[2].Value.Contains(fence.Groups[1].Value))
			{
				string marker = fence.Groups[1].Value, info = fence.Groups[2].Value;
				var    n      = marker.Length;
				if (fences.TryPeek(out var open) && n >= open.Width && info.Trim() == "")
				{
					fences.Pop();
					Mark(a, l.End);
					Scope(open.Start, l.End);
					continue;
				}

				var directive = Regex.Match(info, @"^\{([^}]+)\}\s*(.*)$");
				if (myst && directive.Success)
				{
					Mark(a, a + n + 1);
					var end = a + n + 1 + directive.Groups[1].Length;
					Add("Arg", a + n + 1, end);
					Mark(end, end + 1);
					info = directive.Groups[2].Value;
					Code(l.End - info.Length, l.End);
					if (directive.Groups[1].Value is not ("code-block" or "code"))
					{
						fences.Push((a, n));
						if (i + 1 < lines.Count && lines[i + 1].Text == "---")
						{
							Mark(lines[i + 1].Start, lines[i + 1].End);
							i++;
							while (i + 1 < lines.Count)
							{
								var opt = lines[++i];
								if (opt.Text == "---")
								{
									Mark(opt.Start, opt.End);
									break;
								}

								Code(opt.Start, opt.End);
							}
						}
						else
						{
							while (i + 1 < lines.Count && Option(lines[i + 1]))
							{
								i++;
							}
						}

						continue;
					}
				}
				else
				{
					Mark(a, a + n);
					Code(a + n, l.End);
				}

				var j = i + 1;
				while (j < lines.Count && !lines[j].Text.StartsWith(marker, StringComparison.Ordinal))
				{
					j++;
				}

				Highlight(lines.Skip(i + 1).Take(j - i - 1), info.Trim());
				if (j < lines.Count)
				{
					Mark(lines[j].Start, lines[j].End);
				}

				Scope(a, lines[Math.Min(j, lines.Count - 1)].End);
				i = j;
				continue;
			}

			if (Regex.IsMatch(s, @"^([-*_])(?:\s*\1){2,}\s*$"))
			{
				Scope(a, l.End);
				for (var k = 0; k < s.Length; k++)
				{
					if (s[k] == s[0])
					{
						Mark(a + k, a + k + 1);
					}
				}

				continue;
			}

			if (s.StartsWith('>'))
			{
				var j = i;
				while (j < lines.Count && lines[j].Text.StartsWith('>'))
				{
					Mark(lines[j].Start, lines[j].Start + 1);
					Inline(lines[j].Skip(1));
					j++;
				}

				Scope(a, EndAt(j));
				i = j - 1;
				continue;
			}

			var list = Regex.Match(s, @"^ {0,3}([-*+]|\d+[.):])(?=\s|$)");
			if (list.Success || l.Indent >= 4)
			{
				var indent = list.Success ? list.Length + 1 : 0;
				if (list.Success)
				{
					Mark(a + list.Groups[1].Index, a + list.Length);
				}

				var required = indent;
				if (list.Success && s.Length > indent && !s[list.Length..].StartsWith("     "))
				{
					while (required < s.Length && s[required] == ' ')
					{
						required++;
					}
				}

				var j = i + 1;
				while (j < lines.Count && (lines[j].Text.Length == 0 || lines[j].Indent >= required))
				{
					j++;
				}

				var code = l.Indent >= 4 || (list.Success && s.Length >= indent + 4 && s[list.Length..].StartsWith("     "));
				if (!list.Success)
				{
					j = i + 1;
					while (j < lines.Count && (lines[j].Text.Length == 0 || lines[j].Indent >= 4))
					{
						j++;
					}
				}

				Scope(a, EndAt(j));
				if (code)
				{
					if (list.Success)
					{
						Scope(a + indent, EndAt(j));
					}

					for (var k = i; k < j; k++)
					{
						Code(lines[k].Start + indent + 4, lines[k].End);
					}
				}
				else
				{
					Inline(l.Skip(list.Length));
					for (var k = i + 1; k < j; k++)
					{
						Inline(lines[k]);
					}
				}

				i = j - 1;
				continue;
			}

			var anchor = Regex.Match(s, @"^\[[^\]]+\]:(?:\s+)(\S+)$");
			if (anchor.Success)
			{
				var colon = s.IndexOf(':');
				Scope(a, l.End);
				Add("Link", a, a + colon);
				Mark(a + colon, a + colon + 1);
				Add("Link", a + anchor.Groups[1].Index, l.End);
				continue;
			}

			Inline(l);
		}
	}

	private int IndentedEnd(int i, int min)
	{
		var end = i;
		for (var j = i + 1; j < lines.Count; j++)
		{
			if (lines[j].Text.Length == 0)
			{
				continue;
			}

			if (lines[j].Indent < min)
			{
				break;
			}

			end = j;
		}

		return end;
	}

	private static readonly Regex ListItem = new(@"^(?:[-+*|]|\(?(?:[a-zA-Z#]|\d+|[ivxlcdmIVXLCDM]+)[.)])(?=\s|$)");

	private void RstList(int i, Line line, int end, int depth = 0)
	{
		if (depth > 48)
		{
			return;
		}

		var marker = ListItem.Match(line.Text);
		Scope(line.Start, lines[end].End);
		Mark(line.Start, line.Start + marker.Length);
		var body = line.Skip(marker.Length);
		body = body.Skip(body.Indent);
		if (ListItem.IsMatch(body.Text))
		{
			RstList(i, body, i, depth + 1);
		}
		else
		{
			Inline(body);
		}

		for (var j = i + 1; j <= end; j++)
		{
			var l       = lines[j];
			var trimmed = l.Skip(l.Indent);
			if (ListItem.IsMatch(trimmed.Text))
			{
				var next = Math.Min(end, IndentedEnd(j, l.Indent + 2));
				RstList(j, trimmed, next, depth + 1);
				j = next;
			}
			else
			{
				Inline(trimmed);
			}
		}
	}

	private void RstBlocks()
	{
		var literal = false;
		for (var i = 0; i < lines.Count; i++)
		{
			var raw = lines[i];
			if (raw.Text.Length == 0)
			{
				continue;
			}

			var l = raw.Skip(raw.Indent);
			var s = l.Text;
			var a = l.Start;
			if (literal)
			{
				literal = false;
				var j = i;
				if (raw.Indent > 0)
				{
					j = IndentedEnd(i, raw.Indent);
					Scope(a, lines[j].End);
					for (var k = i; k <= j; k++)
					{
						Code(lines[k].Start + raw.Indent, lines[k].End);
					}

					i = j;
					continue;
				}

				if (s.Length > 0 && char.IsPunctuation(s[0]))
				{
					while (j < lines.Count && lines[j].Text.StartsWith(s[0]))
					{
						Mark(lines[j].Start, lines[j].Start + 1);
						Code(lines[j].Start + 1, lines[j].End);
						j++;
					}

					Scope(a + 1, lines[j - 1].End);
					i = j - 1;
					continue;
				}
			}

			if (i + 1 < lines.Count && Regex.IsMatch(lines[i + 1].Text, @"^([=~^*-])\1{2,}$"))
			{
				Scope(a, lines[i + 1].End);
				Inline(l);
				Mark(lines[i + 1].Start, lines[i + 1].End);
				i++;
				continue;
			}

			if (s.StartsWith(">>> "))
			{
				var j = i;
				while (j < lines.Count && lines[j].Text.Length > 0)
				{
					var t = lines[j++];
					var k = t.Text.StartsWith(">>> ") || t.Text.StartsWith("... ") ? 4 : 0;
					if (k > 0)
					{
						Mark(t.Start, t.Start + 3);
					}

					Code(t.Start + k, t.End);
				}

				Scope(a, EndAt(j));
				i = j - 1;
				continue;
			}

			if (s.StartsWith(".. "))
			{
				var end = IndentedEnd(i, raw.Indent + 1);
				if (raw.Indent > 0)
				{
					Scope(raw.Start, lines[end].End);
				}

				Scope(a, lines[end].End);
				Mark(a, a + 2);
				var target = Regex.Match(s, @"^\.\. _(.+?):(?:\s+(.*)|$)");
				var foot   = Regex.Match(s, @"^\.\. \[([^\]]+)\]");
				var dir    = Regex.Match(s, @"^\.\. ([\w-]+)::(?:\s+(.*))?$");
				if (target.Success)
				{
					var colon = s.EndsWith(':') ? l.End : a + target.Groups[1].Length + 5;
					Mark(a + 3, a + 4);
					Add("Arg", a + 4, colon - 1);
					Mark(colon - 1, colon);
					Add("Link", colon + 1, l.End);
					for (var j = i + 1; j <= end; j++)
					{
						Add("Link", lines[j].Start + lines[j].Indent, lines[j].End);
					}
				}
				else if (dir.Success || foot.Success)
				{
					if (foot.Success)
					{
						Mark(a + 3, a + 4);
						Add("Arg", a + 4, a + foot.Length - 1);
						Mark(a + foot.Length - 1, a + foot.Length);
					}
					else
					{
						var b = a + 3 + dir.Groups[1].Length;
						Add("Arg", a + 3, b);
						Mark(b, b + 2);
						Code(b + 3, l.End);
					}

					var block   = dir.Groups[1].Value is "code-block" or "code";
					var options = true;
					var code    = new List<Line>();
					var margin  = lines.Skip(i + 1).Take(end - i).Where(x => x.Text.Length > 0).Select(x => x.Indent).DefaultIfEmpty(0).Min();
					for (var j = i + 1; j <= end; j++)
					{
						var row = lines[j];
						if (row.Text.Length == 0)
						{
							options = false;
							continue;
						}

						var t = row.Skip(margin);
						if (options && Option(t))
						{
							continue;
						}

						if (block)
						{
							code.Add(t);
						}
						else if (options)
						{
							Code(t.Start, t.End);
						}
						else if (ListItem.IsMatch(t.Text))
						{
							RstList(j, t, j);
						}
						else
						{
							Inline(t);
						}
					}

					if (block)
					{
						Highlight(code, dir.Groups[2].Value);
					}
				}

				i = end;
				continue;
			}

			if (s.StartsWith("__ "))
			{
				Scope(a, l.End);
				Add("Link", a,     a + 2);
				Add("Link", a + 3, l.End);
				continue;
			}

			var marker = ListItem.Match(s);
			if (marker.Success)
			{
				var indent = marker.Length;
				while (indent < s.Length && s[indent] == ' ')
				{
					indent++;
				}

				var end = IndentedEnd(i, raw.Indent + Math.Max(marker.Length + 1, indent));
				if (marker.Value == "|")
				{
					for (var k = i + 1; k <= end; k++)
					{
						if (lines[k].Text.Length == 0)
						{
							end = k - 1;
							break;
						}
					}
				}

				var numbered = marker.Length > 1;
				if (numbered && i + 1 < lines.Count && lines[i + 1].Text.Length > 0 && end == i && (!ListItem.IsMatch(lines[i + 1].Text) || ListItem.Match(lines[i + 1].Text).Value[^1] != marker.Value[^1]))
				{
					Inline(l);
					continue;
				}

				if (numbered && i > 0 && lines[i - 1].Text.Length > 0 && ListItem.Match(lines[i - 1].Text) is { Success: true, } previous && previous.Value[^1] != marker.Value[^1])
				{
					Inline(l);
					continue;
				}

				RstList(i, l, end);
				i = end;
				continue;
			}

			if (s.EndsWith("::"))
			{
				literal = true;
			}

			if (raw.Indent > 0 && (i == 0 || !lines[i - 1].Text.StartsWith(':')))
			{
				var j = IndentedEnd(i, raw.Indent);
				Scope(raw.Start, lines[j].End);
				i = j;
			}

			Inline(l);
		}
	}
}
