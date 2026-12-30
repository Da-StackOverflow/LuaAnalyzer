namespace LuaAnalyzer.Analysis;

public struct BasicTypeUnion : IEnumerable<LuaType>
{
	private static readonly LuaType[] Order = [LuaType.Unknown, LuaType.Any, LuaType.Nil, LuaType.Table, LuaType.Userdata, LuaType.Function, LuaType.Thread, LuaType.Boolean, LuaType.String, LuaType.Integer, LuaType.Number, LuaType.Named("io"), LuaType.Named("self"), LuaType.Named("_G"), LuaType.Never,];
	private                 uint      _bits;

	private static uint Mask(LuaType type)
	{
		return Array.IndexOf(Order, type) is var i && i >= 0 ? 1u << i : 0;
	}

	public readonly bool IsEmpty
	{
		get => _bits == 0;
	}

	public readonly bool Contains(LuaType type)
	{
		return (_bits & Mask(type)) != 0;
	}

	public void Add(LuaType type)
	{
		var mask = Mask(type);
		if (mask == 0)
		{
			throw new ArgumentException("Expected a basic Lua type", nameof(type));
		}

		_bits |= mask;
	}

	public void Remove(LuaType type)
	{
		_bits &= ~Mask(type);
	}

	public readonly IEnumerator<LuaType> GetEnumerator()
	{
		for (var i = 0; i < Order.Length; i++)
		{
			if ((_bits & (1u << i)) != 0)
			{
				yield return Order[i];
			}
		}
	}

	readonly System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
	{
		return GetEnumerator();
	}
}
