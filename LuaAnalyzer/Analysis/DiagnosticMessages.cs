using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace LuaAnalyzer.Analysis;

public static class DiagnosticMessages
{
	private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Catalog = new(Load);

	private static Dictionary<string, Dictionary<string, string>> Load()
	{
		var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
		foreach (var file in new[] { "lint.yml", "codestyle.yml", })
		{
			var yaml = new YamlStream();
			yaml.Load(new StringReader(UpstreamData.Read("locales/" + file)));
			foreach (var (key, node) in ((YamlMappingNode)yaml.Documents[0].RootNode).Children)

			{
				if (node is YamlMappingNode values)
				{
					result[((YamlScalarNode)key).Value] = values.Children.ToDictionary(p => ((YamlScalarNode)p.Key).Value, p => ((YamlScalarNode)p.Value).Value);
				}
			}
		}

		return result;
	}

	private static string Language(string locale)
	{
		return locale?.Replace('-', '_').ToLowerInvariant() switch
		{
			"zh_hk" or "zh_hant" or "zh_hant_hk" => "zh_HK", "zh" or "zh_cn" or "zh_hans" or "zh_hans_cn" => "zh_CN", _ => "en",
		};
	}

	public static string Format(string key, string locale, params (string Name, string Value)[] args)
	{
		var template = Catalog.Value.TryGetValue(key, out var translations) ? translations.GetValueOrDefault(Language(locale)) ?? translations.GetValueOrDefault("en") ?? key : key;
		return Regex.Replace(template, @"%\{(\w+)\}", m => args.FirstOrDefault(a => a.Name == m.Groups[1].Value).Value ?? m.Value).TrimEnd();
	}

	private static readonly Dictionary<string, (string Pattern, string Template, string Names)> Rules = new()
	{
		["duplicate-index"]                   = (@"^Duplicate index '(.+)'\.$", "Duplicate index `%{name}`.", "name"),
		["duplicate-set-field"]               = (@"^Duplicate field `(.+)`\.$", "Duplicate field `%{name}`.", "name"),
		["cast-type-mismatch"]                = (@"^Cannot cast '(.+)' to '(.+)'\.$", "Cannot cast `%{original}` to `%{target}`. %{reason}", "original target"),
		["generic-constraint-mismatch"]       = (@"^Type '(.+)' does not satisfy constraint '(.+)' for .+\.$", "type `%{found}` does not satisfy the constraint `%{source}`. %{reason}", "found source"),
		["attribute-param-type-mismatch"]     = (@"^Expected `(.+)` but found `(.+)`\.$", "expected `%{source}` but found `%{found}`. %{reason}", "source found"),
		["inject-field"]                      = (@"^(?:Cannot add field |Cannot write field |No field )['`](.+?)['`] (?:to|on imported module|on) ['`](.+)['`]\.$", "Fields cannot be injected into the reference of `%{class}` for `%{field}`. ", "field class"),
		["undefined-global"]                  = (@"^undefined global '(.+)'$", "undefined global variable: %{name}", "name"),
		["undefined-field"]                   = (@"^[Uu]ndefined (?:export )?field ['`](.+?)['`]", "Undefined field: `%{name}`", "name"),
		["type-not-found"]                    = (@"^Type `(.+)` not found\.$", "Type '%{name}' not found", "name"),
		["duplicate-type"]                    = (@"^Duplicate type '(.+)'\.$", "Type '%{name}' already defined", "name"),
		["unused"]                            = (@"^(.+) is never used; prefix it with an underscore:", "%{name} is never used, if this is intentional, prefix it with an underscore: _%{name}", "name"),
		["need-check-nil"]                    = (@"^'(.+)' may be nil\.$", "%{name} may be nil", "name"),
		["redefined-local"]                   = (@"^Redefined local variable '(.+)'\.$", "Redefined local variable `%{name}`", "name"),
		["unknown-doc-tag"]                   = (@"^Unknown doc tag: '(.+)'\.$", "Unknown doc tag: `%{name}`", "name"),
		["undefined-doc-param"]               = (@"^Undefined doc param: '(.+)'\.$", "Undefined doc param: `%{name}`", "name"),
		["missing-fields"]                    = (@"^Missing fields for '(.+)': (.+)\.$", "Missing required fields in type `%{typ}`: %{fields}", "typ fields"),
		["require-module-not-visible"]        = (@"^Module '(.+)' visibility is not public\.$", "module '%{module}' visibility is not `public`", "module"),
		["inconsistent-type-access-modifier"] = (@"^Type '(.+)' has inconsistent access modifiers: (.+)\.$", "Type '%{name}' has inconsistent access modifiers: %{modifiers}.", "name modifiers"),
		["missing-type-argument"]             = (@"^Type `(.+)` requires at least (\d+) type argument", "Generic type '%{name}' requires %{count} type argument(s)", "name count"),
		["assign-type-mismatch"]              = (@"^cannot assign '(.+)' to '(.+)'$", "Cannot assign `%{value}` to `%{source}`. %{reason}", "value source"),
		["param-type-mismatch"]               = (@"^Argument \d+ type '(.+)' is not assignable to '(.+)'\.$", "expected `%{source}` but found `%{found}`. %{reason}", "found source"),
		["redundant-parameter"]               = (@"^Expected at most (\d+) argument\(s\), got (\d+)\.$", "expected %{num} parameters but found %{found_num}", "num found_num"),
		["missing-parameter"]                 = (@"^Expected (\d+) argument\(s\), got (\d+)\. Missing: (.+)\.$", "expected %{num} parameters but found %{found_num}. %{infos}", "num found_num infos"),
		["missing-return-value"]              = (@"^Expected at least (\d+) return value\(s\), got (\d+)\.$", "Annotations specify that at least %{min} return value(s) are required, found %{rmin} returned here instead.", "min rmin"),
		["redundant-return-value"]            = (@"^Expected at most (\d+) return value\(s\), got (\d+)\.$", "Annotations specify that at most %{max} return value(s) are required, found %{rmax} returned here instead.", "max rmax"),
		["return-type-mismatch"]              = (@"^Return value (\d+): expected '(.+)', got '(.+)'\.$", "Annotations specify that return value %{index} has a type of `%{source}`, returning value of type `%{found}` here instead. %{reason}", "index source found"),
		["duplicate-doc-field"]               = (@"^Duplicate field '(.+)' in '", "Duplicate field `%{name}`.", "name"),
		["enum-value-mismatch"]               = (@"^Value (.+) is not in enum '.+'\. Expected: (.+)$", "Value '%{value}' does not match any enum value. Expected one of: %{enum_values}", "value enum_values"),
	};

