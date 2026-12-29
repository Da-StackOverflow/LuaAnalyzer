namespace LuaAnalyzer.Analysis;

internal static class ClassMembers
{
    internal static LuaType Combine(LuaType receiver, IEnumerable<LuaType> values) =>
        receiver is IntersectionType ? values.DefaultIfEmpty(LuaType.Unknown).Aggregate(IntersectMember)
                                     : LuaType.UnionOf(values.ToArray());

    private static LuaType IntersectMember(LuaType a, LuaType b)
    {
        if (a.Equals(b)) return a;
        if (a.Equals(LuaType.Any)) return b;
        if (b.Equals(LuaType.Any)) return a;
        if (a.Equals(LuaType.Never) || b.Equals(LuaType.Never)) return LuaType.Never;
        if (a.Equals(LuaType.Unknown)) return b;
        if (b.Equals(LuaType.Unknown)) return a;
        if (a is NullableType x) a = LuaType.UnionOf(x.Inner,LuaType.Nil);
        if (b is NullableType y) b = LuaType.UnionOf(y.Inner,LuaType.Nil);
        if (a is UnionType || b is UnionType)
        {
            var left = (a as UnionType)?.Types ?? [a];
            var right = (b as UnionType)?.Types ?? [b];
            var common = left.SelectMany(l => right.Select(r => IntersectMember(l,r)))
                .Where(t => !t.Equals(LuaType.Never)).ToArray();
            return common.Length == 0 ? LuaType.Never : LuaType.UnionOf(common);
        }
        if (a.Equals(LuaType.Integer) && b.Equals(LuaType.Number)) return LuaType.Number;
        if (a is LiteralType or FunctionType) (a,b) = (b,a);
        if (a.Equals(LuaType.Number) && (b.Equals(LuaType.Integer) || b is LiteralType { Value: long or int or double })) return LuaType.Number;
        if (a.Equals(LuaType.Integer) && b is LiteralType { Value: long or int }
            || a.Equals(LuaType.String) && b is LiteralType { Value: string }
            || a.Equals(LuaType.Boolean) && b is LiteralType { Value: bool }
            || a.Equals(LuaType.Function) && b is FunctionType) return b;
        return LuaType.Never;
    }

    public static string Name(LuaType type) => type is GenericType g ? g.Base.DisplayName : type.DisplayName;

    // Guard cycles by declaration on the current path, not globally by the bare name:
    // two sides of a diamond can instantiate the same declaration differently.
    internal static IEnumerable<GenericType> Instances(LuaType receiver,string target,
        Func<string,ClassSymbol> lookup,Func<string,AliasSymbol> findAlias)
    {
        var pending = new Queue<(LuaType Type,InferenceGuard Path)>();
        pending.Enqueue((receiver,new InferenceGuard()));
        var emitted = new HashSet<LuaType>();
        while (pending.TryDequeue(out var item))
        {
            var (type,path) = item;
            if (type is IntersectionType intersection)
            {
                foreach (var part in intersection.Types) pending.Enqueue((part,path));
                continue;
            }
            if (type is not (NamedType or GenericType)) continue;
            var name = Name(type);
            if (path.Contains(name)) continue;
            var cls = lookup(name);
            var alias = cls == null ? findAlias(name) : null;
            if (cls == null && alias == null) continue;
            var parameters = cls?.Generics ?? alias.Generics;
            var defaults = cls?.GenericDefaults ?? alias.GenericDefaults;
            var map = new Dictionary<string,LuaType>();
            if (type is GenericType g)
                foreach (var (key,arg) in parameters.Zip(g.Args)) map[key] = arg;
            FillGenericDefaults(parameters, defaults, map);
            if (name == target && cls != null)
            {
                if (map.Count == parameters.Count && map.Count > 0)
                {
                    var instance = new GenericType(LuaType.Named(name),parameters.Select(k=>map[k]).ToArray());
                    if (emitted.Add(instance)) yield return instance;
                }
                continue;
            }
            var next = path.Fork();
            if (!next.TryEnter(name)) continue;
            if (alias != null) pending.Enqueue((Replace(alias.Type,map),next));
            else
            {
                foreach (var parent in cls.BaseTypes) pending.Enqueue((Replace(parent,map),next));
                foreach (var parent in cls.Bases)
                    if (!cls.BaseTypes.Any(t=>Name(t)==parent)) pending.Enqueue((LuaType.Named(parent),next));
            }
        }
    }

