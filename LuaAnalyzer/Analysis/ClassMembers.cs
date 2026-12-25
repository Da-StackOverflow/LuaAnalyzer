namespace LuaAnalyzer.Analysis;

internal static class ClassMembers
{
    public static string Name(LuaType type) => type is GenericType g ? g.Base.DisplayName : type.DisplayName;

    public static IEnumerable<FieldSymbol> Resolve(LuaType receiver, Func<string, ClassSymbol> lookup)
    {
        var seen = new HashSet<string>();
        var names = new HashSet<string>();
        var queue = new Queue<LuaType>();
        queue.Enqueue(receiver);
        while (queue.TryDequeue(out var type))
        {
            var name = Name(type);
            if (!seen.Add(name) || lookup(name) is not { } cls) continue;
            var map = new Dictionary<string, LuaType>();
            if (type is GenericType g)
                foreach (var (key, value) in cls.Generics.Zip(g.Args)) map[key] = value;
            foreach (var key in cls.Generics.Skip(map.Count))
            {
                if (!cls.GenericDefaults.TryGetValue(key, out var fallback)) break;
                map[key] = Replace(fallback, map);
            }
            foreach (var field in cls.Fields)
            {
                if (!names.Add(field.Name)) continue;
                yield return map.Count == 0 ? field : new FieldSymbol
                {
                    Name = field.Name, Range = field.Range, Optional = field.Optional, Type = Replace(field.Type, map),
                    Visibility = field.Visibility, DeclaringClass = field.DeclaringClass
                };
            }
            foreach (var parent in cls.BaseTypes) queue.Enqueue(Replace(parent, map));
            foreach (var parent in cls.Bases)
                if (!cls.BaseTypes.Any(t => Name(t) == parent)) queue.Enqueue(LuaType.Named(parent));
        }
    }

    internal static LuaType Replace(LuaType type, Dictionary<string, LuaType> map)
    {
        if (type is NamedType n) return map.GetValueOrDefault(n.Name, n);
        return MapChildren(type, t => Replace(t, map));
    }

    internal static LuaType MapChildren(LuaType type, Func<LuaType,LuaType> Apply)
    {
        return type switch
        {
            IntersectionType i => LuaType.IntersectionOf(i.Types.Select(Apply).ToArray()),
            ArrayType a => new ArrayType(Apply(a.Element)),
            NullableType q => new NullableType(Apply(q.Inner)),
            GenericType g => new GenericType(Apply(g.Base), g.Args.Select(Apply).ToArray()),
            VariadicType v => new VariadicType(Apply(v.Inner)),
            TupleType t => new TupleType(t.Elements.Select(Apply).ToArray()),
            UnionType u => LuaType.UnionOf(u.Types.Select(Apply).ToArray()),
            ObjectType o => new ObjectType(o.Fields.Select(f => new ObjectField(f.Name, Apply(f.ValueType), f.Optional, Apply(f.KeyType))).ToArray())
                { LibrarySites = o.LibrarySites, CallSignature = o.CallSignature == null ? null : (FunctionType)Apply(o.CallSignature),
                  NewIndex = o.NewIndex == null ? null : (FunctionType)Apply(o.NewIndex), OwnKeys = o.OwnKeys, Metatable = o.Metatable, IndexesSelf = o.IndexesSelf, PrototypeFields = o.PrototypeFields },
            FunctionType f => new FunctionType(f.Params.Select(p => new FunctionParam(p.Name, Apply(p.Type), p.Optional, p.Vararg)).ToArray(), f.Returns.Select(Apply).ToArray(), f.Async)
                { ReceiverResult = f.ReceiverResult, TypeParameters = f.TypeParameters, GenericDefaults = f.GenericDefaults, NoDiscardMessage = f.NoDiscardMessage, Overloads = f.Overloads.Select(o => (FunctionType)Apply(o)).ToArray() },
            _ => type
        };
    }
}
