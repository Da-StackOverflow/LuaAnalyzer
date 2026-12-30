using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public enum OptimizationCode
{
	SkipTableFieldsCheck,
	DelayedDefinition,
}

public enum ConstructorReturnMode
{
	Default,
	Self,
	Doc,
}

public enum AccessorConvention
{
	CamelCase,
	PascalCase,
	SnakeCase,
}

public sealed record ConstructorOptions(string Name, string RootClass, bool StripSelf, ConstructorReturnMode ReturnMode);

public sealed record AccessorOptions(AccessorConvention Convention, string Getter, string Setter);

public sealed class BuiltinAttributeUse(string name, IReadOnlyDictionary<string, LuaType> arguments)
{
	public string Name { get; } = name;

	public LuaType Get(string key)
	{
		return arguments.GetValueOrDefault(key);
	}

	public string Text(string key)
	{
		return (Get(key) as LiteralType)?.Value as string;
	}

	public bool? Flag(string key)
	{
		return (Get(key) as LiteralType)?.Value as bool?;
	}

	public string IndexAlias
	{
		get => Name == "index_alias" ? Text("name") : null;
	}

	public string DeprecationMessage
	{
		get => Name == "deprecated" ? Text("message") : null;
	}

	public OptimizationCode? Optimization
	{
		get => Name != "lsp_optimization"
			? null
			: Text("code") switch
			{
				"skip_table_fields_check" or "check_table_field" => OptimizationCode.SkipTableFieldsCheck,
				"delayed_definition"                             => OptimizationCode.DelayedDefinition,
				_                                                => null,
            };
	}

	public ConstructorOptions Constructor
	{
		get => Name == "constructor" && Text("name") is { } ctor && Text("return_mode") is null or "self" or "doc" or "default"
			? new(ctor, Text("root_class"), Flag("strip_self") ?? true, Text("return_mode") switch
			{
				"self" => ConstructorReturnMode.Self, "doc" => ConstructorReturnMode.Doc, _ => ConstructorReturnMode.Default,
			})
			: null;
	}

	public AccessorOptions Accessor
	{
		get => Name != "field_accessor"
			? null
			: new(Text("convention") switch
			{
				"PascalCase" => AccessorConvention.PascalCase, "snake_case" => AccessorConvention.SnakeCase, _ => AccessorConvention.CamelCase,
			}, Text("getter"), Text("setter"));
	}
}

public sealed partial class SemanticBuilder
{
	internal IEnumerable<BuiltinAttributeUse> AttributesOf(SyntaxNode owner)
	{
		foreach (var node in FindLeadingDocs(owner).SelectMany(d => d.Descendants()).Where(n => n.SyntaxKind == LuaSyntaxKind.DocAttributeUse))
		{
			if (node.FirstChild(LuaSyntaxKind.TypeName)?.NameText() is not { } name || !BuiltinAttributes.TryGetValue(name, out var signature))
			{
				continue;
			}

			var args   = node.FirstChild(LuaSyntaxKind.DocAttributeCallArgList)?.ChildrenOfKind(LuaSyntaxKind.LiteralExpr) ?? [];
			var values = new Dictionary<string, LuaType>();
			foreach (var (param, arg) in signature.Zip(args))

			{
				if (LiteralKey(arg) is { } literal)
				{
					values[param.Name] = new LiteralType(literal);
				}
			}

			yield return new(name, values);
		}
	}
}
