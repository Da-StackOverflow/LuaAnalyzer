namespace LuaAnalyzer.Analysis;

public static class StdLib
{
    public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, LuaType>> Libraries { get; } =
        new Dictionary<string, IReadOnlyDictionary<string, LuaType>>(StringComparer.Ordinal)
        {
            ["string"] = StringLib(),
            ["table"] = TableLib(),
            ["math"] = MathLib(),
            ["io"] = IoLib(),
            ["os"] = OsLib(),
            ["coroutine"] = CoroutineLib(),
            ["debug"] = DebugLib(),
            ["package"] = PackageLib(),
        };

    public static LuaType FindMember(string library, string member) =>
        Libraries.TryGetValue(library, out var members) && members.TryGetValue(member, out var type)
            ? type
            : null;

    public static IEnumerable<FieldSymbol> MembersOf(string library)
    {
        if (!Libraries.TryGetValue(library, out var members))
        {
            yield break;
        }

        foreach (var (name, type) in members)
        {
            yield return new FieldSymbol { Name = name, Type = type, Range = default };
        }
    }

    public static bool IsLibrary(string name) => Libraries.ContainsKey(name);

    public static void Register(GlobalSymbolTable table)
    {
        foreach (var (lib, members) in Libraries)
        {
            var cls = new ClassSymbol { Name = lib, Range = default, Description = "stdlib" };
            foreach (var (name, type) in members)
            {
                cls.Fields.Add(new() { Name = name, Type = type, Range = default });
            }

            table.AddClass(cls, "<stdlib>");
        }
    }

    private static IReadOnlyDictionary<string, LuaType> StringLib() => Dict(
        ("byte", Fn([P("s", LuaType.String), P("i", LuaType.Integer, true)], [LuaType.Integer])),
        ("char", Fn([P("...", LuaType.Integer, vararg: true)], [LuaType.String])),
        ("find", Fn([P("s", LuaType.String), P("pattern", LuaType.String)], [LuaType.Integer])),
        ("format", Fn([P("formatstring", LuaType.String), P("...", LuaType.Any, vararg: true)], [LuaType.String])),
        ("gmatch", Fn([P("s", LuaType.String), P("pattern", LuaType.String)], [LuaType.Function])),
        ("gsub", Fn([P("s", LuaType.String), P("pattern", LuaType.String), P("repl", LuaType.Any)], [LuaType.String])),
        ("len", Fn([P("s", LuaType.String)], [LuaType.Integer])),
        ("lower", Fn([P("s", LuaType.String)], [LuaType.String])),
        ("match", Fn([P("s", LuaType.String), P("pattern", LuaType.String)], [LuaType.String])),
        ("rep", Fn([P("s", LuaType.String), P("n", LuaType.Integer)], [LuaType.String])),
        ("reverse", Fn([P("s", LuaType.String)], [LuaType.String])),
        ("sub", Fn([P("s", LuaType.String), P("i", LuaType.Integer), P("j", LuaType.Integer, true)], [LuaType.String])),
        ("upper", Fn([P("s", LuaType.String)], [LuaType.String])));

    private static IReadOnlyDictionary<string, LuaType> TableLib() => Dict(
        ("concat", Fn([P("list", LuaType.Table), P("sep", LuaType.String, true)], [LuaType.String])),
        ("insert", Fn([P("list", LuaType.Table), P("value", LuaType.Any)], [])),
        ("remove", Fn([P("list", LuaType.Table), P("pos", LuaType.Integer, true)], [LuaType.Any])),
        ("sort", Fn([P("list", LuaType.Table), P("comp", LuaType.Function, true)], [])),
        ("unpack", Fn([P("list", LuaType.Table)], [LuaType.Any])),
        ("pack", Fn([P("...", LuaType.Any, vararg: true)], [LuaType.Table])),
        ("move", Fn([P("a1", LuaType.Table), P("f", LuaType.Integer), P("e", LuaType.Integer), P("t", LuaType.Integer)], [LuaType.Table])));

