using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private sealed record ProtectedResult(Symbol Status, LuaType Success, LuaType Failure);

    private FunctionType ProtectedCallback(CallSlot[] slots, int prefix, bool open, bool report)
    {
        if (slots.Length < prefix || CallTarget(slots[0].Type,null) is not { } target) return null;
        var args = slots[prefix..];
        if (target.UnionBranches.Count == 0 && target.Overloads.Count == 0) return BindSlots(target,args,report);
        return SelectCallable(target,args,open,null,(candidate,commit,mismatch) =>
            BindSlots(candidate,args,commit && report,onMismatch:mismatch));
    }

    private void BindProtectedResults(SyntaxNode stmt, State state)
    {
        var rhs = CollectAssignValues(stmt);
        if (rhs.Count == 0 || rhs[^1].SyntaxKind != LuaSyntaxKind.CallExpr) return;
        var local = stmt.SyntaxKind == LuaSyntaxKind.LocalStat;
        if (local && TypeFromDocs(stmt) != null) return;
        var targets = local ? stmt.ChildrenOfKind(LuaSyntaxKind.LocalName) :
            Operands(stmt).TakeWhile(n => n.Start < stmt.FirstToken(LuaTokenKind.TkAssign)?.Start);
        var names = targets.Skip(rhs.Count - 1).Select(t => local ?
            _root.InnermostAt(t.Start).Symbols.FirstOrDefault(s => s.Range.Start == t.Start) :
            t.SyntaxKind == LuaSyntaxKind.NameExpr ? VisibleDeclaration(t) : null).ToArray();
        if (names.Length < 2) return;
        var call = rhs[^1];
        var scope = _root.InnermostAt(call.Start);
        if (Operands(call).FirstOrDefault() is not { } callee || InferExpr(callee,scope) is not FunctionType fn) return;
        if (fn.ReturnRows.Length > 0)
        {
            var signature = Instantiate(fn,call,scope);
            // Materialize only the requested slots; a decision belongs to one call, not its signature.
            var rows = signature.ReturnRows.Select(row => Enumerable.Range(0, names.Length)
                .Select(i => FunctionType.SlotAt(row, i)).ToArray()).ToArray();
            for (int i=0;i<names.Length;i++)
            {
                if (names[i] is not { } target || Array.LastIndexOf(names,target) != i) continue;
                state[target] = FunctionType.SlotAt(signature.Returns, i);
                if (rows.Length > 0) state.Rows[target] = new(call.Start,i,rows);
            }
            return;
        }
        if (names[0] == null || callee.SyntaxKind != LuaSyntaxKind.NameExpr) return;
        bool extended = ReferenceEquals(fn, StdLib.FindGlobal("xpcall", _emmyrc.RuntimeVersion));
        if (!extended && !ReferenceEquals(fn, StdLib.FindGlobal("pcall", _emmyrc.RuntimeVersion))) return;
        var slots = ArgumentSlots(call, scope, out var open);
        int prefix = extended ? 2 : 1;
        if (ProtectedCallback(slots,prefix,open,false) is not { } callback) return;
        var error = extended ? (slots[1].Type as FunctionType)?.Returns.FirstOrDefault() ?? LuaType.Any : LuaType.String;
        for (int i = 1; i < names.Length && i <= callback.Returns.Count; ++i)
        {
            var value = callback.Returns[i - 1];
            if (value is VariadicType) break;
            if (names[i] is not { } result || result == names[0]) continue;
            var failure = i == 1 ? error : LuaType.Nil;
            state.Protected[result] = new(names[0], value, failure);
            if (!local) state[result] = LuaType.UnionOf(value, failure);
        }
    }

    private FunctionType GlobalCallSignature(FunctionType fn, SyntaxNode call, Scope scope, bool report)
    {
        bool Is(string name) => ReferenceEquals(fn, StdLib.FindGlobal(name, _emmyrc.RuntimeVersion));
        bool select = Is("select"), extended = Is("xpcall");
        if (!select && !extended && !Is("pcall")) return null;
        var slots = ArgumentSlots(call, scope, out var open);
        if (slots.Length == 0) return fn;
        if (select)
        {
            var key = LiteralKey(slots[0].Site);
            if (key is "#") return new FunctionType(fn.Params, [LuaType.Integer]);
            int count = slots.Length - 1;
            if (key is string || key is 0L || (!open && key is long n && n < -count))
            {
                if (report) ReportIssue("param-type-mismatch", slots[0].Site.Range, "Invalid select index.");
                return fn;
            }
            if (key is not long index || open && index < 0) return fn;
            if (index > count) return open ? fn : new FunctionType(fn.Params, []);
            int first = index > 0 ? (int)index : slots.Length + (int)index;
            var results = slots.Skip(first).Select(slot => slot.Type).ToList();
            if (open) results.Add(new VariadicType(LuaType.Any));
            return new FunctionType(fn.Params, results);
        }

        int prefix = extended ? 2 : 1;
        if (ProtectedCallback(slots,prefix,open,report) is not { } callback) return fn;
        List<LuaType> returns = [LuaType.Boolean];
        // A failed call supplies an error in slot two and no later values.
        LuaType error = extended ? (slots[1].Type as FunctionType)?.Returns.FirstOrDefault() ?? LuaType.Any : LuaType.String;
        if (callback.Returns.Count == 0) returns.Add(new NullableType(error));
        for (int i = 0; i < callback.Returns.Count; i++)
        {
            var value = callback.Returns[i];
            if (value is VariadicType) { returns.Add(value); break; }
            if (i == 0) returns.Add(value.Equals(error) ? value : LuaType.UnionOf(value, error));
            else returns.Add(value is NullableType || value.Equals(LuaType.Nil) ? value : new NullableType(value));
        }
        return new FunctionType([..fn.Params.Take(prefix), ..callback.Params], returns);
    }
}
