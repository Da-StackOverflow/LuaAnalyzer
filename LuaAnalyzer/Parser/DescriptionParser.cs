using System.Text;
using System.Text.RegularExpressions;

namespace LuaAnalyzer.Parser;

public readonly record struct DescriptionItem(string Kind, SourceRange Range);

public enum DescriptionSyntax
{
	Markdown,
	Myst,
	Rst,
}

public sealed partial class DescriptionParser
{
	private readonly string                source;
	private readonly bool                  rst, myst, defaultRole, primary;
	private readonly int?                  cursor;
	private readonly List<DescriptionItem> items = [];
	private readonly List<Line>            lines = [];

	private readonly record struct Line(string Text, int Start)
	{
		public int End
		{
			get => Start + Text.Length;
		}

		public int Indent
		{
			get => Text.Length - Text.TrimStart().Length;
		}

		public Line Skip(int count)
		{
			return new(Text[count..], Start + count);
		}
	}

	private DescriptionParser(string rawCode, bool codeOnly)
	{
		source = rawCode;
	}

	public DescriptionParser(string text, DescriptionSyntax syntax = DescriptionSyntax.Markdown, bool defaultLuaRole = false, bool primaryLuaDomain = false, int? searchOffset = null)
	{
		source      = text;
		rst         = syntax == DescriptionSyntax.Rst;
		myst        = syntax == DescriptionSyntax.Myst;
		defaultRole = defaultLuaRole;
		primary     = primaryLuaDomain;
		cursor      = searchOffset;
		// Compute common indentation after ignoring decorative separators.
		for (var i = 0; i < text.Length;)
		{
			var end = text.IndexOfAny(['\r', '\n',], i);
			if (end < 0)
			{
				end = text.Length;
			}

			var line = text[i..end].TrimStart();
			if (line.StartsWith("--"))
			{
				line = line.StartsWith("---") ? line[3..] : "";
				if (line.TrimStart().StartsWith("@param ", StringComparison.Ordinal))
				{
					var param = Regex.Match(line, @"^\s*@param\s+\S+\s+\S+\s+(.*)$");
					if (param.Success)
					{
						line = param.Groups[1].Value;
					}
				}

				lines.Add(new(line, end - line.Length));
			}
			else if (lines.Count > 0)
			{
				break;
			}

			i = end + 1;
			if (end < text.Length && text[end] == '\r' && i < text.Length && text[i] == '\n')
			{
				i++;
			}
		}

		static bool Decoration(Line l)
		{
			return l.Text.TrimEnd().All(c => c == '-');
		}

		var head = lines.TakeWhile(Decoration).Count();
		lines.RemoveRange(0, head);
		while (lines.Count > 0 && Decoration(lines[^1]))
		{
			lines.RemoveAt(lines.Count - 1);
		}

		var margin = lines.Where(l => !string.IsNullOrWhiteSpace(l.Text)).Select(l => l.Text.Length - l.Text.TrimStart(' ', '\t').Length).DefaultIfEmpty().Min();
		for (var i = 0; i < lines.Count; i++)
		{
			if (lines[i].Text.Length >= margin)
			{
				lines[i] = lines[i].Skip(margin);
			}
		}

		if (cursor is int pos)
		{
			lines.RemoveAll(l => l.Start > pos);
		}

		if (rst)
		{
			RstBlocks();
		}
		else
		{
			MarkdownBlocks();
		}
	}

	public IReadOnlyList<SourceRange> ContentLines
	{
		get => lines.Select(l => new SourceRange(l.Start, l.Text.Length)).ToArray();
	}

	public IReadOnlyList<ReferencePart> ReferenceAt(int offset)
	{
		foreach (var item in Items)

		{
			if (item.Kind is "Ref" or "JavadocLink" && item.Range.Start <= offset && offset <= item.Range.End)

			{
				return ReferencePath.Parse(source, item.Range, offset);
			}
		}

		return null;
	}

	public IReadOnlyList<DescriptionItem> Items
	{
		get => items.OrderBy(x => x.Range.Start).ThenByDescending(x => x.Range.End).ToArray();
	}

	public string Render()
	{
		var stack  = new Stack<DescriptionItem>();
		var result = new StringBuilder();
		var pos    = 0;

		void Flush(int end)
		{
			while (stack.TryPeek(out var top) && top.Range.End <= end)
			{
				result.Append(source, pos, top.Range.End - pos).Append("</").Append(top.Kind).Append('>');
				pos = stack.Pop().Range.End;
			}

			result.Append(source, pos, end - pos);
			pos = end;
		}

		foreach (var part in Items)
		{
			Flush(part.Range.Start);
			if (stack.TryPeek(out var parent) && parent.Range.End < part.Range.End)
			{
				continue;
			}

			result.Append('<').Append(part.Kind).Append('>');
			stack.Push(part);
		}

		Flush(source.Length);
		return result.ToString();
	}

