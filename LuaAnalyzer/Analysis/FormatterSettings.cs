using System.Text.Json;
using Tomlyn;
using Tomlyn.Model;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Core;

namespace LuaAnalyzer.Analysis;

public sealed record FormatterSettings
{
	public Parser.LuaLanguageLevel? SyntaxLevel { get; init; }

	public static FormatterSettings RustDefaults { get; } = new()
	{
		SyntaxLevel = Parser.LuaLanguageLevel.Lua55,
		Layout = new()
		{
			FinalNewline    = true, PreserveSemicolon = false, TrailingComma = LuaFormatter.Separator.Never,
			ReflowMultiline = true, AlignFields       = true, Spacing        = new(Lambda: true, Braces: true),
			Comments = new(true, false, true, true, true, false,
				false, true, true),
		},
	};

	public int                 Width        { get; init; } = 4;
	public bool                Spaces       { get; init; } = true;
	public int                 MaxLineWidth { get; init; } = 120;
	public LuaFormatter.Layout Layout       { get; init; } = new();
	public string              SourcePath   { get; init; }

	public SortedDictionary<string, string> SettingsDifferingFromDefault()
	{
		var result   = new SortedDictionary<string, string>(StringComparer.Ordinal);
		var baseline = Toml.Parse(RustDefaults.ToToml()).ToModel();
		foreach (var (section, items) in Toml.Parse(ToToml()).ToModel())

		{
			foreach (var (key, value) in (TomlTable)items)
			{
				if (key == "reflow_multiline" || Equals(((TomlTable)baseline[section])[key], value))
				{
					continue;
				}

				result[section + "." + key] = value switch
				{
					bool flag                                                   => flag ? "true" : "false",
					string word when key == "end_of_line" && word != "preserve" => word.ToUpperInvariant(),
					string word                                                 => char.ToUpperInvariant(word[0]) + word[1..],
					_                                                           => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
				};
			}
		}

		return result;
	}

	public string ToToml()
	{
		var eol = Layout.Newline switch { "\n" => "lf", "\r\n" => "crlf", _ => "preserve", };
		var s   = Layout.Spacing;
		var c   = Layout.Comments;

		static string Toggle(string key, bool? value)
		{
			return value.HasValue ? key + " = " + value.Value.ToString().ToLowerInvariant() : "";
		}

		var result = $"""
            [indent]
            kind = "{(Spaces ? "space" : "tab")}"
            width = {Width}

            [layout]
            {Toggle("reflow_multiline", Layout.ReflowMultiline)}
            {Toggle("prefer_call_args_layout_from_source", Layout.PreferCallArgsLayoutFromSource)}
            {Toggle("prefer_table_layout_from_source", Layout.PreferTableLayoutFromSource)}
            {Toggle("prefer_chain_break_on_statement_tail", Layout.PreferChainBreakOnStatementTail)}
            max_line_width = {MaxLineWidth}
            max_blank_lines = {Layout.MaxBlankLines}
            table_expand = "{Layout.TableExpand.ToString().ToLowerInvariant()}"
            call_args_expand = "{Layout.CallArgsExpand.ToString().ToLowerInvariant()}"
            func_params_expand = "{Layout.FuncParamsExpand.ToString().ToLowerInvariant()}"
            prefer_binary_chain_operand_per_line = {Layout.PreferBinaryChainOperandPerLine.ToString().ToLowerInvariant()}

            [spacing]
            space_before_call_paren = {s.Call.ToString().ToLowerInvariant()}
            space_before_func_paren = {s.Function.ToString().ToLowerInvariant()}
            space_before_lambda_func_paren = {s.Lambda.ToString().ToLowerInvariant()}
            space_inside_parens = {s.Parens.ToString().ToLowerInvariant()}
            space_inside_brackets = {s.Brackets.ToString().ToLowerInvariant()}
            space_inside_braces = {s.Braces.ToString().ToLowerInvariant()}
            space_around_assign_operator = {s.Assign.ToString().ToLowerInvariant()}
            space_around_math_operator = {s.Math.ToString().ToLowerInvariant()}
            space_around_concat_operator = {s.Concat.ToString().ToLowerInvariant()}

            [comments]
            line_comment_min_spaces_before = {Layout.CommentSpaces}
            line_comment_min_column = {c.Column}
            {Toggle("align_line_comments", c.Align)}
            {Toggle("align_in_statements", c.Statements)}
            {Toggle("align_in_table_fields", c.Tables)}
            {Toggle("align_in_call_args", c.Calls)}
            {Toggle("align_in_params", c.Parameters)}
            {Toggle("align_across_standalone_comments", c.Across)}
            {Toggle("align_same_kind_only", c.SameKind)}
            {Toggle("space_after_comment_dash", c.Space)}

            [emmy_doc]
            {Toggle("align_tag_columns", Layout.Docs.Align)}
            {Toggle("align_reference_tags", Layout.Docs.References)}
            {Toggle("align_declaration_tags", Layout.Docs.Declarations)}
            {Toggle("align_multiline_alias_descriptions", Layout.Docs.Aliases)}
            {Toggle("space_between_tag_columns", Layout.Docs.Spaced)}
            {Toggle("compact_type_or", Layout.Docs.Compact)}
            {Toggle("space_after_description_dash", c.DescriptionSpace)}

            [align]
            continuous_assign_statement = {Layout.AlignAssignments.ToString().ToLowerInvariant()}
            table_field = {Layout.AlignFields.ToString().ToLowerInvariant()}

            [output]
            preserve_statement_semicolon = {Layout.PreserveSemicolon.ToString().ToLowerInvariant()}
            single_arg_call_parens = "{Layout.CallParens.ToString().ToLowerInvariant()}"
            simple_lambda_single_line = "{Layout.SimpleLambda.ToString().ToLowerInvariant()}"
            trailing_table_separator = "{Layout.TableSeparator?.ToString().ToLowerInvariant() ?? "inherit"}"
            end_of_line = "{eol}"
            quote_style = "{Layout.QuoteStyle}"
            """ + Environment.NewLine;
		if (SyntaxLevel is { } level)

		{
			result = "[syntax]" + Environment.NewLine + "level = \"" + level.ToString().Replace("Jit", "JIT") + "\"" + Environment.NewLine + Environment.NewLine + result;
		}

		if (Layout.TrailingComma is { } comma)
		{
			result += "trailing_comma = \"" + comma.ToString().ToLowerInvariant() + "\"" + Environment.NewLine;
		}

		return Layout.FinalNewline is bool flag ? result + "insert_final_newline = " + flag.ToString().ToLowerInvariant() + Environment.NewLine : result;
	}

