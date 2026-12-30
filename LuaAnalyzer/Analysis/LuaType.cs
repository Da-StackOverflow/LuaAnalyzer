namespace LuaAnalyzer.Analysis;

public abstract class LuaType : IEquatable<LuaType>
{
	public static LuaType Nil      { get; } = new PrimitiveType(LuaPrimitiveKind.Nil);
	public static LuaType Boolean  { get; } = new PrimitiveType(LuaPrimitiveKind.Boolean);
	public static LuaType Number   { get; } = new PrimitiveType(LuaPrimitiveKind.Number);
	public static LuaType Integer  { get; } = new PrimitiveType(LuaPrimitiveKind.Integer);
	public static LuaType String   { get; } = new PrimitiveType(LuaPrimitiveKind.String);
	public static LuaType Table    { get; } = new PrimitiveType(LuaPrimitiveKind.Table);
	public static LuaType Function { get; } = new PrimitiveType(LuaPrimitiveKind.Function);
	public static LuaType Thread   { get; } = new PrimitiveType(LuaPrimitiveKind.Thread);
	public static LuaType Userdata { get; } = new PrimitiveType(LuaPrimitiveKind.Userdata);
	public static LuaType Any      { get; } = new PrimitiveType(LuaPrimitiveKind.Any);
	public static LuaType Unknown  { get; } = new PrimitiveType(LuaPrimitiveKind.Unknown);
	public static LuaType Never    { get; } = new PrimitiveType(LuaPrimitiveKind.Never);
	public static LuaType True     { get; } = new LiteralType(true);
	public static LuaType False    { get; } = new LiteralType(false);

	public abstract string DisplayName { get; }

	public virtual bool Equals(LuaType other)
	{
		return other is not null && GetType() == other.GetType() && DisplayName == other.DisplayName;
	}

	public override bool Equals(object obj)
	{
		return obj is LuaType other && Equals(other);
	}

	public override int GetHashCode()
	{
		return DisplayName.GetHashCode();
	}

	public override string ToString()
	{
		return DisplayName;
	}

	public static LuaType Module(string moduleName, LuaType exportType)
	{
		return new ModuleType(moduleName, exportType);
	}

	public static LuaType Named(string name)
	{
		return name switch
		{
			"nil"              => Nil,
			"boolean"          => Boolean,
			"number"           => Number,
			"integer" or "int" => Integer,
			"string"           => String,
			"table"            => Table,
			"function"         => Function,
			"thread"           => Thread,
			"userdata"         => Userdata,
			"any"              => Any,
			"unknown"          => Unknown,
			"never"            => Never,
			"true"             => True,
			"false"            => False,
			_                  => new NamedType(name),
		};
	}

	public static LuaType UnionOf(params LuaType[] types)
	{
		var set = new List<LuaType>();
		foreach (var type in types)
		{
			if (type is UnionType union)
			{
				foreach (var inner in union.Types)
				{
					AddUnique(set, inner);
				}
			}
			else
			{
				AddUnique(set, type);
			}
		}

		return set.Count switch
		{
			0 => Never,
			1 => set[0],
			_ => new UnionType(set),
		};
	}

	public static LuaType IntersectionOf(params LuaType[] types)
	{
		var set = new List<LuaType>();
		foreach (var type in types)
		{
			if (type is IntersectionType inter)
			{
				foreach (var inner in inter.Types)
				{
					AddUnique(set, inner);
				}
			}
			else
			{
				AddUnique(set, type);
			}
		}

		return set.Count switch
		{
			0 => Never,
			1 => set[0],
			_ => new IntersectionType(set),
		};
	}

	private static bool SameOrigins(LuaType left, LuaType right)
	{
		if (ReferenceEquals(left, right) || left is not ObjectType a || right is not ObjectType b)
		{
			return true;
		}

		return a.Fields.Count == b.Fields.Count && a.Fields.Zip(b.Fields).All(pair =>
			pair.First.Definition?.Start == pair.Second.Definition?.Start &&
			ReferenceEquals(pair.First.Definition?.Green, pair.Second.Definition?.Green) &&
			SameOrigins(pair.First.ValueType, pair.Second.ValueType));
	}

	private static void AddUnique(List<LuaType> set, LuaType type)
	{
		// Identically shaped exports can still refer to different declarations.
		if (set.Any(t => t.Equals(type) && SameOrigins(t, type)))
		{
			return;
		}

		set.Add(type);
	}
}

