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
        MergeClass(cls,cls.Name);
    }

    private string[] _imports=[];
    private static string[] Names(LuaAnalyzer.Parser.SyntaxNode root,LuaAnalyzer.Parser.LuaSyntaxKind kind) => root.DescendantsAndSelf()
        .Where(n=>n.SyntaxKind==kind).Select(n=>n.FirstToken(LuaAnalyzer.Parser.LuaTokenKind.TkName)?.Text)
        .Where(n=>!string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal).ToArray();
    internal GlobalSymbolTable ForFile(LuaAnalyzer.Parser.SyntaxNode root)
    {
        var space=Names(root,LuaAnalyzer.Parser.LuaSyntaxKind.DocTagNamespace).LastOrDefault();
        var imports=Names(root,LuaAnalyzer.Parser.LuaSyntaxKind.DocTagUsing);
        if(space==null && imports.Length==0) return this;
        var view=(GlobalSymbolTable)MemberwiseClone();
        view._imports=space==null?imports:[space,..imports];
        return view;
    }
    private T Lookup<T>(Dictionary<string,T> index,string name) where T:class
    {
        foreach(var prefix in _imports) if(index.TryGetValue(prefix+"."+name,out var scoped)) return scoped;
        return index.GetValueOrDefault(name);
    }
    private readonly Dictionary<string,Dictionary<string,Symbol>> _values = new(StringComparer.Ordinal);
    private readonly Dictionary<string,Dictionary<string, LuaType>> _extensions=new(StringComparer.Ordinal);
    internal IEnumerable<(string Path,string File,LuaType Signature)> UniqueExtensions
    {
        get
        {
            foreach(var (path,entries) in _extensions)
                if(entries.Count==1) { var entry=entries.First(); yield return (path,entry.Key,entry.Value); }
        }
    }
    internal LuaType ExternalMethod(string path,string caller)
    {
        if(!_extensions.TryGetValue(path,out var entries) || entries.Count!=1) return null;
        var entry=entries.First();
        return CommandInputs.Paths.Equals(entry.Key,caller)?null:entry.Value;
    }
    internal void IndexValues(SemanticModel model,string filePath)
    {
        if(filePath==null) return;
        foreach(var (path,signature) in model.Builder.GlobalMethods())
        {
            if(!_extensions.TryGetValue(path,out var entries)) _extensions[path]=entries=new(CommandInputs.Paths);
            entries[filePath]=signature;
        }
        foreach(var s in model.RootScope.Symbols.Where(s=>s.Kind==SymbolKind.Global && s.Syntax!=null))
        {
            if(!_values.TryGetValue(s.Name,out var definitions)) _values[s.Name]=definitions=new(CommandInputs.Paths);
            definitions[filePath]=new Symbol { Name=s.Name,Kind=s.Kind,Type=s.Type,Range=s.Range,FilePath=filePath,Syntax=s.Syntax };
        }
    }
    internal IEnumerable<Symbol> UniqueValues => _values.Values.Where(d=>d.Count==1).Select(d=>d.Values.First());
    internal Symbol FindValue(string name) => name!=null && _values.TryGetValue(name,out var defs) && defs.Count==1 ? defs.Values.First() : null;
    private readonly Dictionary<(string Type,string Field),bool> _metaFields = new();
    public void AddFrom(SemanticModel model, string filePath = null, bool metaOverride = true)
    {
        IndexValues(model,filePath);
        if(model.Classes.Count==0 && model.Aliases.Count==0 && model.Enums.Count==0) return;
        var space=Names(model.SyntaxTree.Root,LuaAnalyzer.Parser.LuaSyntaxKind.DocTagNamespace).LastOrDefault();
        string Qualify(string name)=>space==null || name.StartsWith(space+".",StringComparison.Ordinal)?name:space+"."+name;
        bool meta=model.SyntaxTree.Root.Descendants().Any(n=>n.SyntaxKind==LuaAnalyzer.Parser.LuaSyntaxKind.DocTagMeta);
        foreach (var cls in model.Classes)
        {
            cls.FilePath ??= filePath;
            MergeClass(cls,Qualify(cls.Name),meta,metaOverride);
        }

        foreach (var alias in model.Aliases)
        {
            alias.FilePath ??= filePath;
            var key=Qualify(alias.Name);
            if(key==alias.Name) _aliases[key]=alias;
            else
            {
                var copy=new AliasSymbol {Name=key,Type=alias.Type,Range=alias.Range,FilePath=alias.FilePath};
                copy.Generics.AddRange(alias.Generics);
                foreach(var (name,type) in alias.GenericBounds) copy.GenericBounds[name]=type;
                foreach(var (name,type) in alias.GenericDefaults) copy.GenericDefaults[name]=type;
                _aliases[key]=copy;
            }
        }

        foreach (var en in model.Enums)
        {
            en.FilePath ??= filePath;
            MergeEnum(en,Qualify(en.Name));
        }
    }

    public ClassSymbol FindClass(string name) => Lookup(_classes,name);
    public AliasSymbol FindAlias(string name) => Lookup(_aliases,name);
    public EnumSymbol FindEnum(string name) => Lookup(_enums,name);

    public LuaType ResolveNamed(string name)
    {
        if (FindAlias(name) is { } alias)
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

        if (FindClass(className) is not { } cls)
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
        var visible = new HashSet<string>(StringComparer.Ordinal);
        foreach (var space in _imports)
        foreach (var item in CompleteQualified(space+"."+prefix))
        {
            if (!item.Label.StartsWith(space+".",StringComparison.Ordinal)) continue;
            var shortName = item.Label[(space.Length+1)..];
            if (Matches(shortName,prefix) && visible.Add(shortName))
                yield return new CompletionItem { Label=shortName, InsertText=shortName, Kind=item.Kind, Detail=item.Detail, Type=item.Type };
        }
        foreach(var item in CompleteQualified(prefix)) if(visible.Add(item.Label)) yield return item;
    }

    private IEnumerable<CompletionItem> CompleteQualified(string prefix)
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

    private void MergeClass(ClassSymbol incoming,string qualified,bool meta=false,bool metaOverride=true)
    {
        if (!_classes.TryGetValue(qualified, out var existing))
        {
            // Merge into an index-owned shell, never into a file's declaration lists.
            existing = new ClassSymbol { Name = qualified, Range = incoming.Range,
                IsInterface = incoming.IsInterface, FilePath = incoming.FilePath, Description = incoming.Description };
            _classes[qualified] = existing;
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

        foreach (var field in ClassMembers.DeclaredFields(incoming))
        {
            var old = existing.Fields.FindIndex(f => f.Name == field.Name);
            if (old >= 0)
            {
                if (_metaFields.TryGetValue((qualified,field.Name),out var prior) && prior != meta)
                {
                    if (metaOverride && prior) continue;
                    if (!metaOverride)
                    {
                        existing.Fields[old] = new FieldSymbol { Name=field.Name, Range=field.Range,
                            Type=LuaType.UnionOf(existing.Fields[old].Type,field.Type), Definition=field.Definition,
                            Visibility=field.Visibility, DeclaringClass=field.DeclaringClass, Optional=field.Optional };
                        continue;
                    }
                }
                existing.Fields[old] = field;
            }
            else
            {
                existing.Fields.Add(field);
            }
            _metaFields[(qualified,field.Name)] = meta;
        }

        existing.Description ??= incoming.Description;
        existing.FilePath ??= incoming.FilePath;
    }

    private void MergeEnum(EnumSymbol incoming,string qualified)
    {
        if (!_enums.TryGetValue(qualified, out var existing))
        {
            existing = new EnumSymbol { Name = qualified, Range = incoming.Range, FilePath = incoming.FilePath };
            _enums[qualified] = existing;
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
