namespace LuaAnalyzer.Analysis;

public static partial class StdLib
{
	private static readonly LuaType BufferData = LuaType.UnionOf(LuaType.String, LuaType.Number, LuaType.Table);
	private static readonly LuaType BufferType = new NamedType("string.buffer");

	private static readonly ObjectType BufferModule = Fields(Dict(
		("new", Fn([P("size",   LuaType.Integer, true), P("options", LuaType.Table, true),], [BufferType,])),
		("encode", Fn([P("obj", BufferData),],                                               [LuaType.String,])),
		("decode", Fn([P("str", LuaType.String),],                                           [new NullableType(BufferData),]))));

	private static readonly IReadOnlyDictionary<string, LuaType> BufferMethods = BuildBufferMethods();

	private static IReadOnlyDictionary<string, LuaType> BuildBufferMethods()
	{
		var self    = P("self", BufferType);
		var ptr     = LuaType.Named("ffi.cdata");
		var i       = LuaType.Integer;
		var len     = P("len", i);
		var rest    = P("...", BufferData, vararg: true);
		var putData = Fn([self, P("cdata", ptr), len,], [BufferType,]);
		return Dict(
			("put", Fn([self, P("data",    BufferData), rest,],     [BufferType,])),
			("putf", Fn([self, P("format", LuaType.String), rest,], [BufferType,])),
			("putcdata", putData),
			("set", new FunctionType([self, P("str", BufferData),], [BufferType,]) { Overloads = [putData,], }),
			("reset", Fn([self,],                                                 [BufferType,])), ("free", Fn([self,],      [])),
			("reserve", Fn([self, P("size", i),],                                 [ptr, i,])),     ("ref", Fn([self,],       [ptr, i,])),
			("commit", Fn([self, P("used",  i),],                                 [BufferType,])), ("skip", Fn([self, len,], [BufferType,])),
			("get", Fn([self, P("...",      new NullableType(i), vararg: true),], [LuaType.String, new VariadicType(LuaType.String),])),
			("tostring", Fn([self,],                                              [LuaType.String,])), ("encode", Fn([self, P("obj", BufferData),], [BufferType,])),
			("decode", Fn([self,],                                                [new NullableType(BufferData),])));
	}

	internal static bool IsBufferGet(FunctionType fn)
	{
		return ReferenceEquals(fn, BufferMethods["get"]);
	}
}
