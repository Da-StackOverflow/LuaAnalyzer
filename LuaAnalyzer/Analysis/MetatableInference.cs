using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private readonly HashSet<int> _activeMetatables = [];

    private static FunctionType BindMetacall(FunctionType fn)
    {
        // Lua supplies the callable table before the caller's explicit arguments.
        var skip = fn.Params.Count > 0 && !IsRest(fn.Params[0]) ? 1 : 0;
        return new FunctionType(fn.Params.Skip(skip).ToArray(), fn.Returns, fn.Async)
        {
            TypeParameters = fn.TypeParameters, ConstParameters = fn.ConstParameters, GenericDefaults = fn.GenericDefaults,
            NoDiscardMessage = fn.NoDiscardMessage, Overloads = fn.Overloads.Select(BindMetacall).ToArray()
        };
    }

    private LuaType InferMetatable(SyntaxNode call, Scope scope)
    {
        if (call.FirstChild(CallArgList) is not { } list) return LuaType.Any;
        var args = Operands(list).ToArray();
        if (args.Length != 2) return LuaType.Any;
        if (!_activeMetatables.Add(call.Start)) return LuaType.Table;
        try
        {
            var fields = new Dictionary<string, ObjectField>();
            LuaType Shape(SyntaxNode expr)
            {
                if (expr.SyntaxKind == NameExpr && LocalExport(expr, call.Start) is { } local) return local;
                if (expr.SyntaxKind is not (TableObjectExpr or TableEmptyExpr)) return UnwrapModule(InferExpr(expr, scope));
                var entries = new Dictionary<string,ObjectField>();
                foreach (var field in expr.ChildrenOfKind(TableFieldAssign))
                {
                    if (KeyToken(field) is not { } token || Operands(field).LastOrDefault() is not { } value) continue;
                    var key = SemanticModel.UnquoteLuaString(token.Text);
                    entries[key] = new(key, InferExpr(value, scope));
                }
                return new ObjectType(entries.Values.ToArray());
            }
            void Merge(LuaType type)
            {
                if (type is ObjectType obj)
                    foreach (var f in obj.Fields)
                        if (f.Name != null) fields.TryAdd(f.Name, f);
                if (type is NamedType or GenericType)
                    foreach (var f in ClassMembers.Resolve(type, n => _classByName.GetValueOrDefault(n) ?? _globals?.FindClass(n), FindTypeAlias))
                        fields.TryAdd(f.Name, new(f.Name, f.Type));
            }
            var instance = Shape(args[0]);
            if (IsGlobalTableArgument(args[0]) && instance is ObjectType) instance=LuaType.Table;
            if (instance is ObjectType { OwnKeys: { } keys } previous)
                instance = new ObjectType(previous.Fields.Where(f => f.Name != null && keys.Contains(f.Name)).ToArray());
            Merge(instance);
            var meta = args[1];
            var symbol = meta.SyntaxKind == NameExpr ? VisibleDeclaration(meta) : null;
            var table = symbol == null ? meta : Initializer(symbol);
            var index = table?.ChildrenOfKind(TableFieldAssign)
                .LastOrDefault(f => KeyToken(f) is { } k && SemanticModel.UnquoteLuaString(k.Text) == "__index");
            var prototype = index == null ? null : Operands(index).LastOrDefault();
            if (symbol != null)
                foreach (var write in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == IndexExpr && n.Start < call.Start && IsFieldWrite(n)))
                {
                    if (ExportKey(write)?.Text != "__index" || Operands(write).FirstOrDefault() is not { SyntaxKind: NameExpr } receiver || VisibleDeclaration(receiver) != symbol) continue;
                    var slot = Operands(write.Parent).TakeWhile(n => n.Start < write.Start).Count();
                    prototype = CollectAssignValues(write.Parent).ElementAtOrDefault(slot);
                }
            var metaShape = Shape(meta) as ObjectType;
            var invoke = metaShape?.Fields.FirstOrDefault(f => f.Name == "__call")?.ValueType as FunctionType;
            if (invoke != null && invoke.DeclaredReturns.Any(t=>t is NamedType { Name:"self" }))
            {
                var receiver = instance is ObjectType { Fields.Count:0 } ? LuaType.Table : instance;
                invoke = (FunctionType)ClassMembers.Replace(invoke,new Dictionary<string,LuaType> { ["self"] = receiver });
            }
            var setter = metaShape?.Fields.FirstOrDefault(f => f.Name == "__newindex")?.ValueType as FunctionType;
            var ownKeys = fields.Keys.ToHashSet(StringComparer.Ordinal);
            var lookup = prototype == null ? null : Shape(prototype);
            lookup ??= metaShape?.Fields.FirstOrDefault(f => f.Name == "__index")?.ValueType;
            Merge(lookup);
            var members = fields.Values.ToList();
            if (lookup is FunctionType fn)
            {
                var keyType = fn.Params.ElementAtOrDefault(1)?.Type ?? LuaType.Any;
                var result = fn.Returns.Count == 0 ? null : FunctionType.SlotAt(fn.Returns, 0);
                if (result == null && prototype?.SyntaxKind == ClosureExpr && prototype.FirstChild(Block) is { } body)
                {
                    var values = OwnReturns(body).Select(r => Operands(r).FirstOrDefault()).ToArray();
                    if (body.ChildNodes().Any(n => n.SyntaxKind == ReturnStat) && values.All(v => v?.SyntaxKind == LiteralExpr))
                        result = LuaType.UnionOf(values.Select(v => InferExpr(v, scope)).ToArray());
                }
                members.Add(new ObjectField(null, result ?? LuaType.Unknown, keyType: keyType));
            }
            else if (lookup is ObjectType inherited) members.AddRange(inherited.Fields.Where(f => f.Name == null));
            var metaType = (LuaType)metaShape ?? InferExpr(meta, scope);
            if (metaShape == null && !metaType.Equals(LuaType.Nil) && members.Count == 0) return instance;
            return new ObjectType(members) { Metatable = metaType, CallSignature = invoke == null ? null : BindMetacall(invoke),
                PrototypeClass = prototype == null ? null : ReceiverClassName(prototype),
                NewIndex = setter, OwnKeys = ownKeys, PrototypeFields = (lookup as ObjectType)?.Fields ?? [] };
        }
        finally { _activeMetatables.Remove(call.Start); }
    }
}
