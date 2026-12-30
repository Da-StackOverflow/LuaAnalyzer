using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public static partial class LuaFormatter
{
	private static IReadOnlyList<Change> ReflowEdits(string source, ParserConfig config, int width, bool spaces, SourceRange? selection, int limit, Layout layout)
	{
		var plain = layout with { ReflowMultiline = false, RequireFieldSignal = true, };
		// Do not count alignment padding when measuring a possible single-line table.
		var basic = Edits(source, config, width, spaces, selection, limit, plain with { AlignFields = false, });

		IReadOnlyList<Change> Fallback()
		{
			return plain.AlignFields ? Edits(source, config, width, spaces, selection, limit, plain) : basic;
		}

		var text = Apply(source, basic);
		var tree = LuaParser.Parse(text, config);
		if (tree.HasSyntaxErrors)
		{
			return Fallback();
		}

		int first        = selection?.Start ?? 0, last = text.Length - (source.Length - (selection?.End ?? source.Length));
		var tokens       = new LuaLexer(text, config.LexerConfig).Tokenize().Where(t => t.Kind is not (TkWhitespace or TkEndOfLine or TkEof)).ToArray();
		var offsets      = tokens.Select((t, i) => (t.Range.Start, i)).ToDictionary(x => x.Start, x => x.i);
		// A named function's ClosureExpr can start at the same '(' as its ParamList.
		// Block only candidates containing the entire protected child, not its own parameters.
		var blocked      = new Dictionary<int, int>();
		var replacements = new Dictionary<int, string>();
		var candidates   = new List<(int Left, int Right)>();
		var (disabled, _) = FormattingDisabledRanges(text, tokens);

		bool Protected(int start, int end)
		{
			return disabled.Any(r => start < r.End && end > r.Start);
		}

		foreach (var n in tree.Root.DescendantsAndSelf())
		{
			var table = n.SyntaxKind is TableObjectExpr or TableArrayExpr;
			var eligible = n.SyntaxKind switch
			{
				CallArgList                       => !layout.PreferCallArgsLayoutFromSource && layout.CallArgsExpand == Expansion.Auto,
				ParamList                         => layout.FuncParamsExpand == Expansion.Auto,
				// Alignment only applies to rows that remain multiline after the fit check.
				TableObjectExpr or TableArrayExpr => layout.TableExpand == Expansion.Never || (!layout.PreferTableLayoutFromSource && layout.TableExpand == Expansion.Auto),
				BinaryExpr or ParenExpr           => true,
				_                                 => false,
			};
			if (!eligible && n.SyntaxKind is not (CallArgList or ParamList or TableObjectExpr or TableArrayExpr or ClosureExpr))
			{
				continue;
			}

			if (!offsets.TryGetValue(n.Start, out var left) || n.Start < first || n.End > last)
			{
				continue;
			}

			var right = left;
			while (right + 1 < tokens.Length && tokens[right + 1].Range.Start < n.End)
			{
				right++;
			}

			if (left == right || !text.AsSpan(n.Start, n.End - n.Start).ContainsAny('\r', '\n'))
			{
				continue;
			}

			if (!eligible)
			{
				blocked[left] = Math.Min(right, blocked.GetValueOrDefault(left, int.MaxValue));
				continue;
			}

			if (table && tokens[right].Kind != TkRightBrace)
			{
				continue;
			}

			if (table && layout.TableExpand == Expansion.Auto && n.Parent is { } statement &&
				statement.SyntaxKind is AssignStat or LocalStat or ReturnStat &&
				statement.ChildTokens().Any(t => t.TokenKind == TkComma && t.Start >= n.End))
			{
				blocked[left] = right;
				continue;
			}

			if (table && layout.TableExpand == Expansion.Auto && (n.Parent?.SyntaxKind is TableFieldAssign or CallArgList ||
				n.ChildNodes().Any(f => f.ChildNodes().Any(child => child.SyntaxKind is TableObjectExpr or TableArrayExpr && text.AsSpan(child.Start, child.End - child.Start).ContainsAny('\r', '\n')))) && layout.AlignFields)
			{
				blocked[left] = right;
				continue;
			}

			candidates.Add((left, right));
		}

		var tab = Math.Clamp(width, 1, 32);

		int Columns(ReadOnlySpan<char> s)
		{
			return s.Length + s.Count('\t') * (tab - 1);
		}

		bool Multiline(int i)
		{
			return text.AsSpan(tokens[i - 1].Range.End, tokens[i].Range.Start - tokens[i - 1].Range.End).ContainsAny('\r', '\n');
		}

		// Shortest spans first. An outer candidate may reuse an already packed child.
		foreach (var (left, right) in candidates.OrderBy(x => x.Right - x.Left))
		{
			int a = left, b = right;
			while (a > 0 && (!Multiline(a) || replacements.ContainsKey(a)))
			{
				a--;
			}

			while (b + 1 < tokens.Length && (!Multiline(b + 1) || replacements.ContainsKey(b + 1)))
			{
				b++;
			}

			var start = tokens[a].Range.Start;
			if (Protected(start, tokens[b].Range.End))
			{
				continue;
			}

			var line    = text.LastIndexOfAny(['\r', '\n',], start) + 1;
			var columns = Columns(text.AsSpan(line, start - line));
			var pending = new List<(int Index, string Gap)>();
			var safe    = true;
			for (var i = a; i <= b; i++)
			{
				var t = tokens[i];
				if (t.Kind is TkShortComment or TkLongComment || text.AsSpan(t.Range.Start, t.Range.Length).ContainsAny('\r', '\n') ||
					(i >= left && i <= right && blocked.TryGetValue(i, out var protectedEnd) && protectedEnd <= right))
				{
					safe = false;
					break;
				}

				columns += t.Range.Length;
				if (i == a)
				{
					continue;
				}

				if (replacements.TryGetValue(i, out var existing))
				{
					columns += existing.Length;
					continue;
				}

				var prev = tokens[i - 1];
				var gap  = text.AsSpan(prev.Range.End, t.Range.Start - prev.Range.End);
				if (!gap.ContainsAny('\r', '\n'))
				{
					columns += Columns(gap);
					continue;
				}

				if (prev.Range.End < first || t.Range.Start > last || gap.Count('\n') > 1 || gap.Count('\r') > 1)
				{
					safe = false;
					break;
				}

				var join = (prev.Kind, t.Kind) switch
				{
					(TkLeftParen, TkRightParen) or (TkLeftBrace, TkRightBrace) => "",
					(TkLeftParen, _) or (_, TkRightParen)                      => layout.Spacing.Parens ? " " : "",
					(TkLeftBrace, _) or (_, TkRightBrace)                      => layout.Spacing.Braces ? " " : "",
					(_, TkComma or TkSemicolon)                                => "",
					_                                                          => " ",
				};
				pending.Add((i, join));
				columns += join.Length;
			}

			if (!safe || (limit > 0 && columns > limit))
			{
				continue;
			}

			foreach (var (i, gap) in pending)
			{
				replacements[i] = gap;
			}
		}

		// A multiline operand need not be flattened to join a short comparison
		// tail: only the closing line and the operator's whitespace are involved.
		foreach (var n in tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == BinaryExpr))
		{
			if ((!layout.PreferBinaryChainOperandPerLine && LegacyBooleanComparison(n)) ||
				n.Start < first || n.End > last || Protected(n.Start, n.End) || n.ChildNodes().Where(x => x.SyntaxKind != Comment).ToArray() is not [var lhs, var rhs,] ||
				lhs.SyntaxKind != CallExpr || rhs.SyntaxKind is not (LiteralExpr or NameExpr) ||
				!text.AsSpan(lhs.Start, lhs.End - lhs.Start).ContainsAny('\r', '\n'))
			{
				continue;
			}

			var op = n.ChildTokens().FirstOrDefault(t => t.TokenKind is TkEq or TkNe or TkLt or TkLe or TkGt or TkGe);
			if (op == null || !offsets.TryGetValue(op.Start, out var i) || i == 0 || tokens[i - 1].Kind != TkRightParen)
			{
				continue;
			}

			var gap = text.AsSpan(tokens[i - 1].Range.End, op.Start - tokens[i - 1].Range.End);
			if (!gap.Trim().IsEmpty || !Multiline(i) || gap.Count('\n') > 1 || gap.Count('\r') > 1)
			{
				continue;
			}

			var closeLine = text.LastIndexOfAny(['\r', '\n',], tokens[i - 1].Range.Start) + 1;
			var tailEnd   = text.IndexOfAny(['\r', '\n',], op.Start);
			if (tailEnd < 0)
			{
				tailEnd = text.Length;
			}

			if (rhs.End > tailEnd || (limit > 0 && Columns(text.AsSpan(closeLine, tokens[i - 1].Range.End - closeLine)) + 1 + Columns(text.AsSpan(op.Start, tailEnd - op.Start)) > limit))
			{
				continue;
			}

			replacements[i] = " ";
		}

		// Keep the call delimiter attached to its final expanded table payload.
		// The payload itself remains multiline; only the whitespace between closers changes.
		foreach (var args in tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == CallArgList))
		{
			if (layout.CallArgsExpand != Expansion.Auto || layout.PreferCallArgsLayoutFromSource ||
				args.Start < first || args.End > last || Protected(args.Start, args.End) ||
				args.FirstToken(TkLeftParen) is not { } open || args.FirstToken(TkRightParen) is not { } close ||
				args.ChildNodes().LastOrDefault(n => n.SyntaxKind != Comment) is not { SyntaxKind: TableObjectExpr or TableArrayExpr, } table ||
				!offsets.TryGetValue(close.Start, out var i) || i == 0 || tokens[i - 1].Kind != TkRightBrace ||
				tokens[i - 1].Range.End != table.End)
			{
				continue;
			}

			if (text.AsSpan(open.End, table.Start - open.End).ContainsAny('\r', '\n') ||
				!text.AsSpan(table.Start, table.End - table.Start).ContainsAny('\r', '\n'))
			{
				continue;
			}

			var gap = text.AsSpan(table.End, close.Start - table.End);
			if (gap.Trim().IsEmpty && gap.ContainsAny('\r', '\n') && gap.Count('\n') <= 1 && gap.Count('\r') <= 1)

			{
				replacements[i] = layout.Spacing.Parens ? " " : "";
			}
		}

		if (replacements.Count == 0)
		{
			return Fallback();
		}

		var edits  = replacements.OrderBy(p => p.Key).Select(p => new Change(SourceRange.FromStartEnd(tokens[p.Key - 1].Range.End, tokens[p.Key].Range.Start), p.Value)).ToArray();
		var packed = Apply(text, edits);
		var parsed = LuaParser.Parse(packed, config);
		if (parsed.HasSyntaxErrors || !Shape(tree.Root).SequenceEqual(Shape(parsed.Root)))
		{
			return Fallback();
		}

		var actual = new LuaLexer(packed, config.LexerConfig).Tokenize().Where(t => t.Kind is not (TkWhitespace or TkEndOfLine or TkEof));
		if (!tokens.Select(t => (t.Kind, text[t.Range.Start..t.Range.End])).SequenceEqual(actual.Select(t => (t.Kind, packed[t.Range.Start..t.Range.End]))))
		{
			return Fallback();
		}

		var suffix = text.Length - last;
		var range  = selection ?? new SourceRange(0, source.Length);
		var final  = Format(packed, config, width, spaces, selection.HasValue ? SourceRange.FromStartEnd(first, packed.Length - suffix) : null, limit, plain);
		if (selection.HasValue && (final.Length < first + suffix ||
			!final.AsSpan(0, first).SequenceEqual(source.AsSpan(0, first)) ||
			!final.AsSpan(final.Length - suffix).SequenceEqual(source.AsSpan(source.Length - suffix))))
		{
			return Fallback();
		}

		if (final == source)
		{
			return [];
		}

		return [new(range, final[first..(final.Length - suffix)]),];
	}
}
