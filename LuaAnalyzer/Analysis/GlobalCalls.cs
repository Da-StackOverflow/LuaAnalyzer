using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private sealed record ProtectedResult(Symbol Status, LuaType Success, LuaType Failure);

    private FunctionType ProtectedCallback(CallSlot[] slots, int prefix, bool open, bool report,int depth=0)
    {
        if (slots.Length < prefix) return null;
        if (slots[0].Type.Equals(LuaType.Any)) return new FunctionType([], [LuaType.Unknown]);
        if (CallTarget(slots[0].Type,null) is not { } target) return null;
        var args = slots[prefix..];
        bool extended=ReferenceEquals(target,StdLib.FindGlobal("xpcall",_emmyrc.RuntimeVersion));
        if(depth<32 && (extended || ReferenceEquals(target,StdLib.FindGlobal("pcall",_emmyrc.RuntimeVersion))))
        {
            int skip=extended?2:1;
            if(ProtectedCallback(args,skip,open,report,depth+1) is { } nested)
            {
                var error=extended ? args[1].Type is FunctionType handler && handler.Returns.Count>0 ? FunctionType.SlotAt(handler.Returns,0) : LuaType.Any : LuaType.String;
                var rows=nested.ReturnRows.Length>0?nested.ReturnRows:[nested.Returns.ToArray()];
                return new FunctionType([..target.Params.Take(skip),..nested.Params],[])
                {
                    ReturnRows=rows.Select(r=>r.Prepend(LuaType.True).ToArray()).Append([LuaType.False,error]).ToArray()
                };
            }
        }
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
        if (_evaluatedRows.TryGetValue((_context, call.Range), out var evaluated))
        {
            for (int i = 0; i < names.Length; i++)
                if (names[i] is { } target && Array.LastIndexOf(names, target) == i)
                    state.Rows[target] = new(call.Start, i, evaluated);
            return;
        }
        var scope = _root.InnermostAt(call.Start);
        if (Operands(call).FirstOrDefault() is not { } callee ||
            CallTarget(InferExpr(callee, scope), callee) is not { } fn) return;
        // Union and overload resolution may create rows absent from the outer signature.
        var signature = fn.ReturnRows.Length > 0 || fn.UnionBranches.Count > 0 || fn.Overloads.Count > 0
            ? Instantiate(fn, call, scope) : fn;
        if (signature.ReturnRows.Length > 0)
        {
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
        var error = extended ? (slots[1].Type is FunctionType { Returns.Count: > 0 } handler ? FunctionType.SlotAt(handler.Returns, 0) : LuaType.Any) : LuaType.String;
        if (Array.LastIndexOf(names, names[0]) != 0) return;
        // Give aliases of the status/result the same per-call decision, without
        // changing the public nullable projection of an unguarded pcall.
        var successRows = callback.ReturnRows.Length == 0 ? new[] { callback.Returns.ToArray() } : callback.ReturnRows;
        var decisions = successRows.Select(row => Enumerable.Range(0, names.Length)
            .Select(i => i == 0 ? LuaType.True : FunctionType.SlotAt(row, i - 1)).ToArray())
            .Append(Enumerable.Range(0, names.Length).Select(i => i == 0 ? LuaType.False : i == 1 ? error : LuaType.Nil).ToArray())
            .ToArray();
        state.Rows[names[0]] = new(call.Start, 0, decisions);
        for (int i = 1; i < names.Length; ++i)
        {
            var value = FunctionType.SlotAt(callback.Returns, i - 1);
            if (names[i] is not { } result || Array.LastIndexOf(names, result) != i) continue;
            var failure = i == 1 ? error : LuaType.Nil;
            state.Rows[result] = new(call.Start, i, decisions);
            state.Protected[result] = new(names[0], value, failure);
            if (!local || value.Equals(LuaType.Unknown) || slots[0].Site?.SyntaxKind == LuaSyntaxKind.ClosureExpr) state[result] = LuaType.UnionOf(value, failure);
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
            if (key is "#") return new FunctionType(fn.Params, [open || call.Parent?.SyntaxKind==LuaSyntaxKind.LocalStat ? LuaType.Integer : new LiteralType((long)slots.Length-1)]);
            if (key is long start && start>0 && call.FirstChild(LuaSyntaxKind.CallArgList) is {} list && Operands(list).ToArray() is [_,var dots] && dots.FirstToken(LuaTokenKind.TkDots)!=null)
            {
                for(var closure=call.Parent;closure!=null;closure=closure.Parent)
                    if(closure.SyntaxKind==LuaSyntaxKind.ClosureExpr)
                    {
                        if(closure.Parent is {} owner && InferFunction(owner,closure) is FunctionType enclosing && enclosing.Params.LastOrDefault() is {Vararg:true} rest)
                            return new FunctionType(fn.Params,[rest.Type is VariadicType ? rest.Type : new VariadicType(rest.Type)]);
                        break;
                    }
            }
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
        LuaType error = extended ? (slots[1].Type is FunctionType { Returns.Count: > 0 } handler ? FunctionType.SlotAt(handler.Returns, 0) : LuaType.Any) : LuaType.String;
        if (callback.Returns.Count == 0) returns.Add(new NullableType(error));
        for (int i = 0; i < callback.Returns.Count; i++)
        {
            var value = callback.Returns[i];
            if (value is VariadicType rest)
            {
                if (i == 0) returns.Add(LuaType.UnionOf(rest.Inner, error));
                returns.Add(new VariadicType(new NullableType(rest.Inner)));
                break;
            }
            if (i == 0) returns.Add(value.Equals(error) ? value : LuaType.UnionOf(value, error));
            else returns.Add(value is NullableType || value.Equals(LuaType.Nil) ? value : new NullableType(value));
        }
        return new FunctionType([..fn.Params.Take(prefix), ..callback.Params], returns);
    }
}
