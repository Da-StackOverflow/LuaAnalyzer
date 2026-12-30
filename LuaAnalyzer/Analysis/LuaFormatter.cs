using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public static partial class LuaFormatter
{
	public readonly record struct Change(SourceRange Range, string Text);

	public enum Expansion
	{
		Auto,
		Always,
		Never,
	}

	public sealed record SpacingOptions(
		bool Call     = false,
		bool Function = false,
		bool Lambda   = false,
		bool Parens   = false,
		bool Brackets = false,
		bool Braces   = false,
		bool Assign   = true,
		bool Math     = true,
		bool Concat   = true);

	public sealed record Layout(
		int       MaxBlankLines                   = 1,
		bool      PreferBinaryChainOperandPerLine = false,
		Expansion TableExpand                     = Expansion.Auto,
		Expansion CallArgsExpand                  = Expansion.Auto,
		Expansion FuncParamsExpand                = Expansion.Auto)
	{
		public   Separator?     TrailingComma                   { get; init; }
		public   Separator?     TableSeparator                  { get; init; }
		public   CallStyle      CallParens                      { get; init; }
		public   LambdaStyle    SimpleLambda                    { get; init; }
		public   bool           PreserveSemicolon               { get; init; } = true;
		public   bool           AlignAssignments                { get; init; }
		public   bool           AlignFields                     { get; init; }
		public   bool           ReflowMultiline                 { get; init; }
		internal bool           RequireFieldSignal              { get; init; }
		public   bool           PreferCallArgsLayoutFromSource  { get; init; }
		public   bool           PreferTableLayoutFromSource     { get; init; }
		public   bool           PreferChainBreakOnStatementTail { get; init; }
		public   string         Newline                         { get; init; }
		public   bool?          FinalNewline                    { get; init; }
		public   string         QuoteStyle                      { get; init; } = "preserve";
		public   int            CommentSpaces                   { get; init; } = 1;
		public   CommentOptions Comments                        { get; init; } = new();
		public   DocOptions     Docs                            { get; init; } = new();
		internal bool           ExpandLambdaCalls               { get; init; }
		internal bool           SkipDocs                        { get; init; }
		internal bool           AcrossComments                  { get; init; }
		public   SpacingOptions Spacing                         { get; init; } = new();
	}

	private static (List<(int Start, int End)> Ranges, bool Unclosed) FormattingDisabledRanges(string source, IEnumerable<LuaTokenData> tokens)
	{
		var ranges   = new List<(int Start, int End)>();
		var disabled = new Dictionary<int, int>();
		var level    = 0;
		foreach (var token in tokens)
		{
			if (level > 0 && token.Kind is TkEnd or TkUntil or TkElse or TkElseIf or TkRightBrace)
			{
				if (disabled.Remove(level, out var start))
				{
					ranges.Add((start, token.Range.Start));
				}

				level--;
			}

			if (token.Kind is TkThen or TkElse or TkDo or TkFunction or TkRepeat or TkLeftBrace)
			{
				level++;
			}

			if (token.Kind != TkShortComment || token.Range.Length < 2)
			{
				continue;
			}

			var body = source.AsSpan(token.Range.Start + 2, token.Range.Length - 2).TrimStart();
			if (!body.StartsWith("fmt:", StringComparison.Ordinal))
			{
				continue;
			}

			body = body[4..].TrimStart();
			var boundary = body.IndexOfAny(' ', '\t');
			if (boundary >= 0)
			{
				body = body[..boundary];
			}

			if (body.SequenceEqual("off"))
			{
				disabled.TryAdd(level, token.Range.Start);
			}
			else if (body.SequenceEqual("on") && disabled.Remove(level, out var begin))
			{
				ranges.Add((begin, token.Range.End));
			}
		}

		foreach (var begin in disabled.Values)
		{
			ranges.Add((begin, source.Length));
		}

		return (ranges, disabled.Count > 0);
	}

	public static IReadOnlyList<Change> Edits(string source, ParserConfig config = null, int width = 4, bool spaces = true, SourceRange? selection = null, int maxLineWidth = 120, Layout layout = null)
	{
		config ??= ParserConfig.Default;
		layout ??= new();
		if (!layout.SkipDocs && source.Contains("---", StringComparison.Ordinal))

		{
			return DocEdits(source, config, width, spaces, selection, maxLineWidth, layout);
		}

		if (layout.Comments is { } options && options != new CommentOptions() && source.Contains("--", StringComparison.Ordinal))

		{
			return CommentEdits(source, config, width, spaces, selection, maxLineWidth, layout);
		}

		if (layout.ReflowMultiline && source.AsSpan().ContainsAny('\r', '\n'))

		{
			return ReflowEdits(source, config, width, spaces, selection, maxLineWidth, layout);
		}

		var tokens = new LuaLexer(source, config.LexerConfig).Tokenize();
		var (protectedRanges, unclosed) = FormattingDisabledRanges(source, tokens);
		if (selection == null && NeedsStructure(layout) && protectedRanges.Count == 0)

		{
			return StructuralEdits(source, config, width, spaces, maxLineWidth, layout);
		}

		var unit         = spaces ? new(' ', Math.Clamp(width, 1, 32)) : "\t";
		var changes      = new List<Change>();
		var parsedSource = LuaParser.Parse(source, config);
		if (parsedSource.HasSyntaxErrors && (layout.RequireFieldSignal || layout.ReflowMultiline))
		{
			return [];
		}

		var root = parsedSource.Root;
		if (layout.RequireFieldSignal || layout.ReflowMultiline)
		{
			// The upstream formatter leaves a parenthesized tail containing a
			// trailing comma and standalone short comment in its original layout.
			var significant = tokens.Where(t => t.Kind is not (TkWhitespace or TkEndOfLine or TkEof)).ToArray();
			var indices     = significant.Select((t, i) => (t.Range.Start, i)).ToDictionary(p => p.Start, p => p.i);
			foreach (var expr in root.DescendantsAndSelf().Where(n => n.SyntaxKind is LuaSyntaxKind.IndexExpr or LuaSyntaxKind.ParenExpr))
			{
				var index = expr.SyntaxKind == LuaSyntaxKind.IndexExpr;
				if (expr.FirstToken(index ? TkLeftBracket : TkLeftParen) is not { } left ||
					expr.FirstToken(index ? TkRightBracket : TkRightParen) is not { } right ||
					!indices.TryGetValue(left.Start, out var openIndex) || !indices.TryGetValue(right.Start, out var closeIndex) || closeIndex <= openIndex + 1)
				{
					continue;
				}

				var next = significant[openIndex + 1];
				if (next.Kind == TkShortComment && source.AsSpan(left.End, next.Range.Start - left.End).ContainsAny('\r', '\n'))

				{
					protectedRanges.Add((left.End, right.Start));
				}
			}

			foreach (var list in root.DescendantsAndSelf().Where(n => n.SyntaxKind is LuaSyntaxKind.ParamList or LuaSyntaxKind.CallArgList))
			{
				if (list.FirstToken(TkLeftParen) is not { } open || list.FirstToken(TkRightParen) is not { } close ||
					!indices.TryGetValue(close.Start, out var i))
				{
					continue;
				}

				var j = i - 1;
				while (j >= 0 && significant[j].Kind == TkShortComment)
				{
					j--;
				}

				if (j < 0 || j == i - 1 || significant[j].Kind != TkComma || significant[j].Range.Start <= open.Start ||
					!source.AsSpan(significant[j].Range.End, significant[j + 1].Range.Start - significant[j].Range.End).ContainsAny('\r', '\n'))
				{
					continue;
				}

				protectedRanges.Add((open.Start, close.End));
			}
		}

		var unary = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.UnaryExpr)
						.SelectMany(n => n.ChildTokens()).Where(t => t.TokenKind is TkMinus or TkLen or TkBitXor).Select(t => t.Start).ToHashSet();
		var gaps = new List<LayoutGap>();
		var operators = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.BinaryExpr)
							.SelectMany(n => n.ChildTokens()).Where(t => LuaOperators.ToBinaryOperator(t.TokenKind) != BinaryOperator.OpNop).Select(t => t.Start).ToHashSet();
		var functionBodies = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.ParamList)
								 .Select(n => n.FirstToken(TkRightParen)).Where(t => t != null).Select(t => t.Start).ToHashSet();
		// A callback opened on the call's own line shares its anchor with the call.
		var sharedCalls = new HashSet<int>();
		if (layout.RequireFieldSignal || layout.ReflowMultiline)

		{
			foreach (var args in root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.CallArgList))
			{
				if (args.FirstToken(TkLeftParen) is not { } open || args.FirstToken(TkRightParen) is not { } close ||
					InlineMultilineArgument(args, source) is not { } argument ||
					(layout.ExpandLambdaCalls && argument.SyntaxKind == LuaSyntaxKind.ClosureExpr))
				{
					continue;
				}

				sharedCalls.Add(open.Start);
				sharedCalls.Add(close.Start);
			}
		}

		var preserveLambdaGap = new HashSet<int>();
		if (layout.RequireFieldSignal || layout.ReflowMultiline)

		{
			foreach (var closure in root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.ClosureExpr))
			{
				var owner = closure.Parent;
				if (owner?.SyntaxKind is not (LuaSyntaxKind.ReturnStat or LuaSyntaxKind.LocalStat or LuaSyntaxKind.AssignStat) ||
					!owner.ChildTokens().Any(t => t.TokenKind == TkComma && t.Start >= closure.End) ||
					!source.AsSpan(closure.Start, closure.End - closure.Start).ContainsAny('\r', '\n'))
				{
					continue;
				}

				if (closure.FirstChild(LuaSyntaxKind.ParamList)?.FirstToken(TkLeftParen) is { } paren)
				{
					preserveLambdaGap.Add(paren.Start);
				}
			}
		}

		var parameters = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.ParamList)
							 .Select(n => n.FirstToken(TkLeftParen)).Where(t => t != null).Select(t => t.Start).ToHashSet();
		var ternaryColons = new HashSet<int>();
		var shortArrows   = new HashSet<int>();
		var tightAfter    = new HashSet<int>();
		var tightBefore   = new HashSet<int>();
		foreach (var node in root.DescendantsAndSelf())
		{
			if (node.SyntaxKind == LuaSyntaxKind.ClosureExpr && node.FirstToken(TkArrow) is { } arrow)
			{
				shortArrows.Add(arrow.Start);
			}

			if (node.SyntaxKind == LuaSyntaxKind.TernaryExpr && node.FirstToken(TkColon) is { } colon)
			{
				ternaryColons.Add(colon.Start);
			}

			if (node.SyntaxKind is not (LuaSyntaxKind.Attribute or LuaSyntaxKind.LabelStat or LuaSyntaxKind.ParamList))
			{
				continue;
			}

			var delimiters = node.ChildTokens().Where(t => t.TokenKind is TkLt or TkGt or TkDbColon or TkBitOr).ToArray();
			if (delimiters.Length == 2)
			{
				tightAfter.Add(delimiters[0].Start);
				tightBefore.Add(delimiters[1].Start);
			}
		}

		var spacing       = layout.Spacing;
		var rewrites      = new Dictionary<int, string>();
		var previousStart = -1;
		var lastContent   = tokens.Where(Significant).Select(t => t.Range.End).LastOrDefault();
		var calls = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.CallArgList)
						.Select(n => n.FirstToken(TkLeftParen)).Where(t => t != null).Select(t => t.Start).ToHashSet();
		var newline    = layout.Newline ?? (source.Contains("\r\n") ? "\r\n" : source.Contains('\n') ? "\n" : source.Contains('\r') ? "\r" : Environment.NewLine);
		var manageTail = layout.FinalNewline.HasValue && selection == null && !unclosed;

		bool Compact(LuaTokenKind k, int offset)
		{
			return k switch
			{
				TkAssign                                                        => !spacing.Assign,
				TkConcat                                                        => !spacing.Concat,
				TkPlus or TkMinus or TkMul or TkDiv or TkIDiv or TkPow or TkMod => !spacing.Math && operators.Contains(offset),
				_                                                               => false,
			};
		}

		// Empty lines between consecutive block terminators are not statement separators.
		var adjacentEnds = new HashSet<int>();
		if (layout.RequireFieldSignal || layout.ReflowMultiline)
		{
			LuaTokenData? previous = null;
			foreach (var item in tokens)
			{
				if (item.Kind is TkWhitespace or TkEndOfLine)
				{
					continue;
				}

				if (item.Kind == TkEnd && previous is { Kind: TkEnd, } precedingEnd)

				{
					adjacentEnds.Add(precedingEnd.Range.Start);
				}

				previous = item;
			}
		}

		int depth  = 0, end = 0, blankLines = 0;
		var prefix = false;
		var prev   = None;

		void Replace(int start, int stop, string value)
		{
			if (protectedRanges.Any(r => stop >= r.Start && (start < r.End || (start == source.Length && r.End == start))))
			{
				return;
			}

			if (selection is { } range && (start < range.Start || stop > range.End || start >= range.End))
			{
				return;
			}

			if (!source.AsSpan(start, stop - start).SequenceEqual(value))
			{
				changes.Add(new(new(start, stop - start), value));
			}
		}

		foreach (var token in tokens)
		{
			var kind = token.Kind;
			if (kind is TkWhitespace or TkEof)
			{
				continue;
			}

			var start = token.Range.Start;
			if (manageTail && start >= lastContent)
			{
				break;
			}

			if (kind == TkString && layout.QuoteStyle is "single" or "double")
			{
				var raw    = source[start..token.Range.End];
				var target = layout.QuoteStyle == "single" ? '\'' : '"';
				if (CanRequote(raw, target))
				{
					var quoted = new System.Text.StringBuilder(raw.Length).Append(target);
					for (var j = 1; j < raw.Length - 1; j++)
					{
						if (raw[j] != '\\')
						{
							quoted.Append(raw[j]);
							continue;
						}

						// Consume escapes in pairs; only the old delimiter loses its escape.
						if (raw[++j] != raw[0])
						{
							quoted.Append('\\');
						}

						quoted.Append(raw[j]);
					}

					var replacement = quoted.Append(target).ToString();
					var count       = changes.Count;
					Replace(start, token.Range.End, replacement);
					if (changes.Count != count)
					{
						rewrites[start] = replacement;
					}
				}
			}

			if (kind is TkEndOfLine)
			{
				var excess = prev == None && ++blankLines > (adjacentEnds.Contains(previousStart) ? 0 : Math.Max(0, layout.MaxBlankLines));
				if (excess)
				{
					Replace(end, token.Range.End, "");
				}
				else
				{
					Replace(end, start, "");
					if (layout.Newline is "\n" or "\r\n")
					{
						Replace(start, token.Range.End, layout.Newline);
					}
				}

				end    = token.Range.End;
				prev   = None;
				prefix = false;
				continue;
			}

			if (!sharedCalls.Contains(start) && kind is TkEnd or TkUntil or TkElse or TkElseIf or TkRightBrace or TkRightParen or TkRightBracket)
			{
				depth = Math.Max(0, depth - 1);
			}

			blankLines = 0;
			var gap = source[end..start];
			var desired = prev == None                                                                                        ? string.Concat(Enumerable.Repeat(unit, Math.Min(depth, 256))) :
				kind == TkShortComment                                                                                        ? new(' ', Math.Max(prev == TkMinus ? 1 : 0, layout.CommentSpaces)) :
				kind == TkLongComment && gap.Length == 0 && prev != TkMinus                                                   ? "" :
				kind == TkLongComment || (prev == TkMinus && kind == TkMinus)                                                 ? " " :
				(prev is TkInt or TkFloat && kind == TkConcat) || (prev == TkConcat && source[start] == '.')                  ? " " :
				(prev, kind) is (TkLeftParen, TkRightParen) or (TkLeftBrace, TkRightBrace) or (TkLeftBracket, TkRightBracket) ? "" :
				(spacing.Parens && (prev == TkLeftParen || kind == TkRightParen)) ||
				(spacing.Braces && (prev == TkLeftBrace || kind == TkRightBrace)) ||
				(spacing.Brackets && (prev == TkLeftBracket || kind == TkRightBracket)) ? " " :
				prev == TkFunction && preserveLambdaGap.Contains(start)                 ? gap :
				parameters.Contains(start)                                              ? (prev == TkFunction ? spacing.Lambda : spacing.Function) ? " " : "" :
				calls.Contains(start)                                                   ? spacing.Call ? " " : "" :
				tightAfter.Contains(previousStart) || tightBefore.Contains(start)       ? "" :
				ternaryColons.Contains(start) || ternaryColons.Contains(previousStart)  ? " " :
				shortArrows.Contains(start) || shortArrows.Contains(previousStart)      ? " " :
				prev == TkMinus && unary.Contains(previousStart) && gap.Length > 0 &&
				(layout.RequireFieldSignal || layout.ReflowMultiline) && kind is TkInt or TkFloat ? " " :
				Compact(prev, previousStart) || Compact(kind, start)                              ? "" :
				prefix || prev is TkLeftParen or TkLeftBrace or TkLeftBracket or TkDot or TkColon or TkSafeNavigation ||
				kind is TkComma or TkSemicolon or TkRightParen or TkRightBrace or TkRightBracket or TkDot or TkColon or TkSafeNavigation ? "" :
				kind is TkLeftParen or TkLeftBracket && prev is TkName or TkFunction or TkRightParen or TkRightBracket                   ? "" : " ";
			var afterStandaloneComment = prev == None && (layout.RequireFieldSignal || layout.ReflowMultiline) &&
				previousStart >= 0 && source.AsSpan(previousStart).StartsWith("--", StringComparison.Ordinal) &&
				source.AsSpan(source.LastIndexOfAny(['\r', '\n',], previousStart) + 1, previousStart - source.LastIndexOfAny(['\r', '\n',], previousStart) - 1).Trim().IsEmpty;
			if (prev == None && operators.Contains(start) && !afterStandaloneComment)
			{
				desired += unit;
			}

			if (gap.All(c => c is ' ' or '\t'))
			{
				gaps.Add(new(end, token, depth, desired, prev == None));
			}

			if (!sharedCalls.Contains(start) && (kind is TkThen or TkDo or TkRepeat or TkElse or TkLeftBrace or TkLeftParen or TkLeftBracket || functionBodies.Contains(start)))
			{
				depth++;
			}

			prefix        = unary.Contains(start);
			prev          = kind;
			previousStart = start;
			end           = token.Range.End;
		}

		if (manageTail)
		{
			Replace(lastContent, source.Length, layout.FinalNewline == true && lastContent > 0 ? newline : "");
		}
		else if (source.AsSpan(end).Trim().IsEmpty && !source.AsSpan(end).ContainsAny('\n', '\r'))
		{
			Replace(end, source.Length, "");
		}

		WrapLines(source, root, gaps, operators, unit, width, maxLineWidth > 0 ? maxLineWidth : int.MaxValue, selection, protectedRanges, layout);
		foreach (var gap in gaps)
		{
			Replace(gap.Begin, gap.Token.Range.Start, gap.Space);
		}

		// Insert a missing gap before replacing a literal at the same offset.
		changes.Sort((a, b) => a.Range.Start == b.Range.Start ? a.Range.Length.CompareTo(b.Range.Length) : a.Range.Start.CompareTo(b.Range.Start));
		if (changes.Count == 0)
		{
			return changes;
		}

		// Whitespace must not turn separate tokens into a comment, long string or another operator.
		var formatted = Apply(source, changes);

		static bool Significant(LuaTokenData t)
		{
			return t.Kind is not (TkWhitespace or TkEndOfLine or TkEof);
		}

		var before = tokens.Where(Significant).Select(t => (t.Kind, rewrites.TryGetValue(t.Range.Start, out var text) ? text : source.Substring(t.Range.Start, t.Range.Length)));
		var after  = new LuaLexer(formatted, config.LexerConfig).Tokenize().Where(Significant).Select(t => (t.Kind, formatted.Substring(t.Range.Start, t.Range.Length)));
		if (!before.SequenceEqual(after))
		{
			return [];
		}

		if (changes.Any(c => c.Text.Contains('\n') || c.Text.Contains('\r')) &&
			!Shape(root).SequenceEqual(Shape(LuaParser.Parse(formatted, config).Root)))
		{
			return [];
		}

		return changes;
	}

	private static bool CanRequote(string raw, char target)
	{
		if (raw.Length < 2 || raw[0] is not ('\'' or '"') || raw[0] == target || raw[^1] != raw[0])
		{
			return false;
		}

		for (var i = 1; i < raw.Length - 1; i++)
		{
			if (raw[i] == '\\')
			{
				if (++i == raw.Length - 1)
				{
					return false;
				}
			}
			else if (raw[i] == target || raw[i] == raw[0])
			{
				return false;
			}
		}

		return true;
	}

	private static string Apply(string source, IReadOnlyList<Change> edits)
	{
		var output = new System.Text.StringBuilder();
		var offset = 0;
		foreach (var edit in edits)
		{
			output.Append(source, offset, edit.Range.Start - offset).Append(edit.Text);
			offset = edit.Range.End;
		}

		return output.Append(source, offset, source.Length - offset).ToString();
	}

	public static string Format(string source, ParserConfig config = null, int width = 4, bool spaces = true, SourceRange? selection = null, int maxLineWidth = 120, Layout layout = null)
	{
		return Apply(source, Edits(source, config, width, spaces, selection, maxLineWidth, layout));
	}
}
