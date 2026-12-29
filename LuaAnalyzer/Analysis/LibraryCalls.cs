using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Analysis;

public static partial class StdLib
{
    private static FunctionType LegacyEach()
    {
        var result = new NullableType(new NamedType("T"));
        var callback = Fn([P("key",LuaType.String),P("value",LuaType.Any)],[result]);
        return new([P("list",LuaType.Any),P("callback",callback)],[result])
            { TypeParameters = new Dictionary<string,LuaType> { ["T"] = LuaType.Any } };
    }

    private static FunctionType Extremum() => new([P("x",LuaType.Number),P("...",LuaType.Number,vararg:true)],[LuaType.Number])
    {
        Overloads = [Fn([P("x",LuaType.Integer),P("...",LuaType.Integer,vararg:true)],[LuaType.Integer])]
    };

    private static readonly Lazy<HashSet<LuaType>> Intrinsics = new(() =>
        Globals.Values.Concat(Libraries.Values.SelectMany(l=>l.Values)).OfType<FunctionType>()
            .Cast<LuaType>().ToHashSet<LuaType>(ReferenceEqualityComparer.Instance));
    internal static bool IsStandardSignature(LuaType type) => type is FunctionType && Intrinsics.Value.Contains(type);
}

public sealed partial class SemanticBuilder
{
    private LuaType ResolveFfiInstance(SyntaxNode first,SyntaxNode args,int position,Scope scope,bool allowTemplate)
    {
        if (FfiSpec(first) is not string spec)
        {
            var input=InferExpr(first,scope);
            return input switch
            {
                CConstructor constructor => constructor.Instance,
                CRecord or CSequence or FunctionType { IsCFunctionPointer:true } => input,
                _ => null
            };
        }
        if (!allowTemplate || !spec.Contains('$')) return DeclarationsAt(position).Resolve(spec);
        if (Operands(args).ToArray() is not [_,var parameter] || InferExpr(parameter,scope) is not CConstructor ctor) return null;
        var match=System.Text.RegularExpressions.Regex.Match(spec,@"^\s*(?:const\s+)?\$\s*((?:\*\s*)*(?:\[\s*(?:\d*|\?)\s*\]\s*)*)$",System.Text.RegularExpressions.RegexOptions.NonBacktracking);
        if (!match.Success) return null;
        var result=ctor.Instance;
        foreach (var c in match.Groups[1].Value) if (c is '*' or '[') result=new CSequence(result,c=='*');
        return result;
    }

