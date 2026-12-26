namespace LuaAnalyzer.Analysis;

public static class TypeCheck
{
    public static bool IsAssignable(LuaType target, LuaType source)
    {
        target = Unwrap(target);
        source = Unwrap(source);
        if (source is CRecord or CSequence && target is NamedType { Name: "ffi.cdata" }) return true;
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

        if (target.Equals(source))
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

        if (target.Equals(LuaType.Integer) && source is LiteralType { Value: long })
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
        if (target is ArrayType array && source is ArrayType otherArray)
            return IsAssignable(array.Element, otherArray.Element);
        if (target is GenericType map && map.Base.Equals(LuaType.Table) && map.Args.Count == 2)
        {
            if (source is ArrayType sequence)
                return IsAssignable(map.Args[0], LuaType.Integer) && IsAssignable(map.Args[1], sequence.Element);
            if (source is GenericType other && other.Base.Equals(LuaType.Table) && other.Args.Count == 2)
                return IsAssignable(map.Args[0], other.Args[0]) && IsAssignable(map.Args[1], other.Args[1]);
        }

        if (target is NullableType n)
        {
            return source.Equals(LuaType.Nil) || IsAssignable(n.Inner, source);
        }

        if (source is NullableType sn)
        {
            return IsAssignable(target, sn.Inner) || target.Equals(LuaType.Nil);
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