    public static IEnumerable<FieldSymbol> Resolve(LuaType receiver, Func<string, ClassSymbol> lookup, Func<string,AliasSymbol> findAlias = null)
    {
        var seen = new HashSet<string>();
        var names = new HashSet<string>();
        var queue = new Queue<LuaType>();
        queue.Enqueue(receiver);
        while (queue.TryDequeue(out var type))
        {
            // A generic base can resolve to a structural object, not just a class name.
            if (type is IntersectionType intersection)
            {
                foreach (var part in intersection.Types) queue.Enqueue(part);
                continue;
            }
            if (type is ObjectType shape)
            {
                foreach (var field in shape.Fields)
                {
                    var key = field.Name ?? (field.KeyType as LiteralType)?.Value as string;
                    if (key == null || !names.Add(key)) continue;
                    yield return new FieldSymbol { Name=key,Type=field.ValueType,Optional=field.Optional,Definition=field.Definition,Range=field.Definition?.Range ?? default };
                }
                continue;
            }
            var name = Name(type);
            if (!seen.Add(name)) continue;
            if (lookup(name) is not { } cls)
            {
                if (findAlias?.Invoke(name) is not { } alias) continue;
                var slots = new Dictionary<string,LuaType>();
                if (type is GenericType instance)
                    foreach (var (slot,arg) in alias.Generics.Zip(instance.Args)) slots[slot]=arg;
                FillGenericDefaults(alias.Generics, alias.GenericDefaults, slots);
                if (slots.Count == alias.Generics.Count) queue.Enqueue(Replace(alias.Type,slots));
                continue;
            }
            var map = new Dictionary<string, LuaType>();
            if (type is GenericType g)
                foreach (var (key, value) in cls.Generics.Zip(g.Args)) map[key] = value;
            FillGenericDefaults(cls.Generics, cls.GenericDefaults, map);
            foreach (var field in DeclaredFields(cls))
            {
                if (!names.Add(field.Name)) continue;
                yield return map.Count==0 ? field : CopyField(field,Replace(field.Type,map));
            }
            foreach (var parent in cls.BaseTypes) queue.Enqueue(Replace(parent, map));
            foreach (var parent in cls.Bases)
                if (!cls.BaseTypes.Any(t => Name(t) == parent)) queue.Enqueue(LuaType.Named(parent));
        }
    }

    private static FieldSymbol CopyField(FieldSymbol field,LuaType type) => new()
    {
        Name=field.Name,Range=field.Range,Optional=field.Optional,Type=type,
        Visibility=field.Visibility,DeclaringClass=field.DeclaringClass,Definition=field.Definition
    };

    internal static IEnumerable<FieldSymbol> DeclaredFields(ClassSymbol cls,bool publicOnly=false)
    {
            foreach (var group in cls.Fields.Where(f=>!publicOnly || f.Visibility!="private").GroupBy(f=>f.Name,StringComparer.Ordinal))
            {
                var field=group.First();
                if(group.Count()==1 || !group.All(f=>f.Type is FunctionType))
                {
                    foreach(var entry in group) yield return entry;
                    continue;
                }
                var resolved=field.Type;
                // Repeated callable fields on one declaration form overloads, not a union of results.
                if(resolved is FunctionType fn && group.Count()>1 && group.All(f=>f.Type is FunctionType))
                {
                    var extra=group.Skip(1).Select(f=>(FunctionType)f.Type).Where(f=>!f.Equals(fn)).Distinct().ToArray();
                    if(extra.Length>0) resolved=new FunctionType(fn.Params,fn.DeclaredReturns,fn.Async)
                    {
                        Overloads=fn.Overloads.Concat(extra).ToArray(),UnionBranches=fn.UnionBranches,
                        TypeParameters=fn.TypeParameters,GenericDefaults=fn.GenericDefaults,ReturnRows=fn.ReturnRows,
                        ReturnCasts=fn.ReturnCasts,ReceiverResult=fn.ReceiverResult,NoDiscardMessage=fn.NoDiscardMessage,IsCFunctionPointer=fn.IsCFunctionPointer
                    };
                }
                yield return ReferenceEquals(resolved,field.Type) ? field : CopyField(field,resolved);
            }
    }

