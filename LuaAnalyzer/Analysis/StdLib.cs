using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public static partial class StdLib
{
	public static IReadOnlyDictionary<string, IReadOnlyDictionary<string, LuaType>> Libraries { get; } =
		new Dictionary<string, IReadOnlyDictionary<string, LuaType>>(StringComparer.Ordinal)
		{
			["string"]    = StringLib(),
			["utf8"]      = Utf8Lib(),
			["table"]     = TableLib(),
			["math"]      = MathLib(),
			["jit"]       = JitLib(),
			["bit"]       = BitLib(true),
			["bit32"]     = BitLib(false),
			["io"]        = IoLib(),
			["os"]        = OsLib(),
			["coroutine"] = CoroutineLib(),
			["debug"]     = DebugLib(),
			["package"]   = PackageLib(),
		};

	// Annotate the actual signatures once, so aliases retain the contract and shadowed names do not.
	static StdLib()
	{
		static void Mark(IReadOnlyDictionary<string, LuaType> members, params string[] names)
		{
			foreach (var name in names)

			{
				if (members.GetValueOrDefault(name) is FunctionType fn)
				{
					fn.MarkNoDiscard();
				}
			}
		}

		Mark(Globals, "load", "loadstring", "tonumber");
		foreach (var lib in new[] { "bit", "bit32", })
		{
			Mark(Libraries[lib], Libraries[lib].Keys.ToArray());
		}

		Mark(Libraries["coroutine"], "create",  "isyieldable", "running",  "status",       "wrap");
		Mark(Libraries["debug"],     "getfenv", "getinfo",     "getlocal", "getmetatable", "getregistry", "getupvalue", "upvalueid");
		Mark(Libraries["io"],        "read");
		Mark(FileMethods,            "read");
		Mark(Libraries["jit"],       "status");
		Mark(Libraries["string"],    "find",   "format", "sub");
		Mark(Libraries["table"],     "concat", "maxn",   "pack", "getn", "create");
		Mark(Libraries["utf8"],      "len");
		foreach (var name in new[] { "load", "new", "typeof", "cast", "sizeof", "alignof", "offsetof", "istype", "errno", })

		{
			((FunctionType)FfiMember(name)).MarkNoDiscard();
		}
	}

	internal static bool Available(string library, string member, LuaLanguageLevel version)
	{
		return (library, member) switch
		{
			("string", "pack" or "packsize" or "unpack") or ("utf8", _) or
				("math", "maxinteger" or "mininteger" or "tointeger" or "type" or "ult") => version >= LuaLanguageLevel.Lua53,
			("math", "atan2" or "pow" or "cosh" or "sinh" or "tanh" or "frexp" or "ldexp") => version <= LuaLanguageLevel.Lua52,
			("math", "log10")                                                              => version < LuaLanguageLevel.Lua52,
			("bit" or "jit" or "string.buffer", _)                                         => version is LuaLanguageLevel.LuaJit or LuaLanguageLevel.LuaJit2 or LuaLanguageLevel.LuaJit3,
			("bit32", _)                                                                   => version == LuaLanguageLevel.Lua52,
			("package", "loaders" or "seeall") or ("debug", "setfenv")                     => version < LuaLanguageLevel.Lua52,
			("package", "searchers")                                                       => version >= LuaLanguageLevel.Lua52,
			("package", "searchpath") or ("debug", "upvalueid" or "upvaluejoin")           => version != LuaLanguageLevel.Lua51,
			("debug", "getfenv")                                                           => version == LuaLanguageLevel.Lua51,
			("coroutine", "close")                                                         => version >= LuaLanguageLevel.Lua54,
			_ => library != "table" || member switch
			{
				"pack" or "unpack"                          => version != LuaLanguageLevel.Lua51,
				"move"                                      => version is LuaLanguageLevel.Lua53 or LuaLanguageLevel.Lua54 or LuaLanguageLevel.Lua55,
				"create"                                    => version == LuaLanguageLevel.Lua55,
				"foreach" or "foreachi" or "getn" or "maxn" => version is LuaLanguageLevel.Lua51 or LuaLanguageLevel.LuaJit or LuaLanguageLevel.LuaJit2 or LuaLanguageLevel.LuaJit3,
				_                                           => true,
			},
		};
	}

	public static LuaType FindMember(string library, string member, LuaLanguageLevel version = LuaLanguageLevel.Lua53)
	{
		return Available(library, member, version) && TryMembers(library, out var members) && members.TryGetValue(member, out var type)
			? Versioned(library, member, version, type)
			: null;
	}

	private static FunctionType PatternIterator(bool withStart)
	{
		FunctionParam[] args = [P("s", LuaType.String), P("pattern", LuaType.String),];
		return Fn(withStart ? [.. args, P("init", LuaType.Integer, true),] : args, [Fn([], [new VariadicType(LuaType.Any),]),]);
	}

	private static readonly FunctionType PatternIterator54 = PatternIterator(true);

	private static LuaType Versioned(string library, string name, LuaLanguageLevel version, LuaType type)
	{
		var result = VersionSignature(library, name, version, type);
		if (!ReferenceEquals(result, type) && type is FunctionType { NoDiscardMessage: not null, } && result is FunctionType fn)

		{
			fn.MarkNoDiscard();
		}

		return result;
	}

	private static LuaType VersionSignature(string library, string name, LuaLanguageLevel version, LuaType type)
	{
		if (library == "file" && name == "close" && version >= LuaLanguageLevel.Lua52)
		{
			var why = LuaType.UnionOf(new LiteralType("exit"), new LiteralType("signal"));
			return new FunctionType([SelfFile(),], []) { ReturnRows = [[LuaType.True, why, LuaType.Integer,], [LuaType.Nil, why, LuaType.Integer,],], };
		}

		if (library == "string" && name == "gmatch" && version >= LuaLanguageLevel.Lua54)
		{
			return PatternIterator54;
		}

		if (library == "math" && name == "atan" && version >= LuaLanguageLevel.Lua53)

		{
			return Fn([P("y", LuaType.Number), P("x", LuaType.Number, true),], [LuaType.Number,]);
		}

		if (library == "math" && name == "randomseed" && version >= LuaLanguageLevel.Lua54)

		{
			return Fn([P("x", LuaType.Integer, true), P("y", LuaType.Integer, true),], [LuaType.Integer, LuaType.Integer,]);
		}

		if (library == "debug" && name == "getlocal" && version == LuaLanguageLevel.Lua51)

		{
			return ThreadForms([P("level", LuaType.Integer), P("index", LuaType.Integer),],
				[new NullableType(LuaType.String), new NullableType(LuaType.Any),]);
		}

		if (library == "os" && name == "execute" && version < LuaLanguageLevel.Lua52)

		{
			return Fn([P("command", LuaType.String, true),], [LuaType.Integer,]);
		}

		if (library == "os" && name == "exit" && version == LuaLanguageLevel.Lua51)

		{
			return Fn([P("code", LuaType.Integer, true),], []);
		}

		if (library == "coroutine" && name == "running" && version < LuaLanguageLevel.Lua52)

		{
			return Fn([], [new NullableType(LuaType.Thread),]);
		}

		if (library == "utf8" && version >= LuaLanguageLevel.Lua54 && name is "codes" or "len" or "codepoint" && type is FunctionType fn)

		{
			return new FunctionType([.. fn.Params, P("lax", LuaType.Boolean, true),], fn.DeclaredReturns) { ReturnRows = fn.ReturnRows, };
		}

		return type;
	}

	public static IEnumerable<FieldSymbol> MembersOf(string library, LuaLanguageLevel version = LuaLanguageLevel.Lua53)
	{
		if (!TryMembers(library, out var members))
		{
			yield break;
		}

		foreach (var (name, type) in members)
		{
			if (!Available(library, name, version))
			{
				continue;
			}

			yield return new() { Name = name, Type = Versioned(library, name, version, type), Range = default, };
		}
	}

	private static bool TryMembers(string library, out IReadOnlyDictionary<string, LuaType> members)
	{
		if (library == "string.buffer")
		{
			members = BufferMethods;
			return true;
		}

		if (library != "file")
		{
			return Libraries.TryGetValue(library, out members);
		}

		members = FileMethods;
		return true;
	}

	public static bool IsLibrary(string name)
	{
		return Libraries.ContainsKey(name);
	}

	public static bool IsLibrary(string name, LuaLanguageLevel version)
	{
		return IsLibrary(name) && Available(name, "", version);
	}

	private static IReadOnlyDictionary<string, LuaType> BitLib(bool jit)
	{
		var i     = LuaType.Integer;
		var x     = P("x",   i);
		var rest  = P("...", i, vararg: true);
		var fold  = Fn(jit ? [x, P("x2", i), rest,] : [rest,], [i,]);
		var shift = Fn([x, P(jit ? "n" : "disp", i),],         [i,]);
		var unary = Fn([x,],                                   [i,]);
		var methods = new Dictionary<string, LuaType>
		{
			["band"]                  = fold, ["bor"]                    = fold, ["bxor"]    = fold, ["bnot"] = unary,
			["arshift"]               = shift, ["lshift"]                = shift, ["rshift"] = shift,
			[jit ? "rol" : "lrotate"] = shift, [jit ? "ror" : "rrotate"] = shift,
		};
		if (jit)
		{
			methods["tobit"] = methods["bswap"] = unary;
			methods["tohex"] = Fn([x, P("n", i, true),], [LuaType.String,]);
		}
		else
		{
			var field = P("field", i);
			var width = P("width", i, true);
			methods["btest"]   = Fn([rest,],                               [LuaType.Boolean,]);
			methods["extract"] = Fn([P("n", i), field, width,],            [i,]);
			methods["replace"] = Fn([P("n", i), P("v", i), field, width,], [i,]);
		}

		return methods;
	}

	private static readonly IReadOnlyDictionary<string, LuaType> Globals = GlobalSignatures();

	private static IReadOnlyDictionary<string, LuaType> GlobalSignatures()
	{
		var s       = LuaType.String;
		var t       = LuaType.Table;
		var target  = LuaType.UnionOf(LuaType.Function, LuaType.Integer);
		var message = LuaType.UnionOf(s,                LuaType.Number);
		var mode    = P("mode",      s, true);
		var env     = P("env",       t, true);
		var chunk   = P("chunkname", s, true);
		var any     = LuaType.Any;
		var rest    = P("...",   any, vararg: true);
		var value   = P("v",     any);
		var table   = P("table", t);
		var key     = P("index", any);
		return Dict(("_VERSION", s), ("_G", t), ("_ENV", t),
			("assert", Fn([value, rest,],                                                         [any, new VariadicType(any),])),
			("collectgarbage", Fn([P("opt",            s,               true), rest,],            [any,])),
			("dofile", Fn([P("filename",               s,               true),],                  [new VariadicType(any),])),
			("error", Fn([P("message",                 any), P("level", LuaType.Integer, true),], [])),
			("getmetatable", Fn([P("object",           any),],                                    [any,])),
			("setmetatable", Fn([table, P("metatable", new NullableType(t)),],                    [t,])),
			("ipairs", Fn([table,],                                                               [Fn([P("tbl",          any), P("i", LuaType.Integer, true),], [LuaType.Integer, any,]),])),
			("pairs", Fn([table,],                                                                [Fn([table, P("index", any,         true),],                  [any, any,]), t, any,])),
			("next", Fn([table, P("index", any, true),],                                          [any, any,])),
			("print", Fn([rest,],                                                                 [])),
			("rawequal", Fn([P("v1", any), P("v2", any),],                                        [LuaType.Boolean,])),
			("rawget", Fn([table, key,],                                                          [any,])),
			("rawset", Fn([table, key, P("value", any),],                                         [t,])),
			("require", Fn([P("modname",          s),],                                           [any,])),
			("tonumber", new FunctionType([P("e", any),], [new NullableType(LuaType.Number),])
				{ Overloads = [Fn([P("e", s), P("base", LuaType.Integer),], [new NullableType(LuaType.Integer),]),], }),
			("tostring", Fn([value,], [s,])), ("type", Fn([value,], [s,])),
			("load", ResultPair([P("chunk",        LuaType.UnionOf(s, LuaType.Function)), chunk, mode, env,], LuaType.Function)),
			("loadfile", ResultPair([P("filename", s, true), mode, env,],                                     LuaType.Function)),
			("loadstring", ResultPair([P("text",   s), chunk,],                                               LuaType.Function)),
			("getfenv", Fn([P("f",                 target,           true),],                                         [t,])),
			("setfenv", Fn([P("f",                 target), P("env", t),],                                            [])),
			("newproxy", Fn([P("proxy",            LuaType.UnionOf(LuaType.Boolean, t, LuaType.Named("userdata"))),], [LuaType.Named("userdata"),])),
			("module", Fn([P("name",               s), P("...", LuaType.Function, vararg: true),],                    [])),
			("unpack", Libraries["table"]["unpack"]),
			("select", Fn([P("index", LuaType.UnionOf(LuaType.Integer, s)), P("...", LuaType.Any,                vararg: true),],              [new VariadicType(LuaType.Any),])),
			("pcall", Fn([P("f",      LuaType.Function), P("...",                    LuaType.Any,                vararg: true),],              [LuaType.Boolean, new VariadicType(LuaType.Any),])),
			("xpcall", Fn([P("f",     LuaType.Function), P("msgh",                   LuaType.Function), P("...", LuaType.Any, vararg: true),], [LuaType.Boolean, new VariadicType(LuaType.Any),])),
			("rawlen", Fn([P("v",     LuaType.UnionOf(s, t)),],                                                                                [LuaType.Integer,])),
			("warn", Fn([P("msg1",    message), P("...", message, vararg: true),],                                                             [])));
	}

	public static LuaType FindGlobal(string name, LuaLanguageLevel version)
	{
		return name switch
		{
			"loadstring" or "module" or "unpack" or "newproxy" or "getfenv" or "setfenv"
				when version >= LuaLanguageLevel.Lua52 => null,
			"_ENV" when version < LuaLanguageLevel.Lua53   => null,
			"rawlen" when version < LuaLanguageLevel.Lua52 => null,
			"warn" when version < LuaLanguageLevel.Lua54   => null,
			_                                              => Globals.GetValueOrDefault(name),
		};
	}

	public static IEnumerable<KeyValuePair<string, LuaType>> GlobalMembers(LuaLanguageLevel version)
	{
		return Globals.Where(pair => FindGlobal(pair.Key, version) != null);
	}

	public static void Register(GlobalSymbolTable table, LuaLanguageLevel version = LuaLanguageLevel.Lua53)
	{
		foreach (var (lib, members) in Libraries)
		{
			if (!IsLibrary(lib, version))
			{
				continue;
			}

			var cls = new ClassSymbol { Name = lib, Range = default, Description = "stdlib", };
			foreach (var (name, type) in members)
			{
				if (!Available(lib, name, version))
				{
					continue;
				}

				cls.Fields.Add(new() { Name = name, Type = Versioned(lib, name, version, type), Range = default, });
			}

			table.AddClass(cls, "<stdlib>");
		}
	}

	private static IReadOnlyDictionary<string, LuaType> Utf8Lib()
	{
		return Dict(
			("charpattern", LuaType.String),
			("char", Fn([P("...",      LuaType.Integer, vararg: true),],                                                [LuaType.String,])),
			("codes", Fn([P("s",       LuaType.String),],                                                               [Fn([P("s", LuaType.String), P("i", LuaType.Integer, true),], [LuaType.Integer, LuaType.Integer,]),])),
			("codepoint", Fn([P("s",   LuaType.String), P("i", LuaType.Integer, true), P("j", LuaType.Integer, true),], [LuaType.Integer,])),
			("len", ResultPair([P("s", LuaType.String), P("i", LuaType.Integer, true), P("j", LuaType.Integer, true),], LuaType.Integer, LuaType.Integer)),
			("offset", new FunctionType([P("s", LuaType.String), P("n", LuaType.Integer), P("i", LuaType.Integer, true),], [LuaType.Integer,])
				{ Overloads = [Fn([P("s", LuaType.String),], [LuaType.Integer,]),], }));
	}

	private static IReadOnlyDictionary<string, LuaType> StringLib()
	{
		return Dict(
			("pack", Fn([P("fmt",     LuaType.String), P("...", LuaType.Any, vararg: true),],                                            [LuaType.String,])),
			("packsize", Fn([P("fmt", LuaType.String),],                                                                                 [LuaType.Integer,])),
			("unpack", Fn([P("fmt",   LuaType.String), P("s",       LuaType.String), P("pos", LuaType.Integer, true),],                  [new VariadicType(LuaType.Any),])),
			("byte", Fn([P("s",       LuaType.String), P("i",       LuaType.Integer,          true), P("j",    LuaType.Integer, true),], [LuaType.Integer,])),
			("dump", Fn([P("func",    LuaType.Function), P("strip", LuaType.Boolean,          true),],                                   [LuaType.String,])),
			("char", Fn([P("...",     LuaType.Integer,              vararg: true),],                                                     [LuaType.String,])),
			("find", Fn([P("s", LuaType.String), P("pattern", LuaType.String), P("init", LuaType.Integer, true), P("plain", LuaType.Boolean, true),],
				[new NullableType(LuaType.Integer), new NullableType(LuaType.Integer), new VariadicType(LuaType.Any),])),
			("format", Fn([P("formatstring", LuaType.String), P("...", LuaType.Any, vararg: true),], [LuaType.String,])),
			("gmatch", PatternIterator(false)),
			("gsub", Fn([
				P("s",    LuaType.String), P("pattern", LuaType.UnionOf(LuaType.String, LuaType.Number)),
				P("repl", LuaType.UnionOf(LuaType.String,                               LuaType.Number, LuaType.Table, LuaType.Function)), P("n", LuaType.Integer, true),
			], [LuaType.String, LuaType.Integer,])),
			("len", Fn([P("s",     LuaType.String),],                                                                 [LuaType.Integer,])),
			("lower", Fn([P("s",   LuaType.String),],                                                                 [LuaType.String,])),
			("match", Fn([P("s",   LuaType.String), P("pattern", LuaType.String), P("init", LuaType.Integer, true),], [new VariadicType(LuaType.Any),])),
			("rep", Fn([P("s",     LuaType.String), P("n",       LuaType.Integer), P("sep", LuaType.String,  true),], [LuaType.String,])),
			("reverse", Fn([P("s", LuaType.String),],                                                                 [LuaType.String,])),
			("sub", Fn([P("s",     LuaType.String), P("i", LuaType.Integer), P("j", LuaType.Integer, true),],         [LuaType.String,])),
			("upper", Fn([P("s",   LuaType.String),],                                                                 [LuaType.String,])));
	}

	private static IReadOnlyDictionary<string, LuaType> TableLib()
	{
		return Dict(
			("foreach", LegacyEach()), ("foreachi", LegacyEach()),
			("getn", Fn([P("list",   LuaType.Table),],                                                                                                   [LuaType.Integer,])),
			("maxn", Fn([P("table",  LuaType.Table),],                                                                                                   [LuaType.Number,])),
			("create", Fn([P("nseq", LuaType.Integer), P("nrec", LuaType.Integer, true),],                                                               [LuaType.Table,])),
			("concat", Fn([P("list", LuaType.Table), P("sep",    LuaType.String,  true), P("i", LuaType.Integer, true), P("j", LuaType.Integer, true),], [LuaType.String,])),
			("insert", new FunctionType([P("list", LuaType.Table), P("value", LuaType.Any),], [])
			{
				Overloads = [Fn([P("list", LuaType.Table), P("pos", LuaType.Integer), P("value", LuaType.Any),], []),],
			}),
			("remove", Fn([P("list", LuaType.Table), P("pos",  LuaType.Integer,  true),],                                                                          [LuaType.Any,])),
			("sort", Fn([P("list",   LuaType.Table), P("comp", LuaType.Function, true),],                                                                          [])),
			("unpack", Fn([P("list", LuaType.Table), P("i",    LuaType.Integer,  true), P("j", LuaType.Integer, true),],                                           [LuaType.Any,])),
			("pack", Fn([P("...",    LuaType.Any,              vararg: true),],                                                                                    [LuaType.Table,])),
			("move", Fn([P("a1",     LuaType.Table), P("f",    LuaType.Integer), P("e", LuaType.Integer), P("t", LuaType.Integer), P("a2", LuaType.Table, true),], [LuaType.Table,])));
	}

	private static IReadOnlyDictionary<string, LuaType> MathLib()
	{
		return Dict(
			("maxinteger", LuaType.Integer), ("mininteger", LuaType.Integer),
			("atan2", Fn([P("y", LuaType.Number), P("x", LuaType.Number),],  [LuaType.Number,])),
			("pow", Fn([P("x",   LuaType.Number), P("y", LuaType.Number),],  [LuaType.Number,])),
			("cosh", Fn([P("x",  LuaType.Number),],                          [LuaType.Number,])),
			("sinh", Fn([P("x",  LuaType.Number),],                          [LuaType.Number,])),
			("tanh", Fn([P("x",  LuaType.Number),],                          [LuaType.Number,])),
			("log10", Fn([P("x", LuaType.Number),],                          [LuaType.Number,])),
			("frexp", Fn([P("x", LuaType.Number),],                          [LuaType.Number, LuaType.Integer,])),
			("ldexp", Fn([P("m", LuaType.Number), P("e", LuaType.Integer),], [LuaType.Number,])),
			("abs", Fn([P("x",   LuaType.Number),],                          [LuaType.Number,])),
			("acos", Fn([P("x",  LuaType.Number),],                          [LuaType.Number,])),
			("asin", Fn([P("x",  LuaType.Number),],                          [LuaType.Number,])),
			("atan", Fn([P("y",  LuaType.Number),],                          [LuaType.Number,])),
			("ceil", Fn([P("x",  LuaType.Number),],                          [LuaType.Integer,])),
			("cos", Fn([P("x",   LuaType.Number),],                          [LuaType.Number,])),
			("deg", Fn([P("x",   LuaType.Number),],                          [LuaType.Number,])),
			("exp", Fn([P("x",   LuaType.Number),],                          [LuaType.Number,])),
			("floor", Fn([P("x", LuaType.Number),],                          [LuaType.Integer,])),
			("fmod", Fn([P("x",  LuaType.Number), P("y", LuaType.Number),],  [LuaType.Number,])),
			("huge", LuaType.Number),
			("log", Fn([P("x", LuaType.Number), P("base", LuaType.Number, true),], [LuaType.Number,])),
			("max", Extremum()), ("min", Extremum()),
			("modf", Fn([P("x", LuaType.Number),], [LuaType.Integer, LuaType.Number,])),
			("pi", LuaType.Number),
			("rad", Fn([P("x", LuaType.Number),], [LuaType.Number,])),
			("random", new FunctionType([P("m", LuaType.Integer), P("n", LuaType.Integer),], [LuaType.Integer,])
				{ Overloads = [Fn([], [LuaType.Number,]), Fn([P("m", LuaType.Integer),], [LuaType.Integer,]),], }),
			("randomseed", Fn([P("x", LuaType.Integer),],                          [])),
			("sin", Fn([P("x",        LuaType.Number),],                           [LuaType.Number,])),
			("sqrt", Fn([P("x",       LuaType.Number),],                           [LuaType.Number,])),
			("tan", Fn([P("x",        LuaType.Number),],                           [LuaType.Number,])),
			("tointeger", Fn([P("x",  LuaType.Any),],                              [new NullableType(LuaType.Integer),])),
			("type", Fn([P("x",       LuaType.Any),],                              [LuaType.UnionOf(new LiteralType("integer"), new LiteralType("float"), LuaType.Nil),])),
			("ult", Fn([P("m",        LuaType.Integer), P("n", LuaType.Integer),], [LuaType.Boolean,])));
	}

	private static IReadOnlyDictionary<string, LuaType> IoLib()
	{
		return Dict(
			("stdin", LuaType.Named("file")), ("stdout", LuaType.Named("file")), ("stderr", LuaType.Named("file")),
			("input", Fn([P("file",  LuaType.UnionOf(LuaType.String, LuaType.Named("file")), true),], [LuaType.Named("file"),])),
			("output", Fn([P("file", LuaType.UnionOf(LuaType.String, LuaType.Named("file")), true),], [LuaType.Named("file"),])),
			("tmpfile", Fn([],                                                                        [LuaType.Named("file"),])),
			("popen", Fn([P("prog",            LuaType.String), P("mode", LuaType.String, true),],    [LuaType.Named("file"),])),
			("type", Fn([P("obj",              LuaType.Any),],                                        [LuaType.UnionOf(new LiteralType("file"), new LiteralType("closed file"), LuaType.Nil),])),
			("open", ResultPair([P("filename", LuaType.String), P("mode", LuaType.String, true),], LuaType.Named("file"))),
			("read", ReadSignature(false)),
			("write", WriteSignature(false)),
			("close", Fn([P("file", LuaType.Named("file"), true),],         FileStatus())),
			("flush", Fn([],                                                FileStatus())),
			("lines", Fn([P("filename", LuaType.String, true), Formats(),], [Fn([], [LuaType.Any,]),])));
	}

	private static LuaType[] FileStatus()
	{
		return [LuaType.UnionOf(LuaType.True, LuaType.Nil), new NullableType(LuaType.String),];
	}

	private static FunctionParam Formats()
	{
		return P("...", LuaType.UnionOf(LuaType.String, LuaType.Integer), vararg: true);
	}

	private static FunctionParam SelfFile()
	{
		return P("self", LuaType.Named("file"));
	}

	private static FunctionType WriteSignature(bool method)
	{
		var rest = P("...", LuaType.UnionOf(LuaType.String, LuaType.Number), vararg: true);
		return ResultPair(method ? [SelfFile(), rest,] : [rest,], LuaType.Named("file"));
	}

	private static FunctionType ReadSignature(bool method)
	{
		return Fn(method ? [SelfFile(), Formats(),] : [Formats(),], [LuaType.Any, new VariadicType(LuaType.Any),]);
	}

	private static readonly IReadOnlyDictionary<string, LuaType> FileMethods = Dict(
		("close", ResultPair([SelfFile(),], LuaType.True)), ("flush", ResultPair([SelfFile(),], LuaType.True)),
		("read", ReadSignature(true)),                      ("write", WriteSignature(true)),
		("lines", Fn([SelfFile(), Formats(),], [Fn([], [LuaType.UnionOf(LuaType.String, LuaType.Integer, LuaType.Nil),]),])),
		("seek", ResultPair([SelfFile(), P("whence", LuaType.String,            true), P("offset", LuaType.Integer, true),], LuaType.Integer)),
		("setvbuf", Fn([SelfFile(), P("mode",        LuaType.String), P("size", LuaType.Integer,   true),], [])));

	private static IReadOnlyDictionary<string, LuaType> OsLib()
	{
		return Dict(
			("clock", Fn([], [LuaType.Number,])),
			("date", DateSignature()),
			("tmpname", Fn([],                                                                                      [LuaType.String,])),
			("setlocale", Fn([P("locale", new NullableType(LuaType.String)), P("category", LuaType.String, true),], [new NullableType(LuaType.String),])),
			("difftime", Fn([P("t2",      LuaType.Number), P("t1",                         LuaType.Number),],       [LuaType.Number,])),
			("execute", new FunctionType([P("command", LuaType.String),], [LuaType.UnionOf(LuaType.True, LuaType.Nil), LuaType.UnionOf(new LiteralType("exit"), new LiteralType("signal")), LuaType.Integer,])
				{ Overloads = [Fn([], [LuaType.Boolean,]),], }),
			("exit", Fn([P("code",       LuaType.Any, true), P("close", LuaType.Boolean, true),], [])),
			("getenv", Fn([P("varname",  LuaType.String),],                                       [new NullableType(LuaType.String),])),
			("remove", Fn([P("filename", LuaType.String),],                                       [LuaType.UnionOf(LuaType.True, LuaType.Nil), LuaType.String,])),
			("rename", Fn([P("oldname",  LuaType.String), P("newname", LuaType.String),],         [LuaType.UnionOf(LuaType.True, LuaType.Nil), LuaType.String,])),
			("time", Fn([P("table",      LuaType.Table,                true),],                   [LuaType.Integer,])));
	}

	private static IReadOnlyDictionary<string, LuaType> CoroutineLib()
	{
		return Dict(
			("create", Fn([P("f",  LuaType.Function),],                                    [LuaType.Thread,])),
			("resume", Fn([P("co", LuaType.Thread), P("...", LuaType.Any, vararg: true),], [LuaType.Boolean, new VariadicType(LuaType.Any),])),
			("running", Fn([],                                                             [LuaType.Thread, LuaType.Boolean,])),
			("isyieldable", Fn([P("co",          LuaType.Thread, true),],                  [LuaType.Boolean,])),
			("close", Fn([P("co",                LuaType.Thread),],                        [LuaType.Boolean, LuaType.Any,])),
			("status", Fn([P("co",               LuaType.Thread),],                        [LuaType.String,])),
			("wrap", Fn([P("f",                  LuaType.Function),],                      [Fn([P("...", LuaType.Any, vararg: true),], [new VariadicType(LuaType.Any),]),])),
			("yield", new FunctionType([P("...", LuaType.Any, vararg: true),], [new VariadicType(LuaType.Any),], true)));
	}

	private static FunctionType DateSignature()
	{
		var time      = P("time", LuaType.Number, true);
		var component = LuaType.UnionOf(LuaType.Integer, LuaType.String);
		var date = new ObjectType([
			.. new[] { "year", "month", "day", "hour", "min", "sec", "wday", "yday", }.Select(k => new ObjectField(k, component)),
			new("isdst", LuaType.Boolean),
		]);
		return new([P("format", LuaType.String, true), time,], [LuaType.String,])
		{
			Overloads =
			[
				Fn([P("format", new LiteralType("*t")), time,],  [date,]),
				Fn([P("format", new LiteralType("!*t")), time,], [date,]),
			],
		};
	}

	private static FunctionType ThreadForms(FunctionParam[] args, LuaType[] results, params FunctionType[] extra)
	{
		return new(args, results) { Overloads = [Fn([P("thread", LuaType.Thread), .. args,], results), .. extra,], };
	}

	private static FunctionType Identity(string name, FunctionParam second)
	{
		return new([P(name, new NamedType("T")), second,], [new NamedType("T"),])
			{ TypeParameters = new Dictionary<string, LuaType> { ["T"] = LuaType.Any, }, };
	}

	private static IReadOnlyDictionary<string, LuaType> DebugLib()
	{
		var i     = LuaType.Integer;
		var s     = LuaType.String;
		var f     = LuaType.Function;
		var u     = LuaType.Named("userdata");
		var name  = new NullableType(s);
		var index = P("index", i);
		var value = P("value", LuaType.Any);
		var info = new ObjectType([
			.. new[] { "name", "namewhat", "source", "short_src", "what", }.Select(k => new ObjectField(k,                                            s)),
			.. new[] { "linedefined", "lastlinedefined", "currentline", "nups", "nparams", "ftransfer", "ntransfer", }.Select(k => new ObjectField(k, i)),
			new("istailcall", LuaType.Boolean), new("isvararg", LuaType.Boolean), new("func", f), new("activelines", LuaType.Table),
		]);
		return Dict(
			("debug", Fn([],                                                           [])),
			("getfenv", Fn([P("o",          LuaType.Any),],                            [LuaType.Table,])),
			("gethook", Fn([P("thread",     LuaType.Thread,                   true),], [new NullableType(f), s, i,])),
			("getinfo", ThreadForms([P("f", LuaType.UnionOf(i, f)), P("what", s, true),], [new NullableType(info),])),
			("getlocal", ThreadForms([P("level", i), index,], [name, new NullableType(LuaType.Any),],
				Fn([P("f", f), index,], [name,]),             Fn([P("thread", LuaType.Thread), P("f", f), index,], [name,]))),
			("getmetatable", Fn([value,],                             [new NullableType(LuaType.Table),])),
			("getregistry", Fn([],                                    [LuaType.Table,])),
			("getupvalue", Fn([P("f",         f), P("up", i),],       [name, new NullableType(LuaType.Any),])),
			("getuservalue", Fn([P("u",       u), P("n",  i, true),], [LuaType.Any, LuaType.Boolean,])),
			("setcstacklimit", Fn([P("limit", i),],                   [LuaType.UnionOf(i, LuaType.Boolean),])),
			("setfenv", Identity("object", P("env", LuaType.Table))),
			("sethook", ThreadForms([P("hook",   f, true), P("mask", s, true), P("count", i, true),], [])),
			("setlocal", ThreadForms([P("level", i), index, value,],                                  [name,])),
			("setmetatable", Identity("value", P("meta", new NullableType(LuaType.Table), true))),
			("setupvalue", Fn([P("f",               f), P("up",          i), value,],               [name,])),
			("setuservalue", Fn([P("udata",         u), value, P("n",    i,                true),], [new NullableType(u),])),
			("traceback", ThreadForms([P("message", new NullableType(s), true), P("level", i, true),], [s,])),
			("upvalueid", Fn([P("f",                f), P("n",           i),],                         [LuaType.Named("lightuserdata"),])),
			("upvaluejoin", Fn([P("f1",             f), P("n1",          i), P("f2", f), P("n2", i),], [])));
	}

	private static IReadOnlyDictionary<string, LuaType> PackageLib()
	{
		return Dict(
			("path", LuaType.String),
			("cpath", LuaType.String),
			("loaded", LuaType.Table),
			("preload", LuaType.Table),
			("config", LuaType.String),
			("loaders", LuaType.Table),
			("searchers", LuaType.Table),
			("loadlib", Fn([P("libname", LuaType.String), P("funcname", LuaType.String),],
				[new NullableType(LuaType.Function), new NullableType(LuaType.String),])),
			("searchpath", ResultPair([
				P("name", LuaType.String), P("path", LuaType.String, true),
				P("sep",  LuaType.String,            true), P("rep", LuaType.String, true),
			], LuaType.String)),
			("seeall", Fn([P("module", LuaType.Table),], [])));
	}

	private static FunctionType Fn(FunctionParam[] ps, LuaType[] rets)
	{
		return new(ps, rets);
	}

	// Keep the public nullable projection, but retain the paired alternatives for flow analysis.
	private static FunctionType ResultPair(FunctionParam[] args, LuaType value, LuaType error = null)
	{
		error ??= LuaType.String;
		var first = value == LuaType.True ? LuaType.UnionOf(value, LuaType.Nil) : new NullableType(value);
		return new(args, [first, new NullableType(error),])
			{ ReturnRows = [[value,], [LuaType.Nil, error,],], };
	}

	private static FunctionParam P(string name, LuaType type, bool optional = false, bool vararg = false)
	{
		return new(name, type, optional, vararg);
	}

	private static IReadOnlyDictionary<string, LuaType> Dict(params (string, LuaType)[] items)
	{
		return items.ToDictionary(i => i.Item1, i => i.Item2, StringComparer.Ordinal);
	}
}
