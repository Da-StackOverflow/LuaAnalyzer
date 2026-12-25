namespace LuaAnalyzer.Analysis;

public abstract class LuaType : IEquatable<LuaType>
{
    public static LuaType Nil { get; } = new PrimitiveType(LuaPrimitiveKind.Nil);
    public static LuaType Boolean { get; } = new PrimitiveType(LuaPrimitiveKind.Boolean);
    public static LuaType Number { get; } = new PrimitiveType(LuaPrimitiveKind.Number);
    public static LuaType Integer { get; } = new PrimitiveType(LuaPrimitiveKind.Integer);
    public static LuaType String { get; } = new PrimitiveType(LuaPrimitiveKind.String);
    public static LuaType Table { get; } = new PrimitiveType(LuaPrimitiveKind.Table);
    public static LuaType Function { get; } = new PrimitiveType(LuaPrimitiveKind.Function);
    public static LuaType Thread { get; } = new PrimitiveType(LuaPrimitiveKind.Thread);
    public static LuaType Userdata { get; } = new PrimitiveType(LuaPrimitiveKind.Userdata);
    public static LuaType Any { get; } = new PrimitiveType(LuaPrimitiveKind.Any);
    public static LuaType Unknown { get; } = new PrimitiveType(LuaPrimitiveKind.Unknown);
    public static LuaType Never { get; } = new PrimitiveType(LuaPrimitiveKind.Never);
    public static LuaType True { get; } = new LiteralType(true);
    public static LuaType False { get; } = new LiteralType(false);

    public abstract string DisplayName { get; }

    public virtual bool Equals(LuaType other) => other is not null && GetType() == other.GetType() && DisplayName == other.DisplayName;

    public override bool Equals(object obj) => obj is LuaType other && Equals(other);

    public override int GetHashCode() => DisplayName.GetHashCode();

    public override string ToString() => DisplayName;

    public static LuaType Module(string moduleName, LuaType exportType) =>
        new ModuleType(moduleName, exportType);

    public static LuaType Named(string name) => name switch
    {
        "nil" => Nil,
        "boolean" => Boolean,
        "number" => Number,
        "integer" => Integer,
        "string" => String,
        "table" => Table,
        "function" => Function,
        "thread" => Thread,
        "userdata" => Userdata,
        "any" => Any,
        "unknown" => Unknown,
        "never" => Never,
        "true" => True,
        "false" => False,
        _ => new NamedType(name),
    };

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

    private static void AddUnique(List<LuaType> set, LuaType type)
    {
        if (set.Any(t => t.Equals(type)))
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

    public PrimitiveType(LuaPrimitiveKind kind) => Kind = kind;

    public override string DisplayName => Kind.ToString().ToLowerInvariant();
}

public sealed class NamedType : LuaType
{
    public string Name { get; }

    public NamedType(string name) => Name = name;

    public override string DisplayName => Name;
}

public sealed class LiteralType : LuaType
{
    public object Value { get; }

    public LiteralType(object value) => Value = value;

    public override string DisplayName => Value switch
    {
        string s => $"\"{s}\"",
        bool b => b ? "true" : "false",
        null => "nil",
        _ => Value.ToString() ?? "literal",
    };
}

public sealed class UnionType : LuaType
{
    public IReadOnlyList<LuaType> Types { get; }

    public UnionType(IReadOnlyList<LuaType> types) => Types = types;

    public override string DisplayName => string.Join(" | ", Types.Select(t => t.DisplayName));
}

public sealed class IntersectionType : LuaType
{
    public IReadOnlyList<LuaType> Types { get; }

    public IntersectionType(IReadOnlyList<LuaType> types) => Types = types;

    public override string DisplayName => string.Join(" & ", Types.Select(t => t.DisplayName));
}

public sealed class ArrayType : LuaType
{
    public LuaType Element { get; }

    public ArrayType(LuaType element) => Element = element;

    public override string DisplayName => $"{Element.DisplayName}[]";
}

public sealed class NullableType : LuaType
{
    public LuaType Inner { get; }

    public NullableType(LuaType inner) => Inner = inner;

    public override string DisplayName => $"{Inner.DisplayName}?";
}

public sealed class TupleType : LuaType
{
    public IReadOnlyList<LuaType> Elements { get; }

