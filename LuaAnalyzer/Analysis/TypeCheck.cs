namespace LuaAnalyzer.Analysis;

public static class TypeCheck
{
    public static bool IsAssignable(LuaType target, LuaType source)
    {
        target = Unwrap(target);
        source = Unwrap(source);
        if (source is CRecord or CSequence or FunctionType { IsCFunctionPointer:true } && target is NamedType { Name: "ffi.cdata" }) return true;
        if (source is CConstructor && target is NamedType { Name: "ffi.ctype" }) return true;
        if (target.Equals(LuaType.Function) && source is FunctionType) return true;
        if (ReferenceEquals(target, source))
        {
            return true;
        }

        if (target.Equals(LuaType.Any) || target.Equals(LuaType.Unknown))
        {
            return true;
        }

        if (source.Equals(LuaType.Any) || source.Equals(LuaType.Never))
        {
            return true;
        }

        if (source.Equals(LuaType.Unknown))
        {
            return true;
        }

        // Display names omit call signatures and overload sets.
        if (target is not (ObjectType or FunctionType) && target.Equals(source))
        {
            return true;
        }

        if (target.Equals(LuaType.Number) && source.Equals(LuaType.Integer))
        {
            return true;
        }

        if (target.Equals(LuaType.Boolean) && (source.Equals(LuaType.True) || source.Equals(LuaType.False)))
        {
            return true;
        }

        if (target.Equals(LuaType.Number) && source is LiteralType { Value: int or long or float or double }) return true;
        if (target.Equals(LuaType.Integer) && source is LiteralType { Value: int or long })
        {
            return true;
        }

        if (target.Equals(LuaType.String) && source is LiteralType { Value: string })
        {
            return true;
        }

        if (source is UnionType alternatives)
            return alternatives.Types.All(t => IsAssignable(target, t));
        if (target.Equals(LuaType.Table) && source is ArrayType or GenericType or TupleType) return true;
        if (target is IntersectionType required) return required.Types.All(part => IsAssignable(part, source));
        if (source is IntersectionType combined && combined.Types.Any(part => IsAssignable(target, part))) return true;
        if (target is TupleType tuple && source is TupleType supplied)
            return tuple.Elements.Count == supplied.Elements.Count &&
                tuple.Elements.Zip(supplied.Elements).All(pair => IsAssignable(pair.First, pair.Second));
        if (target is ArrayType sequenceTarget && source is TupleType suppliedTuple)
            return suppliedTuple.Elements.All(element => IsAssignable(sequenceTarget.Element, element));
        if (target is ArrayType array && source is ArrayType otherArray)
            return IsAssignable(array.Element, otherArray.Element);
        if (target is GenericType map && map.Base.Equals(LuaType.Table) && map.Args.Count == 2)
        {
            if(source is TupleType tupleMap)
                return tupleMap.Elements.Select((element,i)=>IsAssignable(map.Args[0],new LiteralType((long)i+1)) && IsAssignable(map.Args[1],element)).All(ok=>ok);
            if (source is ArrayType sequence)
                return IsAssignable(map.Args[0], LuaType.Integer) && IsAssignable(map.Args[1], sequence.Element);
            if (source is GenericType other && other.Base.Equals(LuaType.Table) && other.Args.Count == 2)
                return IsAssignable(map.Args[0], other.Args[0]) && IsAssignable(map.Args[1], other.Args[1]);
        }

        if (source is NullableType sn)
        {
            // Both possible values must fit; nil alone cannot accept a non-nil branch.
            return IsAssignable(target, sn.Inner) && IsAssignable(target, LuaType.Nil);
        }

        if (target is NullableType n)
        {
            return source.Equals(LuaType.Nil) || IsAssignable(n.Inner, source);
        }

        if (target is UnionType union)
        {
            return union.Types.Any(t => IsAssignable(t, source));
        }

        if (target is NamedType tn && source is NamedType snamed)
        {
            return tn.Name == snamed.Name;
        }

        if (target is FunctionType contract && source is FunctionType implementation)
            return contract.Overloads.Prepend(contract).All(required =>
                implementation.Overloads.Prepend(implementation).Any(candidate => SignatureFits(required, candidate)));

        if (target.Equals(LuaType.Table) && (source is ObjectType or NamedType or ModuleType))
        {
            return true;
        }

        // A tuple exposes one-based integer keys to structural object contracts.
        if (target is ObjectType && source is TupleType slots)
            return IsAssignable(target,new ObjectType(slots.Elements.Select((t,i)=>
                new ObjectField(null,t,keyType:new LiteralType((long)i+1))).ToArray()));

        if (target is ObjectType shape && source is ObjectType actual)
        {
            if (shape.CallSignature != null && (actual.CallSignature == null ||
                !IsAssignable(shape.CallSignature, actual.CallSignature))) return false;
            foreach (var field in shape.Fields)
            {
                var key = field.Name == null ? field.KeyType : new LiteralType(field.Name);
                if (key == null) return false;
                var matches = actual.Fields.Where(candidate =>
                {
                    var provided = candidate.Name == null ? candidate.KeyType : new LiteralType(candidate.Name);
                    return provided != null && (key.Equals(provided) || key is not LiteralType && IsAssignable(key, provided));
                }).ToArray();
                if (matches.Length == 0 && !field.Optional && key is LiteralType) return false;
                if (matches.Any(candidate => !field.Optional && candidate.Optional && key is LiteralType ||
                    !IsAssignable(field.ValueType, candidate.ValueType))) return false;
            }
            return true;
        }

        if (target is ObjectType && source.Equals(LuaType.Table))
        {
            return true;
        }

        return false;
    }

