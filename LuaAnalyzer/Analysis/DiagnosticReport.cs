using LuaAnalyzer.Parser;
using System.Text.Json;

namespace LuaAnalyzer.Analysis;

public static class DiagnosticReport
{
	public enum Format
	{
		Text,
		FlatJson,
		Json,
		Sarif,
		Github,
	}

	public static int Write(IEnumerable<(string Path, SemanticModel Model)> files, TextWriter output, bool json)
	{
		return Write(files, output, json ? Format.FlatJson : Format.Text);
	}

	internal static string Chinese(string code, string message)
	{
		if (message == "Implicit self is never used; use '.' instead of ':'.")
		{
			return "未使用隐式参数 self，请用点号代替冒号。";
		}

		if (message == "A path reaches the end of the function without returning a value.")
		{
			return "存在未返回值就到达函数末尾的执行路径。";
		}

		if (message == "Unreachable code.")
		{
			return "无法执行到此处的代码。";
		}

		if (message == "Cannot reassign to a constant variable.")
		{
			return "不能给常量重新赋值。";
		}

		if (message == "Should not reassign to iter variable.")
		{
			return "不应给循环变量重新赋值。";
		}

		if (message == "Invalid select index.")
		{
			return "select 的索引无效。";
		}

		if (message == "Callback declares more parameters than its contract.")
		{
			return "回调函数声明的参数数量超出约定。";
		}

		var (pattern, translation) = DiagnosticCodes.Parse(code) switch
		{
			DiagnosticCode.AssignTypeMismatch                                                                  => (@"^cannot assign '(.+)' to '(.+)'$", "不能将类型 '$1' 赋给 '$2'。"),
			DiagnosticCode.PreferredLocalAlias                                                                 => (@"^Prefer local alias '(.+)'\.$", "建议使用局部别名 '$1'。"),
			DiagnosticCode.DuplicateRequire                                                                     => (@"^Module '(.+)' was already required\.$", "模块 '$1' 已经加载过。"),
			DiagnosticCode.UnresolvedRequire                                                                    => (@"^Cannot resolve module `(.+)`\.$", "无法解析模块 `$1`。"),
			DiagnosticCode.TypeNotFound                                                                        => (@"^Type `(.+)` not found\.$", "找不到类型 `$1`。"),
			DiagnosticCode.DuplicateType                                                                        => (@"^Duplicate type '(.+)'\.$", "类型 '$1' 重复定义。"),
			DiagnosticCode.UnknownDocTag                                                                       => (@"^Unknown doc tag: '(.+)'\.$", "未知文档标签 '$1'。"),
			DiagnosticCode.DuplicateDocField                                                                   => (@"^Duplicate field '(.+)' in '(.+)'\.$", "'$2' 中的字段 '$1' 重复定义。"),
			DiagnosticCode.NeedCheckNil                                                                        => (@"^'(.+)' may be nil\.$", "'$1' 可能为 nil。"),
			DiagnosticCode.CallNonCallable                                                                     => (@"^Cannot call expression of type '(.+)'\.$", "不能调用类型为 '$1' 的表达式。"),
			DiagnosticCode.MissingFields                                                                        => (@"^Missing fields for '(.+)': (.+)\.$", "类型 '$1' 缺少字段：$2。"),
			DiagnosticCode.MissingParameter                                                                     => (@"^Expected (\d+) argument\(s\), got (\d+)\. Missing: (.+)\.$", "需要 $1 个参数，实际为 $2 个，缺少：$3。"),
			DiagnosticCode.RedundantParameter                                                                   => (@"^Expected at most (\d+) argument\(s\), got (\d+)\.$", "最多允许 $1 个参数，实际为 $2 个。"),
			DiagnosticCode.ParamTypeMismatch                                                                   => (@"^Argument (\d+) type '(.+)' is not assignable to '(.+)'\.$", "第 $1 个参数的类型 '$2' 不能赋给 '$3'。"),
			DiagnosticCode.UndefinedField when message.StartsWith("undefined field ", StringComparison.Ordinal) => (@"^undefined field '(.+)' on '(.+)'$", "类型 '$2' 未定义字段 '$1'。"),
			DiagnosticCode.UndefinedGlobal                                                                      => (@"^undefined global '(.+)'$", "未定义的全局变量 '$1'"),
			DiagnosticCode.UndefinedDocParam                                                                   => (@"^Undefined doc param: '(.+)'\.$", "文档参数 '$1' 未定义。"),
			DiagnosticCode.UndefinedField                                                                       => (@"^Undefined export field `(.+)`\.$", "未定义的导出字段 `$1`。"),
			DiagnosticCode.RedefinedLocal                                                                       => (@"^Redefined local variable '(.+)'\.$", "重复定义局部变量 '$1'。"),
			DiagnosticCode.Unused                                                                                => (@"^(.+) is never used; prefix it with an underscore: _\1\.$", "未使用 $1，可将其改名为 _$1。"),
			DiagnosticCode.MissingReturnValue                                                                  => (@"^Expected at least (\d+) return value\(s\), got (\d+)\.$", "至少需要 $1 个返回值，实际为 $2 个。"),
			DiagnosticCode.RedundantReturnValue                                                                => (@"^Expected at most (\d+) return value\(s\), got (\d+)\.$", "最多允许 $1 个返回值，实际为 $2 个。"),
			_                                                                                       => (null, null),
		};
		return pattern == null ? message : System.Text.RegularExpressions.Regex.Replace(message, pattern, translation);
	}