    internal static void FillGenericDefaults(IReadOnlyList<string> parameters,
        IReadOnlyDictionary<string, LuaType> defaults, Dictionary<string, LuaType> bindings)
    {
        var visiting = new List<string>();
        var cyclic = new HashSet<string>(StringComparer.Ordinal);
        var slots = parameters.ToHashSet(StringComparer.Ordinal);

        LuaType Resolve(string name)
        {
            if (bindings.TryGetValue(name, out var supplied)) return supplied;
            if (!defaults.TryGetValue(name, out var fallback)) return new NamedType(name);
            var cycleStart = visiting.IndexOf(name);
            if (cycleStart >= 0)
            {
                cyclic.UnionWith(visiting.Skip(cycleStart));
                return LuaType.Unknown;
            }
            visiting.Add(name);

            var dependencies = new Dictionary<string, LuaType>(StringComparer.Ordinal);
            LuaType Collect(LuaType part, HashSet<string> visible)
            {
                if (part is NamedType named && visible.Contains(named.Name))
                    dependencies[named.Name] = Resolve(named.Name);
                if (part is ConditionalType condition)
                {
                    Collect(condition.Subject, visible);
                    Collect(condition.Pattern, visible);
                    var success = new HashSet<string>(visible, StringComparer.Ordinal);
                    VisitInferSlots(condition.Pattern, name => success.Remove(name));
                    Collect(condition.Yes, success);
                    Collect(condition.No, visible);
                }
                else if (part is MappedType mapped)
                {
                    Collect(mapped.Keys, visible);
                    var inner = new HashSet<string>(visible, StringComparer.Ordinal);
                    inner.Remove(mapped.Slot);
                    Collect(mapped.Value, inner);
                    if (mapped.Rename != null) Collect(mapped.Rename, inner);
                }
                else
                {
                    var inner = visible;
                    if (part is FunctionType function && function.TypeParameters.Count > 0)
                    {
                        inner = new HashSet<string>(visible, StringComparer.Ordinal);
                        inner.ExceptWith(function.TypeParameters.Keys);
                        foreach (var bound in function.TypeParameters.Values) Collect(bound, inner);
                        foreach (var value in function.GenericDefaults.Values) Collect(value, inner);
                    }
                    MapChildren(part, child => Collect(child, inner));
                }
                return part;
            }

            Collect(fallback, slots);
            visiting.Remove(name);
            return bindings[name] = cyclic.Contains(name) ? LuaType.Unknown : Replace(fallback, dependencies);
        }

        foreach (var parameter in parameters)
            if (defaults.ContainsKey(parameter)) Resolve(parameter);
    }

    private static void VisitInferSlots(LuaType pattern, Action<string> visit)
    {
        foreach (var slot in pattern.WalkTypes(t=>t is not ConditionalType).OfType<InferSlot>()) visit(slot.Name);
    }

    internal static LuaType Replace(LuaType type, Dictionary<string, LuaType> map)
    {
        if (type is NamedType n) return map.GetValueOrDefault(n.Name, n);
        if (type is FunctionType fn && fn.TypeParameters.Count > 0)
        {
            var visible = new Dictionary<string,LuaType>(map);
            foreach (var slot in fn.TypeParameters.Keys) visible.Remove(slot);
            LuaType Substitute(LuaType t) => Replace(t,visible);
            return new FunctionType(fn.Params.Select(p=>new FunctionParam(p.Name,Substitute(p.Type),p.Optional,p.Vararg)
                { TypeNameSlot=p.TypeNameSlot }).ToArray(),fn.DeclaredReturns.Select(Substitute).ToArray(),fn.Async)
            {
                ReturnCasts=fn.ReturnCasts, ReturnRows=fn.ReturnRows.Select(row=>row.Select(Substitute).ToArray()).ToArray(),
                TypeParameters=fn.TypeParameters.ToDictionary(p=>p.Key,p=>Substitute(p.Value)),
                GenericDefaults=fn.GenericDefaults.ToDictionary(p=>p.Key,p=>Substitute(p.Value)),
                Overloads=fn.Overloads.Select(o=>(FunctionType)Substitute(o)).ToArray(),
                UnionBranches=fn.UnionBranches.Select(o=>(FunctionType)Substitute(o)).ToArray(),
                ReceiverResult=fn.ReceiverResult,NoDiscardMessage=fn.NoDiscardMessage
            };
        }
        if (type is MappedType m)
        {
            var inner = new Dictionary<string,LuaType>(map);
            inner.Remove(m.Slot);
            return new MappedType(m.Slot,Replace(m.Keys,map),Replace(m.Value,inner),Replace(m.Rename,inner),m.Optional,m.ReadOnly);
        }
        if (type is ConditionalType c)
        {
            // Distribute only a bare parameter, before replacing its uses in either branch.
            if (c.Subject is NamedType parameter && map.TryGetValue(parameter.Name,out var subject))
            {
                if (subject.Equals(LuaType.Never)) return LuaType.Never;
                if (subject is NullableType optional) subject = LuaType.UnionOf(optional.Inner,LuaType.Nil);
                if (subject is UnionType variants)
                    return LuaType.UnionOf(variants.Types.Select(part => Replace(c,
                        new Dictionary<string,LuaType>(map) { [parameter.Name] = part })).ToArray());
            }
            // Pattern variables shadow outer parameters only in the successful branch.
            var visible = new Dictionary<string,LuaType>(map);
            VisitInferSlots(c.Pattern, name => visible.Remove(name));
            return new ConditionalType(Replace(c.Subject,map),Replace(c.Pattern,map),
                Replace(c.Yes,visible),Replace(c.No,map)) { ConstructorPattern=c.ConstructorPattern };
        }
        return MapChildren(type, t => Replace(t, map));
    }

