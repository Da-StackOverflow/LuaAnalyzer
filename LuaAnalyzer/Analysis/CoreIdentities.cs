using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuaAnalyzer.Analysis;

[JsonConverter(typeof(FileIdentityConverter))]
public readonly record struct FileIdentity(uint Id) : IComparable<FileIdentity>
{
	public static readonly FileIdentity Virtual = new(uint.MaxValue);

	public int CompareTo(FileIdentity other)
	{
		return Id.CompareTo(other.Id);
	}
}

public sealed class FileIdentityConverter : JsonConverter<FileIdentity>
{
	public override FileIdentity Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
	{
		return reader.TokenType == JsonTokenType.Number && reader.TryGetUInt32(out var id) ? new(id) : throw new JsonException("Expected an unsigned file ID.");
	}

	public override void Write(Utf8JsonWriter writer, FileIdentity value, JsonSerializerOptions options)
	{
		writer.WriteNumberValue(value.Id);
	}
}

public readonly record struct InFile<T>(FileIdentity FileId, T Value);

public sealed class InferenceGuard
{
	private readonly InferenceGuard  parent;
	private          HashSet<string> local;

	public InferenceGuard()
	{
	}

	private InferenceGuard(InferenceGuard parent)
	{
		this.parent = parent;
	}

	public InferenceGuard Fork()
	{
		return new(this);
	}

	public bool IsAllocated
	{
		get => local != null;
	}

	public int CurrentDepth
	{
		get => local?.Count ?? 0;
	}

	public int TotalDepth
	{
		get
		{
			var count = 0;
			for (var p = this; p != null; p = p.parent)
			{
				count += p.CurrentDepth;
			}

			return count;
		}
	}

	public bool Contains(string name)
	{
		for (var p = this; p != null; p = p.parent)
		{
			if (p.local?.Contains(name) == true)
			{
				return true;
			}
		}

		return false;
	}

	public bool TryEnter(string name)
	{
		return !Contains(name) && (local ??= new(StringComparer.Ordinal)).Add(name);
	}
}