    private static bool SignatureFits(FunctionType contract, FunctionType impl)
    {
        static bool Rest(FunctionParam p) => p.Vararg || p.Type is VariadicType;
        static LuaType Inner(LuaType t) => t is VariadicType v ? v.Inner : t;
        static bool Optional(FunctionParam p) => p.Optional || Rest(p) || p.Type is NullableType ||
            p.Type.Equals(LuaType.Unknown) || p.Type.Equals(LuaType.Any) || p.Type is UnionType u && u.Types.Contains(LuaType.Nil);
        // Lua callbacks may ignore trailing arguments, but cannot require absent ones.
        for (int i = 0; i < Math.Max(contract.Params.Count, impl.Params.Count); i++)
        {
            var accept = impl.Params.ElementAtOrDefault(i) ?? impl.Params.LastOrDefault(Rest);
            if (accept == null) break;
            var offered = contract.Params.ElementAtOrDefault(i) ?? contract.Params.LastOrDefault(Rest);
            if ((offered == null || Optional(offered)) && !Optional(accept)) return false;
            if (i == 0 && offered is { Name: "self", Type: NamedType { Name: "self" } } &&
                accept.Name == "self" && accept.Type is NamedType or GenericType) continue;
            if (offered != null && !IsAssignable(Inner(accept.Type), Inner(offered.Type))) return false;
        }
        // An unannotated function may not have inferred returns yet.
        if (impl.Returns.Count == 0) return true;
        int count = contract.Returns.LastOrDefault() is VariadicType
            ? Math.Max(contract.Returns.Count, impl.Returns.Count) : contract.Returns.Count;
        for (int i = 0; i < count; i++)
        {
            var expected = contract.Returns[Math.Min(i, contract.Returns.Count - 1)];
            var actual = impl.Returns.ElementAtOrDefault(i) ?? (impl.Returns[^1] is VariadicType rest ? rest.Inner : LuaType.Nil);
            if (expected is VariadicType && i >= impl.Returns.Count) break;
            if (!IsAssignable(Inner(expected), Inner(actual))) return false;
        }
        return true;
    }

    public static LuaType Unwrap(LuaType type) => type switch
    {
        ModuleType m => Unwrap(m.ExportType),
        _ => type,
    };

    public static string Display(LuaType type) => Unwrap(type).DisplayName;
}