	private static string GithubPath(string path, string root)
	{
		static string Normalize(string value)
		{
			return value.Replace('\\', '/') switch
			{
				var s when s.StartsWith("//?/UNC/", StringComparison.OrdinalIgnoreCase) => "//" + s[8..],
				var s when s.StartsWith("//?/",     StringComparison.Ordinal)           => s[4..],
				var s                                                                   => s,
			};
		}

		var file = Normalize(path);
		if (string.IsNullOrEmpty(root))
		{
			return file;
		}

		var relative = Path.GetRelativePath(Normalize(root), file).Replace('\\', '/');
		return relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? file : relative;
	}

	private static string Escape(string value)
	{
		return value.Replace("%", "%25").Replace("\r", "%0D").Replace("\n", "%0A");
	}

	public static int Write
	(
		IEnumerable<(string Path, SemanticModel Model)> files,
		TextWriter                                      output,
		Format                                          format,
		DiagnosticSeverity                              threshold        = DiagnosticSeverity.Hint,
		bool                                            warningsAsErrors = false,
		string                                          root             = null,
		bool                                            chinese          = false,
		string                                          locale           = null,
		bool                                            upstream         = false
	)
	{
		if (upstream)
		{
			locale ??= chinese ? "zh_CN" : "en";
		}

		if (upstream && format == Format.Text)
		{
			return TerminalReport.Write(files, output, root, threshold, warningsAsErrors, locale);
		}

		var options = new JsonSerializerOptions { WriteIndented = upstream, };
		var rows    = new List<object>();
		var errors  = false;
		foreach (var (path, model) in files.OrderBy(f => f.Path, StringComparer.Ordinal))
		{
			var text        = model.SyntaxTree.Root.GetText();
			var index       = LineIndex.Parse(text);
			var diagnostics = new List<object>();
			foreach (var d in model.Diagnostics.OrderBy(d => d.Range.Start).ThenBy(d => d.Code, StringComparer.Ordinal))
			{
				if (d.Severity > threshold)
				{
					continue;
				}

				errors          |= d.Severity == DiagnosticSeverity.Error || (warningsAsErrors && d.Severity == DiagnosticSeverity.Warning);
				var (line, col) =  index.GetLineCol(d.Range.Start, text) ?? (0, 0);
				var (el, ec)    =  index.GetLineCol(d.Range.End,   text) ?? (line, col);
				var level     = d.Severity switch { DiagnosticSeverity.Error => "error", DiagnosticSeverity.Warning => "warning", _ => "note", };
				var localized = locale == null && chinese ? Chinese(d.Code, d.Message) : DiagnosticMessages.Render(d, locale);
				switch (format)
				{
					case Format.Text:
						output.WriteLine($"{path}:{line + 1}:{col + 1}: {d.Severity} {d.Code}: {localized}");
						break;
					case Format.FlatJson:
						rows.Add(new { path, line = line + 1, column = col + 1, length = d.Range.Length, severity = d.Severity.ToString(), code = d.Code, message = localized, });
						break;
					case Format.Json:
						var range = new { start = new { line, character = col, }, end = new { line = el, character = ec, }, };
						var tag   = d.Kind switch { DiagnosticCode.Unused or DiagnosticCode.UnreachableCode => 1, DiagnosticCode.Deprecated => 2, _ => 0, };
						if (tag == 0)
						{
							diagnostics.Add(new { range, severity = (int)d.Severity, code = d.Code, source = "EmmyLua", message = localized, });
						}
						else
						{
							diagnostics.Add(new { range, severity = (int)d.Severity, code = d.Code, source = "EmmyLua", message = localized, tags = new[] { tag, }, });
						}

						break;
					case Format.Github:
						var file = upstream && path == root ? "" : GithubPath(path, root);
						file = Escape(file.Replace('\\', '/')).Replace(":", "%3A").Replace(",", "%2C");
						var command = level == "note" ? "notice" : level;
						output.WriteLine($"::{command} file={file},line={line + 1},col={col + 1},endLine={el + 1},endColumn={ec + 1}::{Escape(localized)}");
						break;
					case Format.Sarif:
						var region           = new { startLine = line + 1, startColumn = col + 1, endLine = el + 1, endColumn = ec + 1, };
						var artifactLocation = new { uri       = new Uri(Path.GetFullPath(path)).AbsoluteUri, };
						var locations        = new[] { new { physicalLocation       = new { artifactLocation, region, }, }, };
						rows.Add(new { ruleId = d.Code, level, message = new { text = localized, }, locations, });
						break;
					default: throw new ArgumentOutOfRangeException(nameof(format));
				}
			}

			if (format == Format.Json)
			{
				rows.Add(new { file = upstream ? path.Replace('\\', '/') : path, diagnostics, });
			}
		}

		if (format == Format.Sarif)
		{
			object driver = upstream ? new { name = "emmylua_check", version = MaintenanceCommand.ToolVersion("emmylua_check"), informationUri = "https://github.com/EmmyLuaLs/emmylua-analyzer-rust", organization = "EmmyLuaLs", } : new { name = "LuaAnalyzer", version = typeof(DiagnosticReport).Assembly.GetName().Version.ToString(), };
			object runs   = upstream ? new[] { new { tool = new { driver, }, results = rows, }, } : new[] { new { tool = new { driver, }, columnKind = "utf16CodeUnits", results = rows, }, };
			output.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object>
			{
				["version"] = "2.1.0",
				["$schema"] = "https://raw.githubusercontent.com/oasis-tcs/sarif-spec/master/Schemata/sarif-schema-2.1.0.json",
				["runs"]    = runs,
			}, options));
		}
		else if (format is Format.Json or Format.FlatJson)
		{
			output.WriteLine(JsonSerializer.Serialize(rows, options));
		}

		return errors ? 1 : 0;
	}
}
