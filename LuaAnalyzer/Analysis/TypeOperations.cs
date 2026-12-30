namespace LuaAnalyzer.Analysis;

public static class TypeOperations
{
	public static LuaType Union(LuaType left, LuaType right)
	{
		if (left.Equals(LuaType.Never))
		{
			return right;
		}

		if (right.Equals(LuaType.Never))
		{
			return left;
		}

		static bool Covers(LuaType a, LuaType b)
		{
			return (a.Equals(LuaType.Number) && (b.Equals(LuaType.Integer) || b is LiteralType { Value: long or int or double, })) || (a.Equals(LuaType.Integer) && b is LiteralType { Value: long or int, }) || (a.Equals(LuaType.String) && b is LiteralType { Value: string, });
		}

		if (Covers(left, right))
		{
			return left;
		}

		if (Covers(right, left))
		{
			return right;
		}

		return LuaType.UnionOf(left, right);
	}

	public static LuaType UnionAll(IEnumerable<LuaType> types)
	{
		return types.Aggregate(LuaType.Never as LuaType, Union);
	}

	public static LuaType Remove(LuaType type, LuaType removed)
	{
		if (type.Equals(removed))
		{
			return LuaType.Never;
		}

		if (removed is UnionType remove)
		{
			return remove.Types.Aggregate(type, Remove);
		}

		if (type is NullableType n)
		{
			return Remove(LuaType.UnionOf(n.Inner, LuaType.Nil), removed);
		}

		if (type is UnionType u)
		{
			return LuaType.UnionOf(u.Types.Select(t => Remove(t, removed)).Where(t => !t.Equals(LuaType.Never)).ToArray());
		}

		return type;
	}
}
