using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public enum SymbolKind
{
	Local,
	Global,
	Param,
	Label,
	Class,
	Interface,
	Enum,
	Alias,
	Field,
}

public sealed class Symbol
{
	public required string      Name             { get; init; }
	public required SymbolKind  Kind             { get; init; }
	public required SourceRange Range            { get; init; }
	public          LuaType     Type             { get; set; } = LuaType.Unknown;
	public          LuaType     DeclarationType  { get; internal set; }
	internal        LuaType     PresentationType { get; init; }
	public          SyntaxNode  Syntax           { get; init; }
	public          string      ContainerName    { get; init; }
	public          string      FilePath         { get; init; }

	public override string ToString()
	{
		return $"{Kind} {Name}: {Type.DisplayName}";
	}
}

public sealed class Scope
{
	public Scope        Parent   { get; }
	public SourceRange  Range    { get; }
	public List<Symbol> Symbols  { get; } = [];
	public List<Scope>  Children { get; } = [];

	public Scope(Scope parent, SourceRange range)
	{
		Parent = parent;
		Range  = range;
		parent?.Children.Add(this);
	}

	public void Declare(Symbol symbol)
	{
		Symbols.Add(symbol);
	}

	public Symbol Lookup(string name)
	{
		for (var scope = this; scope is not null; scope = scope.Parent)
		{
			for (var i = scope.Symbols.Count - 1; i >= 0; i--)
			{
				if (scope.Symbols[i].Name == name)
				{
					return scope.Symbols[i];
				}
			}
		}

		return null;
	}

	public Scope InnermostAt(int offset)
	{
		// An if scope spans its sibling elseif/else clauses. Prefer the containing clause.
		Scope selected = null;
		foreach (var child in Children)
		{
			if (child.Range.Start <= offset && offset < child.Range.End &&
				(selected == null || child.Range.Length < selected.Range.Length))
			{
				selected = child;
			}
		}

		return selected?.InnermostAt(offset) ?? this;
	}
}

public sealed class ClassSymbol
{
	public required string                                               Name            { get; init; }
	public required SourceRange                                          Range           { get; init; }
	public          bool                                                 IsInterface     { get; init; }
	internal        ConstructorOptions                                   Constructor     { get; set; }
	public          List<string>                                         Bases           { get; } = [];
	public          List<LuaType>                                        BaseTypes       { get; } = [];
	public          List<ObjectField>                                    Indexers        { get; } = [];
	public          List<(string Name, LuaType Operand, LuaType Result)> Operators       { get; } = [];
	public          HashSet<string>                                      ConstParameters { get; } = new(StringComparer.Ordinal);
	public          List<string>                                         Generics        { get; } = [];
	public          Dictionary<string, LuaType>                          GenericDefaults { get; } = [];
	public          Dictionary<string, LuaType>                          GenericBounds   { get; } = [];
	public          List<FieldSymbol>                                    Fields          { get; } = [];
	public          string                                               Description     { get; set; }
	public          string                                               FilePath        { get; set; }
}

public sealed class FieldSymbol
{
	internal        SyntaxToken Definition     { get; init; }
	public          string      Visibility     { get; init; } = "public";
	public          string      DeclaringClass { get; init; }
	public required string      Name           { get; init; }
	public required LuaType     Type           { get; init; }
	public required SourceRange Range          { get; init; }
	public          bool        Optional       { get; init; }
}

public sealed class AliasSymbol
{
	public          HashSet<string>             ConstParameters { get; } = new(StringComparer.Ordinal);
	public          List<string>                Generics        { get; } = [];
	public          Dictionary<string, LuaType> GenericDefaults { get; } = [];
	public          Dictionary<string, LuaType> GenericBounds   { get; } = [];
	public required string                      Name            { get; init; }
	public required LuaType                     Type            { get; init; }
	public required SourceRange                 Range           { get; init; }
	public          string                      FilePath        { get; set; }
}

public sealed class EnumSymbol
{
	public          HashSet<object>                                       Constants        { get; } = [];
	internal        Dictionary<object, string>                            ConstantNames    { get; } = new();
	internal        Dictionary<string, (SourceRange Range, object Value)> TableMembers     { get; } = new(StringComparer.Ordinal);
	public          bool                                                  HasDynamicValues { get; set; }
	public required string                                                Name             { get; init; }
	public          LuaType                                               BaseType         { get; set; }
	public required SourceRange                                           Range            { get; init; }
	public          List<(string Name, SourceRange Range)>                Fields           { get; } = [];
	public          string                                                FilePath         { get; set; }
}

public enum DiagnosticSeverity
{
	Error       = 1,
	Warning     = 2,
	Information = 3,
	Hint        = 4,
}

public sealed class SemanticDiagnostic
{
	[System.Text.Json.Serialization.JsonIgnore]
	public DiagnosticCode Kind => DiagnosticCodes.Parse(Code);

	public          DiagnosticSeverity Severity { get; internal set; } = DiagnosticSeverity.Warning;
	public required string             Code     { get; init; }
	public required string             Message  { get; init; }
	public required SourceRange        Range    { get; init; }

	public override string ToString()
	{
		return $"{Code} {Range}: {Message}";
	}
}