    internal static LuaType MapChildren(LuaType type, Func<LuaType,LuaType> Apply)
    {
        return type switch
        {
            MappedType m => new MappedType(m.Slot,Apply(m.Keys),Apply(m.Value),m.Rename == null ? null : Apply(m.Rename),m.Optional,m.ReadOnly),
            ConditionalType c => new ConditionalType(Apply(c.Subject),Apply(c.Pattern),Apply(c.Yes),Apply(c.No)) { ConstructorPattern=c.ConstructorPattern },
            TypeArithmetic op => new TypeArithmetic(Apply(op.Left),Apply(op.Right),op.Remove),
            KeyOfType k => new KeyOfType(Apply(k.Target)),
            IndexedType x => new IndexedType(Apply(x.Target),Apply(x.Index)),
            IntersectionType i => LuaType.IntersectionOf(i.Types.Select(Apply).ToArray()),
            ArrayType a => new ArrayType(Apply(a.Element)) { ProvenLength = a.ProvenLength },
            NullableType q => new NullableType(Apply(q.Inner)),
            GenericType g => new GenericType(Apply(g.Base), g.Args.Select(Apply).ToArray()),
            VariadicType v => new VariadicType(Apply(v.Inner)),
            TupleType t => new TupleType(t.Elements.Select(Apply).ToArray()),
            UnionType u => LuaType.UnionOf(u.Types.Select(Apply).ToArray()),
            ObjectType o => new ObjectType(o.Fields.Select(f => new ObjectField(f.Name, Apply(f.ValueType), f.Optional, Apply(f.KeyType), f.ReadOnly) { Definition=f.Definition, Constant=f.Constant }).ToArray())
                { LibrarySites = o.LibrarySites, CallSignature = o.CallSignature == null ? null : (FunctionType)Apply(o.CallSignature),
                  NewIndex = o.NewIndex == null ? null : (FunctionType)Apply(o.NewIndex), OwnKeys = o.OwnKeys, ClearedKeys = o.ClearedKeys, Metatable = o.Metatable, IndexesSelf = o.IndexesSelf, PrototypeClass = o.PrototypeClass, PrototypeFields = o.PrototypeFields },
            FunctionType f => new FunctionType(f.Params.Select(p => new FunctionParam(p.Name, Apply(p.Type), p.Optional, p.Vararg) { TypeNameSlot=p.TypeNameSlot }).ToArray(), f.DeclaredReturns.Select(Apply).ToArray(), f.Async)
                { Constructor = f.Constructor, IsCFunctionPointer = f.IsCFunctionPointer, ReturnCasts = f.ReturnCasts, ReturnRows = f.ReturnRows.Select(row=>row.Select(Apply).ToArray()).ToArray(), ReceiverResult = f.ReceiverResult, TypeParameters = f.TypeParameters, ConstParameters = f.ConstParameters, GenericDefaults = f.GenericDefaults, NoDiscardMessage = f.NoDiscardMessage,
                  UnionBranches = f.UnionBranches.Select(o => (FunctionType)Apply(o)).ToArray(),
                  Overloads = f.Overloads.Select(o => (FunctionType)Apply(o)).ToArray() },
            _ => type
        };
    }
}