public enum LuaPrimitiveKind
{
	Nil,
	Boolean,
	Number,
	Integer,
	String,
	Table,
	Function,
	Thread,
	Userdata,
	Any,
	Unknown,
	Never,
}

public sealed class PrimitiveType : LuaType
{
	public LuaPrimitiveKind Kind { get; }

	public PrimitiveType(LuaPrimitiveKind kind)
	{
		Kind = kind;
	}

	public override string DisplayName
	{
		get => Kind.ToString().ToLowerInvariant();
	}
}

public sealed class NamedType : LuaType
{
	public string Name { get; }

	public NamedType(string name)
	{
		Name = name;
	}

	public override string DisplayName
	{
		get => Name;
	}
}

internal sealed class MappedType(string slot, LuaType keys, LuaType value, LuaType rename, bool? optional, bool? readOnly) : LuaType
{
	internal bool? ReadOnly
	{
		get => readOnly;
	}

	internal string Slot
	{
		get => slot;
	}

	internal LuaType Keys
	{
		get => keys;
	}

	internal LuaType Value
	{
		get => value;
	}

	internal LuaType Rename
	{
		get => rename;
	}

	internal bool? Optional
	{
		get => optional;
	}

	public override string DisplayName
	{
		get => "{ " + (readOnly == null ? "" : readOnly.Value ? "readonly " : "-readonly ") + "[" + slot + " in " + keys + (rename == null ? "" : " as " + rename) + "]" +
			(optional == null           ? "" : optional.Value ? "?" : "-?") + ": " + value + " }";
	}
}

internal sealed class InferSlot(string name) : LuaType
{
	internal string Name
	{
		get => name;
	}

	public override string DisplayName
	{
		get => $"infer {name}";
	}
}

internal sealed class ConditionalType(LuaType subject, LuaType pattern, LuaType yes, LuaType no) : LuaType
{
	internal LuaType Subject
	{
		get => subject;
	}

	internal LuaType Pattern
	{
		get => pattern;
	}

	internal LuaType Yes
	{
		get => yes;
	}

	internal LuaType No
	{
		get => no;
	}

	internal bool ConstructorPattern { get; init; }

	public override string DisplayName
	{
		get => $"{subject} extends {(ConstructorPattern ? "new " : "")}{pattern} and {yes} or {no}";
	}
}

internal sealed class KeyOfType(LuaType target) : LuaType
{
	public LuaType Target
	{
		get => target;
	}

	public override string DisplayName
	{
		get => $"keyof {target}";
	}
}

internal sealed class TypeArithmetic(LuaType left, LuaType right, bool remove) : LuaType
{
	public LuaType Left
	{
		get => left;
	}

	public LuaType Right
	{
		get => right;
	}

	public bool Remove
	{
		get => remove;
	}

	public override string DisplayName
	{
		get => $"({left} {(remove ? "-" : "+")} {right})";
	}
}

internal sealed class IndexedType(LuaType target, LuaType index) : LuaType
{
	public LuaType Target
	{
		get => target;
	}

	public LuaType Index
	{
		get => index;
	}

	public override string DisplayName
	{
		get => $"{target}[{index}]";
	}
}

public sealed class LiteralType : LuaType
{
	public object Value { get; }

	public LiteralType(object value)
	{
		Value = value;
	}

	public override string DisplayName
	{
		get => Value switch
		{
			string s => $"\"{s}\"",
			bool b   => b ? "true" : "false",
			null     => "nil",
			_        => Value.ToString() ?? "literal",
		};
	}
}

public sealed class UnionType : LuaType
{
	public IReadOnlyList<LuaType> Types { get; }

	public UnionType(IReadOnlyList<LuaType> types)
	{
		Types = types;
	}

	public override string DisplayName
	{
		get => string.Join(" | ", Types.Select(t => t.DisplayName));
	}
}

public sealed class IntersectionType : LuaType
{
	public IReadOnlyList<LuaType> Types { get; }

	public IntersectionType(IReadOnlyList<LuaType> types)
	{
		Types = types;
	}

	public override string DisplayName
	{
		get => string.Join(" & ", Types.Select(t => t.DisplayName));
	}
}

public sealed class ArrayType : LuaType
{
	public LuaType Element { get; }

	internal long ProvenLength { get; init; }

	public ArrayType(LuaType element)
	{
		Element = element;
	}

