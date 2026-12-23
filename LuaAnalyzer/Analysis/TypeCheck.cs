namespace LuaAnalyzer.Analysis;

public static class TypeCheck
{
    public static bool IsAssignable(LuaType target, LuaType source)
    {
        target = Unwrap(target);
        source = Unwrap(source);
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

        if (source is UnionType sourceUnion)
        {
            return sourceUnion.Types.All(t => IsAssignable(target, t));
        }

        if (target is NamedType tn && source is NamedType snamed)
        {
            return tn.Name == snamed.Name;
        }

        if (target is FunctionType && source is FunctionType)
        {
            return true;
        }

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

    public static LuaType Unwrap(LuaType type) => type switch
    {
        ModuleType m => Unwrap(m.ExportType),
        _ => type,
    };

    public static string Display(LuaType type) => Unwrap(type).DisplayName;
}