	private void Add(string kind, int a, int b)
	{
		if (a < 0 || b < a || b > source.Length || (a == b && kind != "Ref"))
		{
			return;
		}

		if (cursor.HasValue && (kind is not ("Ref" or "JavadocLink") || cursor < a || cursor > b))
		{
			return;
		}

		items.Add(new(kind, SourceRange.FromStartEnd(a, b)));
	}

	private void Mark(int a, int b)
	{
		Add("Markup", a, b);
	}

	private void Scope(int a, int b)
	{
		Add("Scope", a, b);
	}

	private void Code(int a, int b)
	{
		Add("CodeBlock", a, b);
	}

	private void Reference(int a, int b)
	{
		int begin = a, end = b;
		if (b > a && source[b - 1] == '>')
		{
			var lt = source.LastIndexOf('<', b - 1, b - a);
			if (lt >= a)
			{
				begin = lt + 1;
				end--;
			}
		}

		if (begin < end && source[begin] == '~')
		{
			begin++;
		}

		Add("Code", a,     begin);
		Add("Ref",  begin, end);
		Add("Code", end,   b);
	}

	private static int Closing(string s, int i, char open, char close)
	{
		var depth = 1;
		for (; i < s.Length; i++)
		{
			if (s[i] == '\\')
			{
				i++;
				continue;
			}

			if (s[i] == '`')
			{
				var e = s.IndexOf('`', i + 1);
				if (e >= 0)
				{
					i = e;
					continue;
				}
			}

			if (s[i] == open)
			{
				depth++;
			}
			else if (s[i] == close && --depth == 0)
			{
				return i;
			}
		}

		return -1;
	}