	public override string DisplayName
	{
		get => $"{Element.DisplayName}[]";
	}
}

public sealed class NullableType : LuaType
{
	public LuaType Inner { get; }

	public NullableType(LuaType inner)
	{
		Inner = inner;
	}

	public override string DisplayName
	{
		get => $"{Inner.DisplayName}?";
	}
}

public sealed class TupleType : LuaType
{
	public IReadOnlyList<LuaType> Elements { get; }

	public TupleType(IReadOnlyList<LuaType> elements)
	{
		Elements = elements;
	}

	public override string DisplayName
	{
		get => "[" + string.Join(", ", Elements.Select(t => t.DisplayName)) + "]";
	}
}

public sealed class GenericType : LuaType
{
	public LuaType                Base { get; }
	public IReadOnlyList<LuaType> Args { get; }

	public GenericType(LuaType @base, IReadOnlyList<LuaType> args)
	{
		Base = @base;
		Args = args;
	}

	public override string DisplayName
	{
		get => $"{Base.DisplayName}<{string.Join(", ", Args.Select(t => t.DisplayName))}>";
	}
}

internal sealed record MethodResult(string ReadField, IReadOnlyDictionary<string, (int Slot, LuaType Constant)> Fields);

public sealed class FunctionType : LuaType
{
	internal sealed record Cast(string Parameter, LuaType Positive, LuaType Negative, int TrueMode, int FalseMode);

	internal Cast[]                      ReturnCasts        { get; init; } = [];
	internal bool                        IsCFunctionPointer { get; init; }
	internal ConstructorOptions          Constructor        { get; init; }
	internal IReadOnlyList<FunctionType> UnionBranches      { get; init; } = [];
	internal LuaType[][]                 ReturnRows         { get; init; } = [];
	internal IReadOnlyList<LuaType>      DeclaredReturns    { get; }
	private  IReadOnlyList<LuaType>      _projectedReturns;

	internal static LuaType SlotAt(IReadOnlyList<LuaType> row, int index)
	{
		if (index < row.Count)
		{
			return row[index].ResultSlot(0);
		}

		return row.LastOrDefault() is VariadicType tail ? tail.Inner : Nil;
	}

	private IReadOnlyList<LuaType> ProjectRows()
	{
		static int FixedWidth(IReadOnlyList<LuaType> row)
		{
			return row.Count - (row.LastOrDefault() is VariadicType ? 1 : 0);
		}

		var width = Math.Max(FixedWidth(DeclaredReturns), ReturnRows.Max(row => FixedWidth(row)));

		LuaType Column(int i)
		{
			var values = ReturnRows.Select(row => SlotAt(row, i));
			if (DeclaredReturns.Count == 0)
			{
				return UnionOf(values.ToArray());
			}

			var fallback = SlotAt(DeclaredReturns, i);
			return UnionOf(values.Where(t => !TypeCheck.IsAssignable(fallback, t)).Prepend(fallback).ToArray());
		}

		var columns = Enumerable.Range(0, width).Select(Column).ToList();
		if (DeclaredReturns.LastOrDefault() is VariadicType || ReturnRows.Any(row => row.LastOrDefault() is VariadicType))

		{
			columns.Add(new VariadicType(Column(width)));
		}

		return columns;
	}

	internal MethodResult                 ReceiverResult { get; init; }
	public   IReadOnlyList<FunctionParam> Params         { get; }

	public IReadOnlyList<LuaType> Returns
	{
		get => ReturnRows.Length == 0
			? DeclaredReturns
			: _projectedReturns ??= ProjectRows();
	}

	public  bool                 Async           { get; }
	public  IReadOnlySet<string> ConstParameters { get; init; } = new HashSet<string>();
	private string               _noDiscardMessage;

	public string NoDiscardMessage
	{
		get => _noDiscardMessage;
		init => _noDiscardMessage = value;
	}

	internal void MarkNoDiscard()
	{
		_noDiscardMessage ??= "no discard";
	}

	public IReadOnlyList<FunctionType>          Overloads       { get; init; } = [];
	public IReadOnlyDictionary<string, LuaType> GenericDefaults { get; init; } = new Dictionary<string, LuaType>();
	public IReadOnlyDictionary<string, LuaType> TypeParameters  { get; init; } = new Dictionary<string, LuaType>();

