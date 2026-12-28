using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private enum MetaHook { Read, Write }
    private int _hookDepth;

    private void ReadHook(SyntaxNode node, State state)
    {
        if (Operands(node).FirstOrDefault() is not { SyntaxKind: NameExpr } source ||
            TableIdentity(source,state) is not int table || !state.Methods.TryGetValue((table,MetaHook.Read),out var fn) ||
            Shape(state,table) is not ObjectType shape) return;
        IEnumerable<object> keys = IndexKey(node) is { } fixedKey ? [fixedKey] :
            KnownKey(Operands(node).Skip(1).FirstOrDefault()) is KeyChoices options ? options.Keys : [];
        var fields = shape.Fields.ToList();
        bool changed = false;
        foreach (var key in keys)
        {
            if (GetterResult(fn,state,table,shape,key,node.Start) is not { } result) continue;
            fields.RemoveAll(f => Equals(FieldKey(f),key));
            fields.Add(ExactField(key,result));
            changed = true;
        }
        if (changed) _flowReads[source.Start] = new ObjectType(fields) { OwnKeys = shape.OwnKeys, Metatable = shape.Metatable,
            NewIndex = shape.NewIndex, CallSignature = shape.CallSignature, PrototypeFields = shape.PrototypeFields, IndexesSelf = shape.IndexesSelf };
    }

    private LuaType GetterResult(ClosureTarget fn, State state, int table, ObjectType shape, object key, int siteStart)
    {
        if ((key is string name ? shape.OwnKeys?.Contains(name) == true : shape.Fields.Any(f => Equals(FieldKey(f),key))) ||
            fn.Signature?.Returns.Count > 0 || fn.Node.FirstChild(Block) is not { } body || _remainingCalls <= 0 ||
            _activeClosures.Count >= 24 || !_activeClosures.Add(fn.Node.Start)) return null;
        var saved = (_context, _flowPoint, _flowReads, _keyReads);
        _hookDepth++;
        try
        {
            _remainingCalls--;
            var frame = new State(state);
            var args = _root.InnermostAt(fn.Node.Start).Symbols.Where(s => s.Kind == SymbolKind.Param).OrderBy(s => s.Range.Start).ToArray();
            if (args.Length > 0) { frame[args[0]] = shape; frame.Tables[args[0]] = table; }
            if (args.Length > 1) { frame[args[1]] = ExactKeyType(key); frame.KnownConstants[args[1]] = key; }
            var site = (_context, _flowPoint, siteStart);
            if (!_calls.TryGetValue(site,out _context)) _calls[site] = _context = _calls.Count + 1;
            _flowReads = [];
            _keyReads = [];
            var exits = new Dictionary<Point,LuaType>();
            AnalyzeBlock(body,frame,true,(p,edge) => exits[p] = CaptureReturns(p.Statement,edge,fn.Node,[]).FirstOrDefault().Type ?? LuaType.Nil);
            if (exits.Count == 0 || exits.Values.Any(t => t.Equals(LuaType.Unknown))) return null;
            return LuaType.UnionOf(exits.Values.ToArray());
        }
        finally
        {
            _hookDepth--;
            (_context, _flowPoint, _flowReads, _keyReads) = saved;
            _activeClosures.Remove(fn.Node.Start);
        }
    }

    private void InvokeSetter(ClosureTarget fn, int table, object key, SyntaxNode value, State caller, State input, LuaType computed = null, int? computedChild = null)
    {
        if (_remainingCalls <= 0 || _activeClosures.Count >= 24 || fn.Node.FirstChild(Block) is not { } body ||
            !_activeClosures.Add(fn.Node.Start)) return;
        var saved = (_context, _flowPoint, _flowReads, _keyReads);
        try
        {
            _remainingCalls--;
            var frame = new State(caller);
            var parameters = _root.InnermostAt(fn.Node.Start).Symbols.Where(s => s.Kind == SymbolKind.Param).OrderBy(s => s.Range.Start);
            int index = 0;
            foreach (var p in parameters)
            {
                switch (index++)
                {
                    case 0: frame[p] = Shape(caller,table); frame.Tables[p] = table; break;
                    case 1: frame[p] = ExactKeyType(key); frame.KnownConstants[p] = key; break;
                    case 2:
                        if (computed != null)
                        {
                            TrackTable(frame,p,null,input);
                            frame[p] = computed;
                            if (computedChild is int childId) frame.Tables[p] = childId;
                            break;
                        }
                        frame[p] = InferExpr(value, _root.InnermostAt(value.Start));
                        TrackTable(frame,p,value,input);
                        if (value.SyntaxKind is TableObjectExpr or TableArrayExpr) frame[p] = InitializeTable(value,frame,input);
                        break;
                    default: frame[p] = LuaType.Nil; break;
                }
            }
            var site = (_context, _flowPoint, value.Start);
            if (!_calls.TryGetValue(site, out _context)) _calls[site] = _context = _calls.Count + 1;
            _flowReads = [];
            _keyReads = [];
            var output = AnalyzeBlock(body,frame,true);
            if (output == null) return;
            foreach (var symbol in caller.Tables.Keys.ToArray())
                if (output.TryGetValue(symbol,out var changed)) caller[symbol] = changed;
            caller.Children.Clear();
            foreach (var pair in output.Children) caller.Children[pair.Key] = pair.Value;
            caller.Methods.Clear();
            foreach (var pair in output.Methods) caller.Methods[pair.Key] = pair.Value;
        }
        finally
        {
            (_context, _flowPoint, _flowReads, _keyReads) = saved;
            _activeClosures.Remove(fn.Node.Start);
        }
    }

    private void LinkMeta(SyntaxNode call, int table, State state)
    {
        if (call.FirstChild(CallArgList) is not { } list || Operands(list).ToArray() is not [_, var meta] ||
            call.FirstChild(NameExpr) is not { } name || VisibleDeclaration(name) != null) return;
        state.Links.Remove((table,"metatable"));
        if (TableIdentity(meta,state) is int identity) state.Links[(table,"metatable")] = identity;
        foreach (var op in OperatorHooks.Values.Concat(UnaryHooks.Values).Append("__call"))
        {
            var slot = (table,(object)("operator",op));
            state.Methods.Remove(slot);
            if (meta.SyntaxKind != TableObjectExpr) continue;
            var entry = meta.ChildrenOfKind(TableFieldAssign).LastOrDefault(f => KeyToken(f) is { } token && SemanticModel.UnquoteLuaString(token.Text) == op);
            if (entry != null && FunctionValue(Operands(entry).LastOrDefault(),state) is { } method) state.Methods[slot] = method;
        }
        foreach (var hook in new[] { "__newindex", "__index" })
        {
            state.Links.Remove((table, hook));
            var slot = (table, (object)(hook == "__newindex" ? MetaHook.Write : MetaHook.Read));
            state.Methods.Remove(slot);
            if (TableIdentity(meta, state) is int mt && state.Methods.TryGetValue((mt,hook), out var fn))
                state.Methods[slot] = fn;
            else if (meta.SyntaxKind == TableObjectExpr && meta.ChildrenOfKind(TableFieldAssign)
                .LastOrDefault(f => KeyToken(f) is { } token && SemanticModel.UnquoteLuaString(token.Text) == hook) is { } entry &&
                FunctionValue(Operands(entry).LastOrDefault(), state) is { } handler)
                state.Methods[slot] = handler;
            if (TableIdentity(meta, state) is int id && state.Children.TryGetValue((id,hook), out var child))
                state.Links[(table,hook)] = child;
            else if (meta.SyntaxKind == TableObjectExpr && meta.ChildrenOfKind(TableFieldAssign)
                .LastOrDefault(f => KeyToken(f) is { } k && SemanticModel.UnquoteLuaString(k.Text) == hook) is { } field &&
                TableIdentity(Operands(field).LastOrDefault(), state) is int dest)
                state.Links[(table,hook)] = dest;
        }
    }

    private static void RefreshMeta(State state, int meta, object key)
    {
        if (key is not ("__index" or "__newindex")) return;
        var hook = (string)key;
        var kind = hook == "__index" ? MetaHook.Read : MetaHook.Write;
        foreach (var table in state.Links.Where(p => p.Key.Hook == "metatable" && p.Value == meta).Select(p => p.Key.Table).ToArray())
        {
            state.Methods.Remove((table,kind));
            state.Links.Remove((table,hook));
            if (state.Methods.TryGetValue((meta,key),out var handler)) state.Methods[(table,kind)] = handler;
            if (state.Children.TryGetValue((meta,key),out var child)) state.Links[(table,hook)] = child;
            if (Shape(state,table) is not ObjectType obj || obj.OwnKeys == null) continue;
            var fields = kind == MetaHook.Read ? obj.Fields.Where(f => f.Name != null && obj.OwnKeys.Contains(f.Name)).ToArray() : obj.Fields;
            SetShape(state,table,new ObjectType(fields) { OwnKeys = obj.OwnKeys, Metatable = Shape(state,meta),
                CallSignature = obj.CallSignature, IndexesSelf = obj.IndexesSelf,
                PrototypeFields = kind == MetaHook.Read ? [] : obj.PrototypeFields,
                NewIndex = kind == MetaHook.Write ? handler?.Signature : obj.NewIndex });
        }
    }

    private static LuaType LivePrototype(State state, int table, LuaType type)
    {
        if (type is not ObjectType { OwnKeys: not null } root) return type;
        var seen = new HashSet<int> { table };
        var fields = root.Fields.Where(f => f.Name == null || root.OwnKeys.Contains(f.Name)).ToList();
        var names = new HashSet<string>(root.OwnKeys);
        while (state.Links.TryGetValue((table,"__index"), out var next) && seen.Add(next))
        {
            if (Shape(state,next) is not ObjectType parent) return type;
            var chained = state.Links.ContainsKey((next,"__index"));
            foreach (var field in parent.Fields)
                if (field.Name != null && (!chained || parent.OwnKeys == null || parent.OwnKeys.Contains(field.Name)) && names.Add(field.Name))
                    fields.Add(field);
            table = next;
        }
        return new ObjectType(fields) { OwnKeys = root.OwnKeys, ClearedKeys = root.ClearedKeys, Metatable = root.Metatable,
            NewIndex = root.NewIndex, CallSignature = root.CallSignature, IndexesSelf = root.IndexesSelf,
            PrototypeFields = root.PrototypeFields };
    }

    private static int? WriteDestination(State state, int table, object key)
    {
        var visited = new HashSet<int>();
        while (state.Links.TryGetValue((table,"__newindex"), out var next))
        {
            if (!visited.Add(table)) return null;
            if (Shape(state,table) is ObjectType obj && (key is string name && obj.OwnKeys != null
                ? obj.OwnKeys.Contains(name) : obj.Fields.Any(f => Equals(FieldKey(f),key)))) break;
            table = next;
        }
        return table;
    }
}
