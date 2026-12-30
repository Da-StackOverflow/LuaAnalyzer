using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public static partial class StdLib
{
	private static ObjectType Fields(IReadOnlyDictionary<string, LuaType> members)
	{
		return new(members.Select(pair => new ObjectField(pair.Key, pair.Value)).ToArray());
	}

	private static readonly ObjectType Util = JitUtil();

	private static readonly ObjectType Profile = Fields(Dict(
		("start", Fn([
			P("mode", LuaType.String), P("func", Fn([
				P("L",       LuaType.Thread),
				P("samples", LuaType.Integer), P("vmst", LuaType.String),
			], [])),
		], [])),
		("stop", Fn([], [])),
		("dumpstack", ThreadForms([P("fmt", LuaType.String), P("depth", LuaType.Integer),], [LuaType.String,]))));

	private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string Name, LuaLanguageLevel Version), ObjectType> ModuleViews = new();

	internal static LuaType BuiltinModule(string module, LuaLanguageLevel version)
	{
		if (IsLibrary(module, version))

		{
			return ModuleViews.GetOrAdd((module, version), static key => new(
				MembersOf(key.Name, key.Version).Select(f => new ObjectField(f.Name, f.Type)).ToArray()));
		}

		if (!IsLibrary("jit", version))
		{
			return null;
		}

		return module switch
		{
			"ffi"           => Ffi,
			"string.buffer" => BufferModule,
			"table.new"     => TableNew,
			"table.clear"   => TableClear,
			"jit.util"      => Util,
			"jit.profile"   => Profile,
			"jit.opt"       => Libraries["jit"]["opt"],
			_               => null,
		};
	}

	private static IReadOnlyDictionary<string, LuaType> JitLib()
	{
		var toggle = Fn([P("func", LuaType.UnionOf(LuaType.Function, LuaType.Boolean), true), P("recursive", LuaType.Boolean, true),], []);
		var flush  = new FunctionType(toggle.Params, []) { Overloads = [Fn([P("tr", LuaType.Number),], []),], };
		return Dict(("version", LuaType.String), ("version_num", LuaType.Number), ("arch", LuaType.String),
			("os", LuaType.UnionOf(new[] { "Windows", "Linux", "OSX", "BSD", "POSIX", "Other", }.Select(x => (LuaType)new LiteralType(x)).ToArray())),
			("on", toggle), ("off", toggle), ("flush", flush),
			("status", Fn([], [LuaType.Boolean, new VariadicType(LuaType.String),])),
			("opt", Fields(Dict(("start", Fn([P("...", LuaType.Any, vararg: true),], []))))));
	}

	internal static readonly FunctionType TableNew         = Fn([P("narray", LuaType.Integer), P("nhash", LuaType.Integer),], [LuaType.Table,]);
	internal static readonly FunctionType TableClear       = Fn([P("tab",    LuaType.Table),],                                []);
	private static readonly  LuaType      CType            = new NamedType("ffi.ctype");
	private static readonly  FunctionType CTypeConstructor = Fn([P("...", LuaType.Any, vararg: true),], [LuaType.Named("ffi.cdata"),]);

	internal static FunctionType ConstructorOf(LuaType type)
	{
		return type is CConstructor ctor ? ctor.Signature : ReferenceEquals(type, CType) ? CTypeConstructor : null;
	}

	private static readonly ObjectType Ffi = FfiModule();

	internal static bool IsFfiIntrinsic(LuaType type)
	{
		return ReferenceEquals(type, Ffi) || ReferenceEquals(type, CType) ||
			(type is FunctionType or ObjectType && Ffi.Fields.Any(f => ReferenceEquals(f.ValueType, type)));
	}

	internal static LuaType FfiMember(string name)
	{
		return Ffi.Fields.First(f => f.Name == name).ValueType;
	}

	internal static readonly ObjectType CallbackMethods = Fields(Dict(
		("free", Fn([P("self", LuaType.Named("ffi.cdata")),],                              [])),
		("set", Fn([P("self",  LuaType.Named("ffi.cdata")), P("func", LuaType.Function),], []))));

	private static ObjectType FfiModule()
	{
		var data = LuaType.Named("ffi.cdata");
		var type = CType;
		var s    = LuaType.String;
		var i    = LuaType.Integer;
		var b    = LuaType.Boolean;
		var any  = LuaType.Any;
		var ct   = P("ct",  LuaType.UnionOf(s, type, data));
		var rest = P("...", any, vararg: true);
		var dst  = P("dst", any);
		var len  = P("len", i);
		var ns   = new ObjectType([new(null, LuaType.Function, false, s),]);

		FunctionType MustUse(FunctionType signature)
		{
			return new(signature.Params, signature.DeclaredReturns, signature.Async)
			{
				NoDiscardMessage = "no discard",
			};
		}

		return Fields(Dict(("C", ns),               ("os", s), ("arch", s),
			("cdef", Fn([P("def", s), rest,], [])), ("load", MustUse(Fn([P("name", s), P("global", b, true),], [ns,]))),
			("new", MustUse(Fn([ct, rest,],                                                                    [data,]))), ("typeof", MustUse(Fn([ct, rest,], [type,]))),
			("cast", MustUse(Fn([ct, P("init", any),],                                                         [data,]))), ("metatype", Fn([ct, P("metatable", LuaType.Table),],                                [type,])),
			("gc", Fn([P("cdata",                                                                                                                              data), P("finalizer", LuaType.Function, true),], [data,])),
			("sizeof", MustUse(Fn([ct, P("nelem", i, true),], [new NullableType(i),]))),
			("alignof", MustUse(Fn([ct,],                     [i,]))), ("offsetof", MustUse(Fn([ct, P("field", s),],   [i, new NullableType(i), new NullableType(i),]))),
			("istype", MustUse(Fn([ct, P("obj",                                                                any),], [b,]))), ("errno", MustUse(Fn([P("newerr", i, true),], [i,]))),
			("string", Fn([P("ptr",                  any), P("len", i, true),], [s,])),
			("copy", new FunctionType([dst, P("src", any), len,], []) { Overloads = [Fn([dst, P("str", s),], []),], }),
			("fill", Fn([dst, len, P("c",            i, true),], [])), ("abi", Fn([P("param", s),], [b,]))));
	}

	private static ObjectType JitUtil()
	{
		var i    = LuaType.Integer;
		var s    = LuaType.String;
		var ni   = new NullableType(i);
		var ns   = new NullableType(s);
		var any  = new NullableType(LuaType.Any);
		var func = P("func",   LuaType.Function);
		var idx  = P("idx",    i);
		var tr   = P("tr",     LuaType.Named("Trace"));
		var exit = P("exitno", i);
		var lua = new ObjectType([
			.. new[] { "linedefined", "lastlinedefined", "stackslots", "params", "bytecodes", "gcconsts", "nconsts", "upvalues", "currentline", }.Select(k => new ObjectField(k, i)),
			new("isvararg", LuaType.Boolean), new("children", LuaType.Boolean), new("source", s), new("loc", s), new("proto", new ArrayType(LuaType.Named("Proto"))),
		]);
		var native = new ObjectType([new("ffid", ni), new("addr", i), new("upvalues", i),]);
		var trace  = new ObjectType([new("nins", i), new("nk", i), new("link", i), new("nexit", i), new("linktype", s),]);
		return Fields(Dict(
			("funcinfo", Fn([func, P("pc", i, true),], [LuaType.UnionOf(native, lua),])),
			("funcbc", Fn([func, P("pc",   i),],       [ni, ni,])),
			("funck", Fn([func, idx,],                 [any,])), ("funcuvname", Fn([func, idx,], [ns,])),
			("traceinfo", Fn([tr,],                    [new NullableType(trace),])),
			("traceir", Fn([tr, P("ref", i),],         [ni, ni, ni, ni, ni,])),
			("tracek", Fn([tr, idx,],                  [any, ni, ni,])),
			("tracesnap", Fn([tr, P("sn", i),],        [new NullableType(new ArrayType(i)),])),
			("tracemc", Fn([tr,],                      [ns, ni, ni,])),
			("traceexitstub", new FunctionType([tr, exit,], [ni,]) { Overloads = [Fn([exit,], [i,]),], }),
			("ircalladdr", Fn([idx,], [ni,]))));
	}
}