	public FunctionType(IReadOnlyList<FunctionParam> @params, IReadOnlyList<LuaType> returns, bool async = false)
	{
		Params          = @params;
		DeclaredReturns = returns;
		Async           = async;
	}

	public override string DisplayName
	{
		get
		{
			var prefix = Async ? "async fun(" : "fun(";
			var ps     = string.Join(", ", Params.Select(p => p.ToString()));
			var rs     = Returns.Count == 0 ? "" : ": " + string.Join(", ", Returns.Select(t => t.DisplayName));
			return prefix + ps + ")" + rs;
		}
	}
}

public sealed class FunctionParam
{
	internal string  TypeNameSlot { get; init; }
	public   string  Name         { get; }
	public   LuaType Type         { get; }
	public   bool    Optional     { get; }
	public   bool    Vararg       { get; }

	public FunctionParam(string name, LuaType type, bool optional = false, bool vararg = false)
	{
		Name     = name;
		Type     = type;
		Optional = optional;
		Vararg   = vararg;
	}

	public override string ToString()
	{
		if (Vararg)
		{
			return Name is null ? $"...: {Type.DisplayName}" : $"...{Name}: {Type.DisplayName}";
		}

		var n = Name ?? "_";
		return Optional ? $"{n}?: {Type.DisplayName}" : $"{n}: {Type.DisplayName}";
	}
}

public sealed class ObjectType : LuaType
{
	internal IReadOnlyDictionary<string, Parser.SourceRange> LibrarySites    { get; init; }
	public   FunctionType                                    CallSignature   { get; init; }
	public   IReadOnlyList<ObjectField>                      PrototypeFields { get; init; } = [];
	internal string                                          PrototypeClass  { get; init; }
	public   bool                                            IndexesSelf     { get; init; }
	public   LuaType                                         Metatable       { get; init; }
	public   FunctionType                                    NewIndex        { get; init; }
	internal IReadOnlySet<object>                            ClearedKeys     { get; init; }
	public   IReadOnlySet<string>                            OwnKeys         { get; init; }
	public   IReadOnlyList<ObjectField>                      Fields          { get; }

	public ObjectType(IReadOnlyList<ObjectField> fields)
	{
		Fields = fields;
	}

	internal ObjectType WithExportFields(IReadOnlyList<ObjectField> fields)
	{
		return new(fields)
		{
			PrototypeClass = PrototypeClass, LibrarySites = LibrarySites, ClearedKeys = ClearedKeys, CallSignature = CallSignature, PrototypeFields = PrototypeFields,
			IndexesSelf    = IndexesSelf, Metatable       = Metatable, NewIndex       = NewIndex, OwnKeys          = OwnKeys,
        };
	}

	public override string DisplayName
	{
		get => "{ " + string.Join(", ", Fields.Select(f => f.ToString())) + " }";
	}
}

public sealed class ObjectField
{
	internal object             Constant   { get; init; }
	internal Parser.SyntaxToken Definition { get; init; }
	public   string             Name       { get; }
	public   LuaType            KeyType    { get; }
	public   LuaType            ValueType  { get; }
	public   bool               Optional   { get; }

	public bool ReadOnly { get; }

	public ObjectField(string name, LuaType valueType, bool optional = false, LuaType keyType = null, bool readOnly = false)
	{
		ReadOnly  = readOnly;
		Name      = name;
		ValueType = valueType;
		Optional  = optional;
		KeyType   = keyType;
	}

	public override string ToString()
	{
		if (Name is not null)
		{
			return (ReadOnly ? "readonly " : "") + (Optional ? $"{Name}?: {ValueType.DisplayName}" : $"{Name}: {ValueType.DisplayName}");
		}

		return (ReadOnly ? "readonly " : "") + $"[{KeyType?.DisplayName ?? "any"}]: {ValueType.DisplayName}";
	}
}

public sealed class VariadicType : LuaType
{
	public LuaType Inner { get; }

	public VariadicType(LuaType inner)
	{
		Inner = inner;
	}

	public override string DisplayName
	{
		get => $"{Inner.DisplayName}...";
	}
}

public sealed class ModuleType : LuaType
{
	public string  ModuleName { get; }
	public LuaType ExportType { get; }

	public ModuleType(string moduleName, LuaType exportType)
	{
		ModuleName = moduleName;
		ExportType = exportType;
	}

	public override string DisplayName
	{
		get => ExportType.DisplayName;
	}
}