    private static IReadOnlyDictionary<string, LuaType> MathLib() => Dict(
        ("abs", Fn([P("x", LuaType.Number)], [LuaType.Number])),
        ("acos", Fn([P("x", LuaType.Number)], [LuaType.Number])),
        ("asin", Fn([P("x", LuaType.Number)], [LuaType.Number])),
        ("atan", Fn([P("y", LuaType.Number)], [LuaType.Number])),
        ("ceil", Fn([P("x", LuaType.Number)], [LuaType.Integer])),
        ("cos", Fn([P("x", LuaType.Number)], [LuaType.Number])),
        ("deg", Fn([P("x", LuaType.Number)], [LuaType.Number])),
        ("exp", Fn([P("x", LuaType.Number)], [LuaType.Number])),
        ("floor", Fn([P("x", LuaType.Number)], [LuaType.Integer])),
        ("fmod", Fn([P("x", LuaType.Number), P("y", LuaType.Number)], [LuaType.Number])),
        ("huge", LuaType.Number),
        ("log", Fn([P("x", LuaType.Number)], [LuaType.Number])),
        ("max", Fn([P("...", LuaType.Number, vararg: true)], [LuaType.Number])),
        ("min", Fn([P("...", LuaType.Number, vararg: true)], [LuaType.Number])),
        ("modf", Fn([P("x", LuaType.Number)], [LuaType.Integer, LuaType.Number])),
        ("pi", LuaType.Number),
        ("rad", Fn([P("x", LuaType.Number)], [LuaType.Number])),
        ("random", Fn([P("m", LuaType.Integer, true), P("n", LuaType.Integer, true)], [LuaType.Number])),
        ("randomseed", Fn([P("x", LuaType.Integer, true)], [])),
        ("sin", Fn([P("x", LuaType.Number)], [LuaType.Number])),
        ("sqrt", Fn([P("x", LuaType.Number)], [LuaType.Number])),
        ("tan", Fn([P("x", LuaType.Number)], [LuaType.Number])),
        ("tointeger", Fn([P("x", LuaType.Any)], [LuaType.Integer])),
        ("type", Fn([P("x", LuaType.Any)], [LuaType.String])),
        ("ult", Fn([P("m", LuaType.Integer), P("n", LuaType.Integer)], [LuaType.Boolean])));

    private static IReadOnlyDictionary<string, LuaType> IoLib() => Dict(
        ("open", Fn([P("filename", LuaType.String), P("mode", LuaType.String, true)], [LuaType.Any])),
        ("read", Fn([P("...", LuaType.Any, vararg: true)], [LuaType.Any])),
        ("write", Fn([P("...", LuaType.Any, vararg: true)], [LuaType.Any])),
        ("close", Fn([P("file", LuaType.Any, true)], [LuaType.Boolean])),
        ("flush", Fn([], [])),
        ("lines", Fn([P("filename", LuaType.String, true)], [LuaType.Function])));

    private static IReadOnlyDictionary<string, LuaType> OsLib() => Dict(
        ("clock", Fn([], [LuaType.Number])),
        ("date", Fn([P("format", LuaType.String, true)], [LuaType.Any])),
        ("difftime", Fn([P("t2", LuaType.Number), P("t1", LuaType.Number)], [LuaType.Number])),
        ("execute", Fn([P("command", LuaType.String, true)], [LuaType.Any])),
        ("exit", Fn([P("code", LuaType.Any, true)], [])),
        ("getenv", Fn([P("varname", LuaType.String)], [LuaType.String])),
        ("remove", Fn([P("filename", LuaType.String)], [LuaType.Boolean])),
        ("rename", Fn([P("old", LuaType.String), P("newn", LuaType.String)], [LuaType.Boolean])),
        ("time", Fn([P("table", LuaType.Table, true)], [LuaType.Integer])));

    private static IReadOnlyDictionary<string, LuaType> CoroutineLib() => Dict(
        ("create", Fn([P("f", LuaType.Function)], [LuaType.Thread])),
        ("resume", Fn([P("co", LuaType.Thread), P("...", LuaType.Any, vararg: true)], [LuaType.Boolean])),
        ("running", Fn([], [LuaType.Thread])),
        ("status", Fn([P("co", LuaType.Thread)], [LuaType.String])),
        ("wrap", Fn([P("f", LuaType.Function)], [LuaType.Function])),
        ("yield", Fn([P("...", LuaType.Any, vararg: true)], [LuaType.Any])));

    private static IReadOnlyDictionary<string, LuaType> DebugLib() => Dict(
        ("getinfo", Fn([P("thread", LuaType.Any), P("f", LuaType.Any, true)], [LuaType.Table])),
        ("traceback", Fn([P("message", LuaType.String, true)], [LuaType.String])));

    private static IReadOnlyDictionary<string, LuaType> PackageLib() => Dict(
        ("path", LuaType.String),
        ("cpath", LuaType.String),
        ("loaded", LuaType.Table),
        ("preload", LuaType.Table));

    private static FunctionType Fn(FunctionParam[] ps, LuaType[] rets) => new(ps, rets);

    private static FunctionParam P(string name, LuaType type, bool optional = false, bool vararg = false) =>
        new(name, type, optional, vararg);

    private static IReadOnlyDictionary<string, LuaType> Dict(params (string, LuaType)[] items) =>
        items.ToDictionary(i => i.Item1, i => i.Item2, StringComparer.Ordinal);

}