	public static string Render(SemanticDiagnostic diagnostic, string locale)
	{
		string code = diagnostic.Code, text = diagnostic.Message;
		if (string.IsNullOrEmpty(locale) || code is "deprecated" or "discard-returns")
		{
			return text;
		}

		if (code == "unused" && text == "Implicit self is never used; use '.' instead of ':'." && Language(locale) == "en")

		{
			return "Implicit self is never used, if this is intentional, please use '.' instead of ':' to define the method";
		}

		if (code is "missing-global-doc" or "incomplete-signature-doc")
		{
			var global = code == "missing-global-doc";
			var parts  = text.Split('`');
			if (parts.Length == 3 && text.StartsWith("Missing comment for "))

			{
				return Format(global ? "Missing comment for global function `%{name}`." : "Missing comment for function `%{name}`.", locale, ("name", parts[1]));
			}

			if (parts.Length == 5 && parts[2] == " in function ")
			{
				if (parts[0] == "Missing @param annotation for parameter ")

				{
					return Format(global ? "Missing @param annotation for parameter `%{name}` in global function `%{function_name}`." : "Incomplete signature. Missing @param annotation for parameter `%{name}`.", locale, ("name", parts[1]), ("function_name", parts[3]));
				}

				if (parts[0] == "Missing @return annotation at index ")

				{
					return Format(global ? "Missing @return annotation at index `%{index}` in global function `%{function_name}`." : "Incomplete signature. Missing @return annotation at index `%{index}`.", locale, ("index", parts[1]), ("function_name", parts[3]));
				}
			}
		}

		if (Rules.TryGetValue(code, out var rule))
		{
			var match = Regex.Match(text, rule.Pattern, RegexOptions.NonBacktracking);
			if (match.Success)
			{
				var args = rule.Names.Split(' ').Select((name, i) => (name, name == "infos" ? Format("missing parameter: %{name}", locale, ("name", match.Groups[i + 1].Value)) : match.Groups[i + 1].Value)).Append(("reason", string.Empty)).ToArray();
				return Format(rule.Template, locale, args);
			}
		}

		var key = code switch
		{
			"access-invisible" when text.EndsWith("is private.")        => "The property is private and cannot be accessed outside the class.",
			"access-invisible" when text.EndsWith("is protected.")      => "The property is protected and cannot be accessed outside its subclasses.",
			"non-literal-expressions-in-assert"                         => "codestyle.NonLiteralExpressionsInAssert",
			"duplicate-require"                                         => "The same file is required multiple times.",
			"circle-doc-class"                                          => "Circularly inherited classes.",
			"missing-return"                                            => "Annotations specify that a return value is required here.",
			"await-in-sync"                                             => "Async function can only be called in async function.",
			"local-const-reassign"                                      => "Cannot reassign to a constant variable",
			"iter-variable-reassign"                                    => "Should not reassign to iter variable",
			"unnecessary-assert"                                        => text.StartsWith("Impossible") ? "Impossible assert: this expression is always falsy; prefer `error()`" : "Unnecessary assert: this expression is always truthy",
			"unnecessary-if"                                            => text.Contains("falsy") ? "Impossible `if` statement: this condition is always falsy" : "Unnecessary `if` statement: this condition is always truthy",
			"unbalanced-assignments" when text.StartsWith("Not enough") => "The value is assigned as `nil` because the number of values is not enough.",
			_                                                           => text,
		};
		if (Catalog.Value.ContainsKey(key))
		{
			return Format(key, locale);
		}

		return Language(locale) == "zh_CN" ? DiagnosticReport.Chinese(code, text) : text;
	}
}