	public Parser.ParserConfig ResolveParser(Parser.ParserConfig workspace = null)
	{
		return SyntaxLevel is not { } level || workspace?.Level == level ? workspace ?? Parser.ParserConfig.Default : new(level, workspace?.ExtraFeatures ?? default, workspace?.EnableEmmyLuaDoc ?? true, workspace?.SpecialLike);
	}

	public static FormatterSettings Load(string path, FormatterSettings defaults = null)
	{
		var text = File.ReadAllText(path);
		try
		{
			var result = Path.GetExtension(path).ToLowerInvariant() switch
			{
				".yaml" or ".yml" => Bind(YamlValues(text), defaults),
				".json"           => Bind(JsonValues(text), defaults),
				_                 => Parse(text, defaults),
			};
			return result with { SourcePath = Path.GetFullPath(path), };
		}
		catch (Exception ex) when (ex is FormatException or JsonException or YamlException)
		{
			throw new FormatException($"{path}: {ex.Message}", ex);
		}
	}

	public static FormatterSettings ForFile(string file, FormatterSettings defaults = null)
	{
		if (string.IsNullOrWhiteSpace(file))
		{
			file = Path.Combine(Environment.CurrentDirectory, "stdin.lua");
		}

		for (var dir = Directory.GetParent(Path.GetFullPath(file)); dir != null; dir = dir.Parent)

		{
			foreach (var ext in new[] { "toml", "json", "yaml", "yml", })

			{
				foreach (var prefix in new[] { ".luafmt.", "luafmt.", })
				{
					var path = Path.Combine(dir.FullName, prefix + ext);
					if (File.Exists(path))
					{
						return Load(path, defaults);
					}
				}
			}
		}

		return defaults ?? new();
	}

	private static bool Known(string name)
	{
		return name is "syntax" or "layout" or "output" or "indent" or "spacing" or "comments" or "align" or "emmy_doc";
	}

	public static FormatterSettings Parse(string text, FormatterSettings defaults = null)
	{
		var doc = Toml.Parse(text);
		if (doc.HasErrors)
		{
			throw new FormatException(string.Join("; ", doc.Diagnostics));
		}

		var values = new List<(string, object)>();
		foreach (var (key, value) in doc.ToModel())
		{
			if (!Known(key))
			{
				continue;
			}

			if (value is not TomlTable table)
			{
				throw new FormatException("Invalid section: " + key);
			}

			foreach (var item in table)
			{
				values.Add((key + "." + item.Key, item.Value));
			}
		}

		return Bind(values, defaults);
	}