    public TupleType(IReadOnlyList<LuaType> elements) => Elements = elements;

    public override string DisplayName => "[" + string.Join(", ", Elements.Select(t => t.DisplayName)) + "]";
}

public sealed class GenericType : LuaType
{
    public LuaType Base { get; }
    public IReadOnlyList<LuaType> Args { get; }

    public GenericType(LuaType @base, IReadOnlyList<LuaType> args)
    {
        Base = @base;
        Args = args;
    }

    public override string DisplayName =>
        $"{Base.DisplayName}<{string.Join(", ", Args.Select(t => t.DisplayName))}>";
}

internal sealed record MethodResult(string ReadField, IReadOnlyDictionary<string, (int Slot, LuaType Constant)> Fields);

public sealed class FunctionType : LuaType
{
    internal MethodResult ReceiverResult { get; init; }
    public IReadOnlyList<FunctionParam> Params { get; }
    public IReadOnlyList<LuaType> Returns { get; }
    public bool Async { get; }
    public string NoDiscardMessage { get; init; }
    public IReadOnlyList<FunctionType> Overloads { get; init; } = [];
    public IReadOnlyDictionary<string, LuaType> GenericDefaults { get; init; } = new Dictionary<string, LuaType>();
    public IReadOnlyDictionary<string, LuaType> TypeParameters { get; init; } = new Dictionary<string, LuaType>();

    public FunctionType(IReadOnlyList<FunctionParam> @params, IReadOnlyList<LuaType> returns, bool async = false)
    {
        Params = @params;
        Returns = returns;
        Async = async;
    }

    public override string DisplayName
    {
        get
        {
            var prefix = Async ? "async fun(" : "fun(";
            var ps = string.Join(", ", Params.Select(p => p.ToString()));
            var rs = Returns.Count == 0 ? "" : ": " + string.Join(", ", Returns.Select(t => t.DisplayName));
            return prefix + ps + ")" + rs;
        }
    }
}

public sealed class FunctionParam
{
    public string Name { get; }
    public LuaType Type { get; }
    public bool Optional { get; }
    public bool Vararg { get; }

    public FunctionParam(string name, LuaType type, bool optional = false, bool vararg = false)
    {
        Name = name;
        Type = type;
        Optional = optional;
        Vararg = vararg;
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
    internal IReadOnlyDictionary<string,LuaAnalyzer.Parser.SourceRange> LibrarySites { get; init; }
    public FunctionType CallSignature { get; init; }
    public IReadOnlyList<ObjectField> PrototypeFields { get; init; } = [];
    public bool IndexesSelf { get; init; }
    public LuaType Metatable { get; init; }
    public FunctionType NewIndex { get; init; }
    public IReadOnlySet<string> OwnKeys { get; init; }
    public IReadOnlyList<ObjectField> Fields { get; }

    public ObjectType(IReadOnlyList<ObjectField> fields) => Fields = fields;

    public override string DisplayName =>
        "{ " + string.Join(", ", Fields.Select(f => f.ToString())) + " }";
}

public sealed class ObjectField
{
    public string Name { get; }
    public LuaType KeyType { get; }
    public LuaType ValueType { get; }
    public bool Optional { get; }

    public ObjectField(string name, LuaType valueType, bool optional = false, LuaType keyType = null)
    {
        Name = name;
        ValueType = valueType;
        Optional = optional;
        KeyType = keyType;
    }

    public override string ToString()
    {
        if (Name is not null)
        {
            return Optional ? $"{Name}?: {ValueType.DisplayName}" : $"{Name}: {ValueType.DisplayName}";
        }

        return $"[{KeyType?.DisplayName ?? "any"}]: {ValueType.DisplayName}";
    }
}

public sealed class VariadicType : LuaType
{
    public LuaType Inner { get; }

    public VariadicType(LuaType inner) => Inner = inner;

    public override string DisplayName => $"{Inner.DisplayName}...";
}

public sealed class ModuleType : LuaType
{
    public string ModuleName { get; }
    public LuaType ExportType { get; }

    public ModuleType(string moduleName, LuaType exportType)
    {
        ModuleName = moduleName;
        ExportType = exportType;
    }

    public override string DisplayName => ExportType.DisplayName;
}
