namespace LuaAnalyzer.Analysis;

public sealed class GlobalSymbolTable
{
    private readonly Dictionary<string, ClassSymbol> _classes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AliasSymbol> _aliases = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EnumSymbol> _enums = new(StringComparer.Ordinal);

    public IReadOnlyCollection<ClassSymbol> Classes => _classes.Values;
    public IReadOnlyCollection<AliasSymbol> Aliases => _aliases.Values;
    public IReadOnlyCollection<EnumSymbol> Enums => _enums.Values;

    public void AddClass(ClassSymbol cls, string filePath = null)
    {
        cls.FilePath ??= filePath;
        MergeClass(cls);
    }

    public void AddFrom(SemanticModel model, string filePath = null)
    {
        foreach (var cls in model.Classes)
        {
            cls.FilePath ??= filePath;
            MergeClass(cls);
        }

        foreach (var alias in model.Aliases)
        {
            alias.FilePath ??= filePath;
            _aliases[alias.Name] = alias;
        }

        foreach (var en in model.Enums)
        {
            en.FilePath ??= filePath;
            MergeEnum(en);
        }
    }

    public ClassSymbol FindClass(string name) =>
        _classes.GetValueOrDefault(name);

    public AliasSymbol FindAlias(string name) =>
        _aliases.GetValueOrDefault(name);

    public EnumSymbol FindEnum(string name) =>
        _enums.GetValueOrDefault(name);

    public LuaType ResolveNamed(string name)
    {
        if (_aliases.TryGetValue(name, out var alias))
        {
            return alias.Type;
        }

        return LuaType.Named(name);
    }

    public IEnumerable<FieldSymbol> GetFields(string className, HashSet<string> visited = null)
    {
        visited ??= new(StringComparer.Ordinal);
        if (!visited.Add(className))
        {
            yield break;
        }

        if (!_classes.TryGetValue(className, out var cls))
        {
            yield break;
        }

        foreach (var field in cls.Fields)
        {
            yield return field;
        }

        foreach (var @base in cls.Bases)
        {
            foreach (var field in GetFields(@base, visited))
            {
                yield return field;
            }
        }
    }

    public FieldSymbol FindField(string className, string fieldName) =>
        GetFields(className).FirstOrDefault(f => f.Name == fieldName);

    public IEnumerable<CompletionItem> CompleteTypeName(string prefix)
    {
        foreach (var cls in _classes.Values)
        {
            if (Matches(cls.Name, prefix))
            {
                yield return new()
                {
                    Label = cls.Name,
                    Kind = CompletionItemKind.Class,
                    Detail = cls.IsInterface ? "interface" : "class",
                    InsertText = cls.Name,
                    Type = LuaType.Named(cls.Name),
                };
            }
        }

        foreach (var alias in _aliases.Values)
        {
            if (Matches(alias.Name, prefix))
            {
                yield return new CompletionItem
                {
                    Label = alias.Name,
                    Kind = CompletionItemKind.Alias,
                    Detail = alias.Type.DisplayName,
                    InsertText = alias.Name,
                    Type = alias.Type,
                };
            }
        }

        foreach (var en in _enums.Values)
        {
            if (Matches(en.Name, prefix))
            {
                yield return new()
                {
                    Label = en.Name,
                    Kind = CompletionItemKind.Enum,
                    Detail = "enum",
                    InsertText = en.Name,
                    Type = LuaType.Named(en.Name),
                };
            }
        }
    }

    private void MergeClass(ClassSymbol incoming)
    {
        if (!_classes.TryGetValue(incoming.Name, out var existing))
        {
            // Merge into an index-owned shell, never into a file's declaration lists.
            existing = new ClassSymbol { Name = incoming.Name, Range = incoming.Range,
                IsInterface = incoming.IsInterface, FilePath = incoming.FilePath, Description = incoming.Description };
            _classes[incoming.Name] = existing;
        }

        foreach (var index in incoming.Indexers)
            if (!existing.Indexers.Contains(index)) existing.Indexers.Add(index);
        foreach (var op in incoming.Operators)
            if (!existing.Operators.Contains(op)) existing.Operators.Add(op);
        foreach (var parent in incoming.BaseTypes)
            if (!existing.BaseTypes.Contains(parent)) existing.BaseTypes.Add(parent);
        foreach (var b in incoming.Bases)
        {
            if (!existing.Bases.Contains(b))
            {
                existing.Bases.Add(b);
            }
        }

        foreach (var (name, value) in incoming.GenericDefaults) existing.GenericDefaults.TryAdd(name, value);
        foreach (var (name, value) in incoming.GenericBounds) existing.GenericBounds.TryAdd(name, value);
        foreach (var g in incoming.Generics)
        {
            if (!existing.Generics.Contains(g))
            {
                existing.Generics.Add(g);
            }
        }

        foreach (var field in incoming.Fields)
        {
            var old = existing.Fields.FindIndex(f => f.Name == field.Name);
            if (old >= 0)
            {
                existing.Fields[old] = field;
            }
            else
            {
                existing.Fields.Add(field);
            }
        }

        existing.Description ??= incoming.Description;
        existing.FilePath ??= incoming.FilePath;
    }

    private void MergeEnum(EnumSymbol incoming)
    {
        if (!_enums.TryGetValue(incoming.Name, out var existing))
        {
            existing = new EnumSymbol { Name = incoming.Name, Range = incoming.Range, FilePath = incoming.FilePath };
            _enums[incoming.Name] = existing;
        }

        existing.BaseType ??= incoming.BaseType;
        existing.Constants.UnionWith(incoming.Constants);
        foreach(var (value,name) in incoming.ConstantNames) existing.ConstantNames.TryAdd(value,name);
        foreach(var (name,member) in incoming.TableMembers) existing.TableMembers.TryAdd(name,member);
        existing.HasDynamicValues |= incoming.HasDynamicValues;
        foreach (var field in incoming.Fields)
        {
            if (existing.Fields.All(f => f.Name != field.Name))
            {
                existing.Fields.Add(field);
            }
        }
    }

    private static bool Matches(string name, string prefix) =>
        prefix.Length == 0 || name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
        || name.Contains(prefix, StringComparison.OrdinalIgnoreCase);
}
