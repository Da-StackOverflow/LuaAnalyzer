namespace LuaAnalyzer.Analysis;

// Compact presentation is separate from DisplayName, which participates in type identity.
public static class TypePresentation
{
	public static string HumanizeType(this LuaType type)
	{
		static string List(IEnumerable<LuaType> items)
		{
			return string.Join(",", items.Select(HumanizeType));
		}

		static string Param(FunctionParam p)
		{
			return (p.Vararg ? "..." : "") + (p.Name ?? (p.Vararg ? "" : "_")) +
				(p.Optional ? "?: " : ": ") + p.Type.HumanizeType();
		}

		if (type is UnionType union)
		{
			var parts = union.Types.Where(t => !t.Equals(LuaType.Nil)).Select(HumanizeType).ToArray();
			if (parts.Length == 0)
			{
				return "nil";
			}

			var text = parts.Length == 1 ? parts[0] : "(" + string.Join("|", parts) + ")";
			return parts.Length == union.Types.Count ? text : text + "?";
		}

		return type switch
		{
			IntersectionType i                       => "(" + string.Join(" & ", i.Types.Select(HumanizeType)) + ")",
			TupleType t                              => "(" + List(t.Elements) + ")",
			GenericType g                            => g.Base.HumanizeType() + "<" + List(g.Args) + ">",
			ArrayType a                              => a.Element.HumanizeType() + "[]",
			NullableType n                           => n.Inner.HumanizeType() + "?",
			ObjectType { PrototypeClass: { } name, } => name,
			ModuleType m                             => m.ExportType.HumanizeType(),
			FunctionType f => (f.Async ? "async " : "") + "fun(" + string.Join(", ", f.Params.Select(Param)) + ")" +
				(f.Returns.Count == 0 ? "" : " -> " + List(f.Returns)),
			_ => type.DisplayName,
		};
	}
}
