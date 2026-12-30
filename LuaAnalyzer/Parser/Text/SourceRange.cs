namespace LuaAnalyzer.Parser;

public readonly struct SourceRange : IEquatable<SourceRange>
{
	public int Start  { get; }
	public int Length { get; }

	public static readonly SourceRange Empty = new(0, 0);

	public SourceRange(int start, int length)
	{
		ArgumentOutOfRangeException.ThrowIfNegative(start);
		ArgumentOutOfRangeException.ThrowIfNegative(length);
		Start  = start;
		Length = length;
	}

	public int End
	{
		get => Start + Length;
	}

	public bool IsEmpty
	{
		get => Length == 0;
	}

	public static SourceRange FromStartEnd(int start, int end)
	{
		if (start > end)
		{
			throw new ArgumentException("start must be <= end");
		}

		return new(start, end - start);
	}

	public bool Contains(int offset)
	{
		return offset >= Start && offset < End;
	}

	public bool ContainsInclusive(int offset)
	{
		return offset >= Start && offset <= End;
	}

	public bool Contains(SourceRange range)
	{
		return range.Start >= Start && range.End <= End;
	}

	public bool Intersects(SourceRange range)
	{
		return Start < range.End && range.Start < End;
	}

	public SourceRange Moved(int offset)
	{
		if (offset > Length)
		{
			throw new ArgumentOutOfRangeException(nameof(offset));
		}

		return new(Start + offset, Length - offset);
	}

	public SourceRange Merge(SourceRange range)
	{
		var start = Math.Min(Start, range.Start);
		var end   = Math.Max(End, range.End);
		return new(start, end - start);
	}

	public override string ToString()
	{
		return $"[{Start}, {End})";
	}

	public bool Equals(SourceRange other)
	{
		return Start == other.Start && Length == other.Length;
	}

	public override bool Equals(object obj)
	{
		return obj is SourceRange other && Equals(other);
	}

	public override int GetHashCode()
	{
		return HashCode.Combine(Start, Length);
	}

	public static bool operator ==(SourceRange left, SourceRange right)
	{
		return left.Start == right.Start && left.Length == right.Length;
	}

	public static bool operator !=(SourceRange left, SourceRange right)
	{
		return !(left == right);
	}
}