    private FunctionType SpecialLibraryCall(FunctionType fn,SyntaxNode call,Scope scope)
    {
        var version = _emmyrc.RuntimeVersion;
        bool Global(string name) => ReferenceEquals(fn,StdLib.FindGlobal(name,version));
        bool Member(string library,string name) => ReferenceEquals(fn,StdLib.Libraries[library][name]);
        FunctionType Result(params LuaType[] row) => new(fn.Params,row) { NoDiscardMessage = fn.NoDiscardMessage };
        if (ReferenceEquals(fn,StdLib.FfiMember("gc")))
        {
            if (call.FirstChild(LuaSyntaxKind.CallArgList) is { } list && Operands(list).FirstOrDefault() is { } arg &&
                InferExpr(arg,scope) is LuaType data && data is CRecord or CSequence or FunctionType { IsCFunctionPointer:true })
                return Result(data);
            return null;
        }
        if (!StdLib.IsStandardSignature(fn)) return null;
        // Ordinary expression inference widens constructors to table. Only materialize
        // their fields for contracts whose result depends on the argument shape.
        LuaType ArgumentShape(SyntaxNode site, LuaType inferred = null)
        {
            while (site?.SyntaxKind == LuaSyntaxKind.ParenExpr) site = Operands(site).FirstOrDefault();
            if (site == null) return inferred ?? LuaType.Unknown;
            if (site.SyntaxKind == LuaSyntaxKind.TableEmptyExpr) return new ObjectType([]);
            if (site.SyntaxKind is LuaSyntaxKind.TableArrayExpr or LuaSyntaxKind.TableObjectExpr)
                return InitializeTable(site,new State(),new State());
            return inferred ?? UnwrapModule(InferExpr(site,scope));
        }
        if (Global("rawget") && call.FirstChild(LuaSyntaxKind.CallArgList) is { } getArgs &&
            Operands(getArgs).ToArray() is [var source,var indexNode] && LiteralKey(indexNode) is { } fieldKey &&
            ArgumentShape(source) is ObjectType obj)
        {
            if (fieldKey is string name && obj.OwnKeys != null && !obj.OwnKeys.Contains(name)) return Result(LuaType.Nil);
            return Result(obj.Fields.LastOrDefault(f=>Equals(FieldKey(f),fieldKey))?.ValueType ?? LuaType.Nil);
        }
        if (ReferenceEquals(fn,StdLib.FindMember("table","unpack",_emmyrc.RuntimeVersion)) &&
            call.FirstChild(LuaSyntaxKind.CallArgList) is {} unpackArgs && Operands(unpackArgs).FirstOrDefault() is {} sequence &&
            InferExpr(sequence,scope) is ArrayType array)
            return Result(new VariadicType(MayBeNil(array.Element)?array.Element:new NullableType(array.Element)));
        if (ReferenceEquals(fn,StdLib.FindMember("math","abs",_emmyrc.RuntimeVersion)) &&
            call.FirstChild(LuaSyntaxKind.CallArgList) is {} absArgs && Operands(absArgs).FirstOrDefault() is {} operand &&
            InferExpr(operand,scope).Equals(LuaType.Integer)) return Result(LuaType.Integer);
        if (Global("assert"))
        {
            var values=ArgumentSlots(call,scope,out _,retainTail:true).Select(x=>x.Type).ToArray();
            if (values.Length==0) return null;
            values[0]=IteratedValue(values[0]);
            return Result(values);
        }
        if (Global("require"))
            return Result(InferRequire(call));
        if (Global("tonumber") && ArgumentSlots(call,scope,out var variadic).Length==2 && !variadic)
            return new(fn.Overloads[0].Params,fn.Overloads[0].Returns) { NoDiscardMessage=fn.NoDiscardMessage };
        bool next=Global("next"), pairs=Global("pairs"), sequential=Global("ipairs");
        if (next || pairs || sequential)
        {
            if (call.FirstChild(LuaSyntaxKind.CallArgList) is not { } args || Operands(args).FirstOrDefault() is not { } src) return null;
            var table = ArgumentShape(src);
            if (table is not (ArrayType or ObjectType or GenericType)) return null;
            if (pairs && table is ObjectType { Metatable:ObjectType mt } &&
                mt.Fields.FirstOrDefault(f=>f.Name=="__pairs")?.ValueType is FunctionType factory)
                return Result(BindSlots(factory,[new(src,table)],false).Returns.ToArray());
            var row = TableIteration(table,sequential);
            if (next)
            {
                // Declare K?, V? while keeping key/value correlation for flow narrowing.
                static LuaType OptionalSlot(LuaType t) => t is NullableType || TypeCheck.IsAssignable(t,LuaType.Nil)
                    ? t : new NullableType(t);
                return new(fn.Params,[OptionalSlot(row[0]),OptionalSlot(row[1])])
                    { ReturnRows = [row,[LuaType.Nil,LuaType.Nil]] };
            }
            var step = new FunctionType([new("tbl",LuaType.Any,false,false),new("index",LuaType.Any,true,false)],row);
            return sequential ? Result(step) : Result(step,table,LuaType.Nil);
        }
        if (Member("debug","traceback") && version>=LuaLanguageLevel.Lua52)
        {
            var slots=ArgumentSlots(call,scope,out _);
            int index=slots.Length>0 && slots[0].Type.Equals(LuaType.Thread) ? 1 : 0;
            if (index>=slots.Length) return null;
            var message=ArgumentShape(slots[index].Site,slots[index].Type);
            if (message.Equals(LuaType.Nil) || message.Equals(LuaType.String)) return null;
            var parameters=index==0 ? fn.Params : fn.Overloads[0].Params;
            return new FunctionType(parameters.Select((p,i)=>i==index ? new FunctionParam("message",LuaType.Any,true,false) : p).ToArray(),[message]);
        }
        if (Member("math","min") || Member("math","max"))
        {
            var slots=ArgumentSlots(call,scope,out var open);
            if (!open && slots.Length>0 && slots.All(s=>s.Type.Equals(LuaType.Integer) || s.Type is LiteralType { Value:long }))
                return fn.Overloads[0];
        }
        if (Global("collectgarbage") && call.FirstChild(LuaSyntaxKind.CallArgList) is { } options &&
            Operands(options).ToArray() is [var option,_,_] && LiteralKey(option) is "param")
            return new([new("opt",LuaType.String,false,false),new("param",LuaType.String,false,false),new("value",LuaType.Integer,false,false)],[LuaType.Integer]);
        return null;
    }
}
