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
    public required string Name { get; init; }
    public required SymbolKind Kind { get; init; }
    public required SourceRange Range { get; init; }
    public LuaType Type { get; set; } = LuaType.Unknown;
    public SyntaxNode Syntax { get; init; }
    public string ContainerName { get; init; }
    public string FilePath { get; init; }

    public override string ToString() => $"{Kind} {Name}: {Type.DisplayName}";
}

public sealed class Scope
{
    public Scope Parent { get; }
    public SourceRange Range { get; }
    public List<Symbol> Symbols { get; } = [];
    public List<Scope> Children { get; } = [];

    public Scope(Scope parent, SourceRange range)
    {
        Parent = parent;
        Range = range;
        parent?.Children.Add(this);
    }

    public void Declare(Symbol symbol) => Symbols.Add(symbol);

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
        foreach (var child in Children)
        {
            if (child.Range.ContainsInclusive(offset) && child.Range.Length < Range.Length)
            {
                return child.InnermostAt(offset);
            }
        }

        return this;
    }
}

public sealed class ClassSymbol
{
    public required string Name { get; init; }
    public required SourceRange Range { get; init; }
    public bool IsInterface { get; init; }
    public List<string> Bases { get; } = [];
    public List<string> Generics { get; } = [];
    public List<FieldSymbol> Fields { get; } = [];
    public string Description { get; set; }
    public string FilePath { get; set; }
}

public sealed class FieldSymbol
{
    public required string Name { get; init; }
    public required LuaType Type { get; init; }
    public required SourceRange Range { get; init; }
    public bool Optional { get; init; }
}

public sealed class AliasSymbol
{
    public required string Name { get; init; }
    public required LuaType Type { get; init; }
    public required SourceRange Range { get; init; }
    public string FilePath { get; set; }
}

public sealed class EnumSymbol
{
    public required string Name { get; init; }
    public LuaType BaseType { get; set; }
    public required SourceRange Range { get; init; }
    public List<(string Name, SourceRange Range)> Fields { get; } = [];
    public string FilePath { get; set; }
}

public sealed class SemanticDiagnostic
{
    public required string Code { get; init; }
    public required string Message { get; init; }
    public required SourceRange Range { get; init; }

    public override string ToString() => $"{Code} {Range}: {Message}";
}
