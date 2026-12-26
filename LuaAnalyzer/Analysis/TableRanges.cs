using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private readonly Dictionary<SourceRange, (LuaType Type, int? Child)[]> _unpacked = [];
    private readonly Dictionary<ObjectField, long> _packCounts = [];

    private void Pack(SyntaxNode call, State state)
    {
        var slots = ArgumentSlots(call, _root.InnermostAt(call.Start), out var open);
        if (open) return;
        var allocation = Allocation(call.Start);
        var count = new ObjectField("n", LuaType.Integer);
        _packCounts[count] = slots.Length;
        var fields = new List<ObjectField> { count };
        long index = 0;
        var offsets = new Dictionary<SourceRange,int>();
        foreach (var slot in slots)
        {
            ++index;
            LuaType type;
            if (slot.Site.SyntaxKind == CallExpr)
            {
                type = slot.Type;
                int? child = null;
                var range = slot.Site.Range;
                var offset = offsets.GetValueOrDefault(range);
                offsets[range] = offset + 1;
                if (_returnedFunctions.TryGetValue(range, out var functions) && functions.TryGetValue(offset, out var fn))
                    state.Methods[(allocation,index)] = fn;
                else state.Methods.Remove((allocation,index));
                if (_unpacked.TryGetValue(range, out var values)) child = values.ElementAtOrDefault(offset).Child;
                else if (_sequenceResults.TryGetValue(slot.Site.Range, out var result)) (type, child) = result;
                if (child is int id && !Reaches(state, id, allocation)) state.Children[(allocation, index)] = id;
                else state.Children.Remove((allocation, index));
            }
            else type = TableValue(slot.Site, state, state, allocation, index);
            if (!type.Equals(LuaType.Nil)) fields.Add(ExactField(index, type));
        }
        _sequenceResults[call.Range] = (new ObjectType(fields), allocation);
    }

    private long? Bound(SyntaxNode arg, State state)
    {
        if (LiteralKey(arg) is long n) return n;
        if (arg.SyntaxKind == IndexExpr && IndexKey(arg) is "n" && TableIdentity(Operands(arg).FirstOrDefault(), state) is int id &&
            Shape(state, id) is ObjectType obj && obj.Fields.FirstOrDefault(f => f.Name == "n") is { } field &&
            _packCounts.TryGetValue(field, out var count)) return count;
        return null;
    }

    private static ObjectType PlainSequence(LuaType value) => value.Equals(LuaType.Table) ? new ObjectType([]) :
        value is ObjectType { Metatable: null } obj && obj.Fields.All(f => FieldKey(f) != null) ? obj : null;

    private void Unpack(SyntaxNode call, SyntaxNode[] args, State state)
    {
        if (args.Length is < 1 or > 3) return;
        var id = TableIdentity(args[0], state);
        var value = id is int table ? Shape(state, table) : args[0].SyntaxKind is TableArrayExpr or TableObjectExpr or TableEmptyExpr
            ? InitializeTable(args[0], state, state) : _sequenceResults.GetValueOrDefault(args[0].Range).Type;
        if (value == null || PlainSequence(value) is not { } obj) return;
        var slots = obj.Fields.Where(f => FieldKey(f) is long).ToDictionary(f => (long)FieldKey(f));
        long length = slots.Keys.Count(k => k > 0);
        if (args.Length < 3 && slots.Any(p => p.Key > length || p.Value.Optional || p.Value.ValueType.Equals(LuaType.Nil))) return;
        if ((args.Length >= 2 ? Bound(args[1], state) : 1L) is not long start ||
            (args.Length == 3 ? Bound(args[2], state) : length) is not long end) return;
        // Do not allocate an arbitrary number of slots from a source literal.
        var size = Math.Max(0m, (decimal)end - start + 1);
        if (size > 4096) return;
        var results = new (LuaType Type, int? Child)[(int)size];
        for (int i = 0; i < results.Length; ++i)
        {
            var key = start + i;
            if (state.Methods.TryGetValue((id ?? Allocation(args[0].Start), key), out var fn))
            {
                if (!_returnedFunctions.TryGetValue(call.Range, out var functions)) _returnedFunctions[call.Range] = functions = [];
                functions[i] = fn;
            }
            results[i] = (slots.GetValueOrDefault(key)?.ValueType ?? LuaType.Nil,
                state.Children.TryGetValue((id ?? Allocation(args[0].Start), key), out var child) ? child : null);
        }
        _unpacked[call.Range] = results;
        _sequenceResults[call.Range] = results.Length == 0 ? (LuaType.Nil, null) : results[0];
    }

    private void BindUnpacked(SyntaxNode stmt, State state)
    {
        var rhs = CollectAssignValues(stmt);
        if (rhs.Count == 0 || !_unpacked.TryGetValue(rhs[^1].Range, out var values)) return;
        var local = stmt.SyntaxKind == LocalStat;
        if (local && TypeFromDocs(stmt) != null) return;
        var targets = local ? stmt.ChildrenOfKind(LocalName) : Operands(stmt).TakeWhile(n => n.Start < stmt.FirstToken(LuaTokenKind.TkAssign)?.Start);
        int i = 0;
        foreach (var target in targets.Skip(rhs.Count - 1))
        {
            var (type, child) = i < values.Length ? values[i] : (LuaType.Nil, (int?)null);
            ++i;
            var symbol = local ? _root.InnermostAt(target.Start).Symbols.FirstOrDefault(s => s.Range.Start == target.Start)
                : target.SyntaxKind == NameExpr ? VisibleDeclaration(target) : null;
            if (symbol == null) continue;
            if (_returnedFunctions.TryGetValue(rhs[^1].Range, out var targetsBySlot) && targetsBySlot.TryGetValue(i - 1, out var fn))
                state.Functions[symbol] = fn;
            else state.Functions.Remove(symbol);
            if (local && _context == 0) symbol.Type = type;
            state[symbol] = type;
            state.Tables.Remove(symbol);
            BindChoice(state,symbol,state,rhs[^1],i-1);
            if (child is int id) state.Tables[symbol] = id;
        }
    }

    private void Move(SyntaxNode call, SyntaxNode[] args, State state)
    {
        if (args.Length is not (4 or 5) || TableIdentity(args[0], state) is not int src ||
            TableIdentity(args.Length == 5 ? args[4] : args[0], state) is not int dst ||
            Bound(args[1], state) is not long first || Bound(args[2], state) is not long last || Bound(args[3], state) is not long target ||
            PlainSequence(Shape(state, src)) is not { } source || PlainSequence(Shape(state, dst)) is not { } result) return;
        var span = (decimal)last - first;
        if (span >= 4096 || span + target > long.MaxValue) return;
        var snapshot = new State(state);
        var fields = source.Fields.Where(f => FieldKey(f) is long).ToDictionary(f => (long)FieldKey(f));
        for (long i = 0; i <= span; ++i)
        {
            var key = target + i;
            var type = fields.GetValueOrDefault(first + i)?.ValueType ?? LuaType.Nil;
            if (snapshot.Methods.TryGetValue((src,first+i),out var fn)) state.Methods[(dst,key)] = fn;
            else state.Methods.Remove((dst,key));
            state.Children.Remove((dst, key));
            if (snapshot.Children.TryGetValue((src, first + i), out var child))
            {
                if (Reaches(state, child, dst)) type = LuaType.Table;
                else state.Children[(dst, key)] = child;
            }
            result = WriteField(result, key, type);
        }
        SetShape(state, dst, result);
        _sequenceResults[call.Range] = (result, dst);
    }
}
