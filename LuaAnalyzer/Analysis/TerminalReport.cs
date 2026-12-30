using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

internal static class TerminalReport
{
	private static readonly string[] Levels = ["", "error", "warning", "info", "hint",];

	private static IEnumerable<string> Counts(int[] totals)
	{
		for (var i = 1; i <= 4; i++)
		{
			if (totals[i] > 0)
			{
				yield return $"{totals[i]} {Levels[i]}" + (i != 3 && totals[i] > 1 ? "s" : "");
			}
		}
	}

	internal static int Write(IEnumerable<(string Path, SemanticModel Model)> files, TextWriter writer, string root, DiagnosticSeverity threshold, bool strict, string locale)
	{
		var total = new int[5];
		var color = ReferenceEquals(writer, Console.Out) && !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("NO_COLOR") == null;

		string Paint(string s, int code)
		{
			return color ? $"\u001b[1;{code}m{s}\u001b[0m" : s;
		}

		foreach (var (path, model) in files.OrderBy(x => x.Path, StringComparer.Ordinal))
		{
			var issues = model.Diagnostics.Where(d => d.Severity <= threshold).OrderBy(d => d.Range.Start).ToArray();
			if (issues.Length == 0)
			{
				continue;
			}

			var counts = new int[5];
			foreach (var d in issues)
			{
				counts[(int)d.Severity]++;
				total[(int)d.Severity]++;
			}

			var file = path.Replace('\\', '/');
			writer.WriteLine(Paint($"--- {file} [{string.Join(", ", Counts(counts))}]", 36));
			var text  = model.SyntaxTree.Root.GetText();
			var index = LineIndex.Parse(text);
			var lines = text.ReplaceLineEndings("\n").Split('\n');
			var last  = lines.Length - 1;
			if (last > 0 && lines[last].Length == 0)
			{
				last--;
			}

			foreach (var d in issues)
			{
				var (a, col) = index.GetLineCol(d.Range.Start, text) ?? (0, 0);
				var (b, end) = index.GetLineCol(d.Range.End,   text) ?? (a, col);
				int level = (int)d.Severity, tint = level switch { 1 => 31, 2 => 33, 3 => 35, _ => 36, };
				writer.WriteLine($"{Paint(Levels[level], tint)}: {DiagnosticMessages.Render(d, locale)} [{d.Code}]");
				writer.WriteLine($"  --> {file}:{a + 1}:{col + 1}");
				writer.WriteLine();
				int limit = Math.Min(last, b + 1), width = (limit + 1).ToString().Length;
				for (var i = Math.Max(0, a - 1); i <= limit; i++)
				{
					var line = lines[i];
					if (color && i >= a && i <= b)
					{
						int left = i == a ? Math.Min(col, line.Length) : 0, right = i == b ? Math.Clamp(end, left, line.Length) : line.Length;
						line = line[..left] + Paint(line[left..right], tint) + line[right..];
					}

					writer.WriteLine("  " + (i + 1).ToString().PadLeft(width) + (color ? " │ " : " | ") + line);
				}

				writer.WriteLine();
			}

			writer.WriteLine();
		}

		if (total.Sum() == 0)
		{
			writer.WriteLine(Paint("No issues found", 32));
			return 0;
		}

		writer.WriteLine();
		writer.WriteLine(Paint("Summary", 36));
		foreach (var count in Counts(total))
		{
			writer.WriteLine("  " + count);
		}

		writer.WriteLine();
		writer.WriteLine(total[1] > 0 ? Paint("Check failed", 31) : total[2] > 0 ? Paint("Check completed with warnings", 33) : Paint("Check successful", 32));
		return total[1] > 0 || (strict && total[2] > 0) ? 1 : 0;
	}
}