	private void Inline(Line line, int depth = 0)
	{
		if (depth > 48)
		{
			return;
		}

		var s   = line.Text;
		var off = line.Start;
		for (var i = 0; i < s.Length;)
		{
			var a    = off + i;
			var c    = s[i];
			var tail = s.AsSpan(i);
			if (c == '\\' && i + 1 < s.Length)
			{
				Mark(a, a + 2);
				i += 2;
				continue;
			}

			if (!rst && tail.StartsWith("{@link ") && s.IndexOf('}', i + 7) is var finish && finish > i)
			{
				Add("CodeBlockHl(Operators)", a,            a + 1);
				Add("CodeBlockHl(Decorator)", a + 1,        a + 6);
				Add("JavadocLink",            a + 7,        off + finish);
				Add("CodeBlockHl(Operators)", off + finish, off + finish + 1);
				i = finish + 1;
				continue;
			}

			if (c == '[')
			{
				var e = Closing(s, i + 1, '[', ']');
				if (e > i && !rst)
				{
					if (e + 1 < s.Length && s[e + 1] == '(')
					{
						var close = e + 2 < s.Length && s[e + 2] == '<' ? s.IndexOf(">)", e + 2, StringComparison.Ordinal) is var gt && gt >= 0 ? gt + 1 : -1 : Closing(s, e + 2, '(', ')');
						if (close > e)
						{
							e = close;
						}
					}

					Add("Link", a, off + e + 1);
					i = e + 1;
					continue;
				}

				if (rst && e > i && e + 1 < s.Length && s[e + 1] == '_')
				{
					Mark(a, a + 1);
					Add("Link", a + 1, off + e);
					Mark(off + e, off + e + 2);
					i = e + 2;
					continue;
				}
			}

			if (rst && char.IsLetterOrDigit(c) && (i == 0 || char.IsWhiteSpace(s[i - 1]) || "([{'\"".Contains(s[i - 1])))
			{
				var link = Regex.Match(s[i..], @"^[\p{L}\d]+(?:[-.:+][\p{L}\d]+)*(_{1,2})(?=$|[\s.,;:!?)\]}])");
				if (link.Success)
				{
					var end = a + link.Length;
					Add("Link", a, end - link.Groups[1].Length);
					Mark(end - link.Groups[1].Length, end);
					i += link.Length;
					continue;
				}
			}

			if (c == '`' || (rst && c is ':' or '_' or '|') || (myst && c is '{' or '$'))
			{
				var role  = (rst && c == ':') || (myst && c == '{') ? Regex.Match(s[i..], rst ? @"^:([\w:-]+):`" : @"^\{([\w:-]+)\}`") : null;
				var inner = rst && tail.StartsWith("_`");
				if (role?.Success == true || inner || c is '`' or '|' or '$')
				{
					var k     = role?.Success == true ? role.Length : inner ? 2 : 1;
					var delim = s[i + k - 1];
					if (k == 1 && delim != '|')
					{
						while (i + k < s.Length && s[i + k] == delim)
						{
							k++;
						}
					}

					if (cursor.HasValue && rst && defaultRole && c == '`')
					{
						k = 1;
					}

					var tag       = role?.Success == true ? role.Groups[1].Value : null;
					var reference = tag == "lua:obj" || (primary && tag == "obj") || (tag == null && defaultRole && k == 1 && c == '`');
					var width     = tag != null || inner ? 1 : k;
					var j         = i + k;
					while (j < s.Length)
					{
						if (s[j] == '\\' && rst && width == 1)
						{
							j += 2;
							continue;
						}

						if (s[j] != delim)
						{
							j++;
							continue;
						}

						var run = 1;
						while (j + run < s.Length && s[j + run] == delim)
						{
							run++;
						}

						if (rst && run >= width)
						{
							j += run - width;
							break;
						}

						if (run == width)
						{
							break;
						}

						j += run;
					}

					var b = i + k;
					if (reference && cursor.HasValue && (j >= s.Length || j == b))
					{
						Reference(off + b, off + (j == b && j < s.Length ? j + 1 : s.Length));
						return;
					}

					if (j < s.Length && j > b && !(rst && (char.IsWhiteSpace(s[b]) || char.IsWhiteSpace(s[j - 1]))))
					{
						var end = j + width;
						while (rst && end < s.Length && s[end] == '_' && end < j + width + 2)
						{
							end++;
						}

						if (tag != null)
						{
							Mark(a, a + 1);
							Add("Arg", a + 1, a + 1 + tag.Length);
							Mark(a + 1 + tag.Length, off + b);
						}
						else
						{
							Mark(a, off + b);
						}

						if (reference)
						{
							Reference(off + b, off + j);
						}
						else
						{
							Add(inner || end > j + width ? "Link" : "Code", off + b, off + j);
						}

						Mark(off + j, off + end);
						i = end;
						continue;
					}

					i += k;
					continue;
				}
			}

			if (c == '*' || (!rst && c == '_'))
			{
				var width = 1;
				while (i + width < s.Length && s[i + width] == c)
				{
					width++;
				}

				width = Math.Min(rst ? 2 : 3, width);
				if (i + width == s.Length || char.IsWhiteSpace(s[i + width]) || (i > 0 && ((c == '_' && char.IsLetterOrDigit(s[i - 1])) || (rst && !char.IsWhiteSpace(s[i - 1]) && !"([{'\"".Contains(s[i - 1])))))
				{
					i += width;
					continue;
				}

				if (rst && i > 0 && (s[i - 1], s[i + width]) is ('(', ')') or ('[', ']') or ('{', '}') or ('"', '"') or ('\'', '\''))
				{
					i += width;
					continue;
				}

				int j    = i + width, remaining = width, inside = 0;
				var ends = new List<(int At, int Width)>();
				while (j < s.Length)
				{
					if (s[j] != c)
					{
						j++;
						continue;
					}

					var run = 1;
					while (j + run < s.Length && s[j + run] == c)
					{
						run++;
					}

					if (j > i + width && !char.IsWhiteSpace(s[j - 1]) && (!rst || j + run == s.Length || char.IsWhiteSpace(s[j + run]) || ".,;:!?)]}".Contains(s[j + run])))
					{
						if (rst && run < width)
						{
							j += run;
							continue;
						}

						if (rst && run > width)
						{
							j   += run - width;
							run =  width;
						}

						if (inside > 0 && run >= inside)
						{
							run    -= inside;
							inside =  0;
							if (run == 0)
							{
								j++;
								continue;
							}
						}

						ends.Add((j, run));
						remaining -= run;
						if (remaining <= 0)
						{
							break;
						}
					}
					else if (!rst && j > i + width && char.IsWhiteSpace(s[j - 1]))
					{
						inside = run;
					}

					j += run;
				}

				if (remaining <= 0)
				{
					var end = j;
					while (end < s.Length && s[end] == c)
					{
						end++;
					}

					if (width is 1 or 3)
					{
						Add("Em", a, off + (ends.Count > 1 ? ends[0].At + ends[0].Width : end));
					}

					if (width >= 2)
					{
						Add("Strong", a, off + (ends.Count > 1 ? ends[0].At + ends[0].Width : end));
					}

					Mark(a, a + width);
					if (ends.Count > 1)
					{
						var mid = off + ends[0].At + ends[0].Width;
						Mark(off + ends[0].At, mid);
						Add(ends[0].Width == 1 ? "Strong" : "Em", mid, off + end);
					}
					else if (!rst && width < 3)
					{
						var nested = end - j - width;
						if (nested > 0 && s.IndexOf(new string(c, nested), i + width, j - i - width, StringComparison.Ordinal) is var pos && pos >= 0)
						{
							Add(nested == 2 ? "Strong" : "Em", off + pos, off + end);
							Mark(off + pos, off + pos + nested);
						}
						else
						{
							Inline(new(s[(i + width)..j], a + width), depth + 1);
						}
					}

					Mark(off + j, off + end);
					i = end;
					continue;
				}

				i += width;
				continue;
			}

			i++;
		}
	}
}
