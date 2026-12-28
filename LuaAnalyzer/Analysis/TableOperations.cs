using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private readonly Dictionary<SourceRange, (LuaType Type, int? Child)> _sequenceResults = [];

    private void AnalyzeSequenceContract(string method, SyntaxNode[] args, State state)
    {
        if (args.Length == 0 || args.Length > (method == "sort" ? 2 : 4)) return;
        var source = args[0];
        var identity = TableIdentity(source,state);
        var type = identity is int table ? Shape(state,table) : source.SyntaxKind is TableArrayExpr or TableObjectExpr
            ? InitializeTable(source,new State(state),state) : InferExpr(source,_root.InnermostAt(source.Start));
        if (type is not ObjectType obj || obj.Metatable != null || obj.Fields.Any(f => f.Optional || FieldKey(f) == null)) return;
        var slots = obj.Fields.Where(f => FieldKey(f) is long).ToDictionary(f => (long)FieldKey(f));
        var count = slots.Keys.Count(k => k > 0);
        if (args.Length < 4 && slots.Keys.Any(k => k > count)) return;
        if (method == "concat")
        {
            if ((args.Length > 2 ? Bound(args[2],state) : 1L) is not long start ||
                (args.Length > 3 ? Bound(args[3],state) : count) is not long end || (decimal)end-start >= 4096) return;
            for (var i=start; i<=end; i++)
            {
                var value = slots.GetValueOrDefault(i)?.ValueType ?? LuaType.Nil;
                if (value is ObjectType or FunctionType or ArrayType || value.Equals(LuaType.Table) || value.Equals(LuaType.Nil) ||
                    value.Equals(LuaType.True) || value.Equals(LuaType.False) || value.Equals(LuaType.Boolean))
                {
                    ReportIssue("param-type-mismatch",source.Range,$"table.concat expects a string or number at index {i}, got {value.DisplayName}.");
                    break;
                }
                if (i == end) break;
            }
            return;
        }
        if (count < 2) return;
        var elements = slots.Where(p => p.Key > 0).Select(p => p.Value.ValueType).ToArray();
        var element = elements.All(t => t is ObjectType) ? JoinTableFields(elements) : LuaType.UnionOf(elements);
        if (args.Length == 2 && args[1].SyntaxKind == ClosureExpr)
            foreach (var p in _root.InnermostAt(args[1].Start).Symbols.Where(s => s.Kind == SymbolKind.Param).OrderBy(s => s.Range.Start).Take(2))
                if (p.Type.Equals(LuaType.Unknown)) _callbackTypes[p] = element;
        if (identity is not int id) return;
        // The comparator's ordering is unknown; no position retains a unique element identity.
        foreach (var k in slots.Keys.Where(k => k > 0))
        {
            state.Children.Remove((id,k));
            state.Methods.Remove((id,k));
            obj = WriteField(obj,k,element);
        }
        SetShape(state,id,obj);
    }

    private void ApplySequenceCall(SyntaxNode call, State state)
    {
        _evaluatedRows.Remove((_context, call.Range));
        _returnedChoices.Remove((_context, call.Range));
        _returnedFunctions.Remove(call.Range);
        _sequenceResults.Remove(call.Range);
        _unpacked.Remove(call.Range);
        if (call.FirstChild(CallArgList) is { } nested)
            foreach (var arg in Operands(nested))
            {
                if (arg.SyntaxKind == CallExpr) ApplyCallEffects(arg, state);
                else if (arg.SyntaxKind == ParenExpr) EvaluateOperators(arg, state);
            }
        if (StdLib.IsLibrary("jit", _emmyrc.RuntimeVersion) && Operands(call).FirstOrDefault() is { SyntaxKind: NameExpr } callee &&
            call.FirstChild(CallArgList) is { } parameters && VisibleDeclaration(callee) is { } binding)
        {
            var target = state.GetValueOrDefault(binding, binding.Type);
            if (ReferenceEquals(target, StdLib.TableNew))
            {
                CheckCallArgs(call, StdLib.TableNew, _root.InnermostAt(call.Start));
                _sequenceResults[call.Range] = (new ObjectType([]), Allocation(call.Start));
                return;
            }
            if (ReferenceEquals(target, StdLib.TableClear) && Operands(parameters).ToArray() is [var tab] &&
                TableIdentity(tab, state) is int idToClear && Shape(state, idToClear) is ObjectType shape && shape.Metatable == null)
            {
                foreach (var slot in state.Children.Keys.Where(k => k.Parent == idToClear).ToArray()) state.Children.Remove(slot);
                foreach (var slot in state.Methods.Keys.Where(k => k.Parent == idToClear).ToArray()) state.Methods.Remove(slot);
                SetShape(state, idToClear, new ObjectType([]));
                return;
            }
        }
        if (Operands(call).FirstOrDefault() is { SyntaxKind: NameExpr } raw && raw.NameText() == "rawset" &&
            VisibleDeclaration(raw) == null && call.FirstChild(CallArgList) is { } rawList &&
            Operands(rawList).ToArray() is [var receiver,var key,var value] && ChoiceWrite(receiver,key,value,state,state) &&
            TableIdentity(receiver,state) is int rawId)
        {
            _sequenceResults[call.Range] = (Shape(state,rawId),rawId);
            return;
        }
        if (Operands(call).FirstOrDefault() is not { SyntaxKind: IndexExpr } member ||
            member.FirstToken(LuaTokenKind.TkColon) != null ||
            Operands(member).FirstOrDefault() is not { SyntaxKind: NameExpr } library ||
            library.NameText() != "table" || VisibleDeclaration(library) != null ||
            call.FirstChild(CallArgList) is not { } list) return;
        var method = IndexKey(member);
        if (method is not string operation || !StdLib.Available("table",operation,_emmyrc.RuntimeVersion)) return;
        var args = Operands(list).ToArray();
        if (method is "concat" or "sort" && StdLib.FindMember("table", (string)method) is FunctionType signature)
        {
            AnalyzeSequenceContract((string)method, args, state);
            if (signature.Returns.Count == 1)
            {
                CheckCallArgs(call,signature,_root.InnermostAt(call.Start));
                _sequenceResults[call.Range] = (FunctionType.SlotAt(signature.Returns, 0),null);
            }
            return;
        }
        if (method is "pack") { Pack(call, state); return; }
        if (method is "unpack") { Unpack(call, args, state); return; }
        if (method is "move") { Move(call, args, state); return; }
        if (method is not ("insert" or "remove")) return;
        var insert = Equals(method, "insert");
        var required = insert ? 2 : 1;
        if (args.Length < required || args.Length > required + 1 || TableIdentity(args[0], state) is not int id) return;
        var current = Shape(state, id);
        if (current is not ObjectType && !current.Equals(LuaType.Table)) return;
        var obj = current as ObjectType ?? new ObjectType([]);
        if (obj.Metatable != null || obj.Fields.Any(f => FieldKey(f) == null)) return;
        var slots = obj.Fields.Where(f => FieldKey(f) is long n && n > 0).ToDictionary(f => (long)FieldKey(f));
        // A sparse or path-dependent sequence has no single known Lua length.
        if (slots.Any(p => p.Key > slots.Count || p.Value.Optional || p.Value.ValueType.Equals(LuaType.Nil))) return;
        long end = slots.Count;
        var position = args.Length == required ? end + (insert ? 1 : 0) : LiteralKey(args[1]) as long?;
        if (position is not long pos) return;
        if (!insert && end == 0 && pos is 0 or 1)
        {
            _sequenceResults[call.Range] = (LuaType.Nil, null);
            return;
        }
        if (pos < 1 || pos > end + (insert ? 1 : 0)) return;
        var input = new State(state);
        void Shift(long from, long to)
        {
            obj = WriteField(obj, to, slots[from].ValueType);
            if (input.Children.TryGetValue((id, from), out var child)) state.Children[(id, to)] = child;
            else state.Children.Remove((id, to));
            if (input.Methods.TryGetValue((id,from),out var fn)) state.Methods[(id,to)] = fn;
            else state.Methods.Remove((id,to));
        }
        if (insert)
        {
            for (var i = end; i >= pos; --i) Shift(i, i + 1);
            obj = WriteField(obj, pos, TableValue(args[^1], state, input, id, pos));
        }
        else
        {
            _sequenceResults[call.Range] = (slots[pos].ValueType, input.Children.TryGetValue((id, pos), out var child) ? child : null);
            for (var i = pos; i < end; ++i) Shift(i + 1, i);
            if (input.Methods.TryGetValue((id,pos),out var removed))
                _returnedFunctions[call.Range] = new() { [0] = removed };
            state.Methods.Remove((id,end));
            state.Children.Remove((id, end));
            obj = WriteField(obj, end, LuaType.Nil);
        }
        SetShape(state, id, obj);
    }
}