	private static IEnumerable<(string, object)> JsonValues(string text)
	{
		using var doc = JsonDocument.Parse(text);
		if (doc.RootElement.ValueKind != JsonValueKind.Object)
		{
			throw new FormatException("Expected an object");
		}

		foreach (var section in doc.RootElement.EnumerateObject())
		{
			if (!Known(section.Name))
			{
				continue;
			}

			if (section.Value.ValueKind != JsonValueKind.Object)
			{
				throw new FormatException("Invalid section: " + section.Name);
			}

			foreach (var item in section.Value.EnumerateObject())
			{
				object value = item.Value.ValueKind switch
				{
					JsonValueKind.True or JsonValueKind.False                   => item.Value.GetBoolean(),
					JsonValueKind.Number when item.Value.TryGetInt64(out var n) => n,
					JsonValueKind.String                                        => item.Value.GetString(), _ => null,
				};
				yield return (section.Name + "." + item.Name, value);
			}
		}
	}

	private static IEnumerable<(string, object)> YamlValues(string text)
	{
		var stream = new YamlStream();
		stream.Load(new StringReader(text));
		if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode root)

		{
			throw new FormatException("Expected one YAML mapping");
		}

		foreach (var pair in root.Children)
		{
			if (pair.Key is not YamlScalarNode section || !Known(section.Value))
			{
				continue;
			}

			if (pair.Value is not YamlMappingNode map)
			{
				throw new FormatException("Invalid section: " + section.Value);
			}

			foreach (var item in map.Children)
			{
				if (item.Key is not YamlScalarNode key || item.Value is not YamlScalarNode scalar)

				{
					throw new FormatException("Expected a scalar formatter option");
				}

				object value = scalar.Value;
				if (scalar.Style == ScalarStyle.Plain)
				{
					if (bool.TryParse(scalar.Value, out var flag))
					{
						value = flag;
					}
					else if (long.TryParse(scalar.Value, out var number))
					{
						value = number;
					}
				}

				yield return (section.Value + "." + key.Value, value);
			}
		}
	}

	private static FormatterSettings Bind(IEnumerable<(string, object)> values, FormatterSettings defaults)
	{
		var current = defaults ?? new FormatterSettings();
		var layout  = current.Layout;
		var s       = layout.Spacing;
		var seen    = new HashSet<string>();
		foreach (var (key, value) in values)
		{
			FormatException Invalid()
			{
				return new("Invalid or repeated formatter setting: " + key);
			}

			if (!seen.Add(key))
			{
				throw Invalid();
			}

			int Integer(int min = 0, int max = int.MaxValue)
			{
				return value is long n && n >= min && n <= max ? (int)n : throw Invalid();
			}

			bool Flag()
			{
				return value is bool b ? b : throw Invalid();
			}

			string Word()
			{
				return value is string word ? word.ToLowerInvariant() : throw Invalid();
			}

			LuaFormatter.Expansion Mode()
			{
				return Word() switch { "auto" => LuaFormatter.Expansion.Auto, "never" => LuaFormatter.Expansion.Never, "always" => LuaFormatter.Expansion.Always, _ => throw Invalid(), };
			}

			T Choice<T>() where T : struct, Enum
			{
				return Enum.GetNames<T>().Any(n => n.ToLowerInvariant() == Word()) ? Enum.Parse<T>(Word(), true) : throw Invalid();
			}

			var c = layout.Comments;
			switch (key)
			{
				case "syntax.level":                                current = current with { SyntaxLevel = Choice<Parser.LuaLanguageLevel>(), }; break;
				case "comments.align_line_comments":                layout  = layout with { Comments = c with { Align = Flag(), }, }; break;
				case "comments.align_in_statements":                layout  = layout with { Comments = c with { Statements = Flag(), }, }; break;
				case "comments.align_in_table_fields":              layout  = layout with { Comments = c with { Tables = Flag(), }, }; break;
				case "comments.align_in_call_args":                 layout  = layout with { Comments = c with { Calls = Flag(), }, }; break;
				case "comments.align_in_params":                    layout  = layout with { Comments = c with { Parameters = Flag(), }, }; break;
				case "comments.align_across_standalone_comments":   layout  = layout with { Comments = c with { Across = Flag(), }, }; break;
				case "comments.align_same_kind_only":               layout  = layout with { Comments = c with { SameKind = Flag(), }, }; break;
				case "comments.space_after_comment_dash":           layout  = layout with { Comments = c with { Space = Flag(), }, }; break;
				case "comments.line_comment_min_column":            layout  = layout with { Comments = c with { Column = Integer(0, 65536), }, }; break;
				case "emmy_doc.align_tag_columns":                  layout  = layout with { Docs = layout.Docs with { Align = Flag(), }, }; break;
				case "emmy_doc.align_reference_tags":               layout  = layout with { Docs = layout.Docs with { References = Flag(), }, }; break;
				case "emmy_doc.align_declaration_tags":             layout  = layout with { Docs = layout.Docs with { Declarations = Flag(), }, }; break;
				case "emmy_doc.align_multiline_alias_descriptions": layout  = layout with { Docs = layout.Docs with { Aliases = Flag(), }, }; break;
				case "emmy_doc.space_between_tag_columns":          layout  = layout with { Docs = layout.Docs with { Spaced = Flag(), }, }; break;
				case "emmy_doc.compact_type_or":                    layout  = layout with { Docs = layout.Docs with { Compact = Flag(), }, }; break;
				case "emmy_doc.space_after_description_dash":       layout  = layout with { Comments = c with { DescriptionSpace = Flag(), }, }; break;
				case "output.trailing_comma":                       layout  = layout with { TrailingComma = Choice<LuaFormatter.Separator>(), }; break;
				case "output.trailing_table_separator":             layout  = layout with { TableSeparator = Word() == "inherit" ? null : Choice<LuaFormatter.Separator>(), }; break;
				case "output.single_arg_call_parens":               layout  = layout with { CallParens = Choice<LuaFormatter.CallStyle>(), }; break;
				case "output.simple_lambda_single_line":            layout  = layout with { SimpleLambda = Choice<LuaFormatter.LambdaStyle>(), }; break;
				case "output.preserve_statement_semicolon":         layout  = layout with { PreserveSemicolon = Flag(), }; break;
				case "align.continuous_assign_statement":           layout  = layout with { AlignAssignments = Flag(), }; break;
				case "align.table_field":                           layout  = layout with { AlignFields = Flag(), }; break;
				case "indent.width":                                current = current with { Width = Integer(1, 32), }; break;
				case "indent.kind":                                 current = current with { Spaces = Word() switch { "space" => true, "tab" => false, _ => throw Invalid(), }, }; break;
				case "layout.max_line_width":                       current = current with { MaxLineWidth = Integer(), }; break;
				case "layout.max_blank_lines":                      layout  = layout with { MaxBlankLines = Integer(), }; break;
				case "layout.table_expand":                         layout  = layout with { TableExpand = Mode(), }; break;
				case "layout.call_args_expand":                     layout  = layout with { CallArgsExpand = Mode(), }; break;
				case "layout.func_params_expand":                   layout  = layout with { FuncParamsExpand = Mode(), }; break;
				case "layout.reflow_multiline":                     layout  = layout with { ReflowMultiline = Flag(), }; break;
				case "layout.prefer_call_args_layout_from_source":  layout  = layout with { PreferCallArgsLayoutFromSource = Flag(), }; break;
				case "layout.prefer_table_layout_from_source":      layout  = layout with { PreferTableLayoutFromSource = Flag(), }; break;
				case "layout.prefer_chain_break_on_statement_tail": layout  = layout with { PreferChainBreakOnStatementTail = Flag(), }; break;
				case "layout.prefer_binary_chain_operand_per_line": layout  = layout with { PreferBinaryChainOperandPerLine = Flag(), }; break;
				case "output.end_of_line":                          layout  = layout with { Newline = Word() switch { "lf" => "\n", "crlf" => "\r\n", "preserve" => null, _ => throw Invalid(), }, }; break;
				case "output.insert_final_newline":                 layout  = layout with { FinalNewline = Flag(), }; break;
				case "output.quote_style":                          layout  = layout with { QuoteStyle = Word() is "single" or "double" or "preserve" ? Word() : throw Invalid(), }; break;
				case "comments.line_comment_min_spaces_before":     layout  = layout with { CommentSpaces = Integer(0, 1024), }; break;
				case "spacing.space_before_call_paren":             s       = s with { Call = Flag(), }; break;
				case "spacing.space_before_func_paren":             s       = s with { Function = Flag(), }; break;
				case "spacing.space_before_lambda_func_paren":      s       = s with { Lambda = Flag(), }; break;
				case "spacing.space_inside_parens":                 s       = s with { Parens = Flag(), }; break;
				case "spacing.space_inside_brackets":               s       = s with { Brackets = Flag(), }; break;
				case "spacing.space_inside_braces":                 s       = s with { Braces = Flag(), }; break;
				case "spacing.space_around_assign_operator":        s       = s with { Assign = Flag(), }; break;
				case "spacing.space_around_math_operator":          s       = s with { Math = Flag(), }; break;
				case "spacing.space_around_concat_operator":        s       = s with { Concat = Flag(), }; break;
			}
		}

		return current with { Layout = layout with { Spacing = s, }, };
	}
}
