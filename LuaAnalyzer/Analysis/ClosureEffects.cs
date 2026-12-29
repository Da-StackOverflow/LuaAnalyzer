using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private readonly HashSet<int> _activeClosures = [];
    private readonly Dictionary<(int Context, int Site), int> _allocations = [];
    private int _context;
    private readonly Dictionary<(int Context, Point Point, int Site), int> _calls = [];
    private readonly Dictionary<Symbol, LuaType> _callbackTypes = [];
    private int _remainingCalls = 512;

    // Stable per call site, including when the flow worklist revisits a call.
    private int Allocation(int site)
    {
        if (_foreignAllocation != null) return _foreignAllocation(_context, site);
        if (_context == 0) return site;
        if (!_allocations.TryGetValue((_context, site), out var id))
            _allocations[(_context, site)] = id = -1 - _allocations.Count;
        return id;
    }

    private sealed record ClosureTarget(int Id, SyntaxNode Node, FunctionType Signature,
        Dictionary<Symbol, Symbol> Cells = null);
    private readonly Dictionary<(int, Symbol), Symbol> _cells = [];
    private readonly Dictionary<SourceRange, Dictionary<int, ClosureTarget>> _returnedFunctions = [];

    private static void CopyBinding(State state, Symbol from, Symbol to)
    {
        state[to] = state.GetValueOrDefault(from, from.Type);
        void Copy<T>(Dictionary<Symbol,T> map)
        {
            if (map.TryGetValue(from, out var value)) map[to] = value;
            else map.Remove(to);
        }
        Copy(state.Tables);
        state.CopyChoices(state,to,from);
        Copy(state.Functions);
        Copy(state.KnownConstants);
        Copy(state.Rows);
        Copy(state.Protected);
    }

    // A synthetic symbol keeps each upvalue in the ordinary path-sensitive flow state.
    private ClosureTarget Escape(ClosureTarget target, SyntaxNode owner, State state)
    {
        if (target.Cells != null || target.Node.Start < owner.Start || target.Node.End > owner.End) return target;
        var cells = new Dictionary<Symbol, Symbol>();
        foreach (var use in target.Node.Descendants().Where(n => n.SyntaxKind == NameExpr))
        {
            var s = VisibleDeclaration(use);
            if (s == null || s.Range.Start < owner.Start || s.Range.Start >= target.Node.Start || cells.ContainsKey(s)) continue;
            if (!_cells.TryGetValue((_context, s), out var cell))
                _cells[(_context, s)] = cell = new Symbol { Name = s.Name, Kind = s.Kind, Range = s.Range, Type = s.Type };
            cells[s] = cell;
            CopyBinding(state, s, cell);
        }
        return target with { Id = Allocation(target.Node.Start), Cells = cells };
    }

    private ClosureTarget FunctionValue(SyntaxNode expr, State state)
    {
        if (expr?.SyntaxKind == IndexExpr && IndexKey(expr) is { } key &&
            TableIdentity(Operands(expr).FirstOrDefault(), state) is int parent)
            return state.Methods.GetValueOrDefault((parent, key));
        if (expr?.SyntaxKind is CallExpr or BinaryExpr or UnaryExpr or ParenExpr or AssignStat && _returnedFunctions.TryGetValue(expr.Range, out var slots))
            return slots.GetValueOrDefault(0);
        if (expr?.SyntaxKind == ClosureExpr)
            return new(Allocation(expr.Start), expr, InferExpr(expr, _root.InnermostAt(expr.Start)) as FunctionType);
        if (expr?.SyntaxKind != NameExpr || VisibleDeclaration(expr) is not { } symbol) return null;
        if (state.Functions.TryGetValue(symbol, out var known)) return known;
        if (state.ContainsKey(symbol) || symbol.Syntax?.Parent?.SyntaxKind != LocalFuncStat ||
            symbol.Syntax.Parent.FirstChild(ClosureExpr) is not { } closure) return null;
        return new(closure.Start, closure, symbol.Type as FunctionType);
    }

    private void ApplyCallEffects(SyntaxNode call, State caller)
    {
        Stack<SyntaxNode> outer=null;
        while(Operands(call).FirstOrDefault() is { SyntaxKind: CallExpr } factory)
        {
            (outer??=new()).Push(call);
            call=factory;
        }
        ApplySingleCall(call,caller);
        if(outer!=null)while(outer.TryPop(out var next))ApplySingleCall(next,caller);
    }

    private void ApplySingleCall(SyntaxNode call,State caller)
    {
        ApplySequenceCall(call, caller);
        if (_remainingCalls <= 0 || _activeClosures.Count >= 24 ||
            call.FirstChild(CallArgList) is not { } list) return;
        var callee = Operands(call).FirstOrDefault();
        if (FunctionValue(callee, caller) is not { } fn)
        {
            if (callee != null && TableIdentity(callee, caller) is int id)
            {
                var hook = caller.Links.TryGetValue((id, "metatable"), out var mt)
                    ? caller.Methods.GetValueOrDefault((mt, "__call"))
                    : caller.Methods.GetValueOrDefault((id, ("operator", "__call")));
                if (hook != null)
                {
                    InvokeClosure(call, caller, hook, [callee, .. Operands(list)], implicitReceiver: true);
                    return;
                }
            }
            ApplyImported(call, caller);
            return;
        }
        InvokeClosure(call, caller, fn, Operands(list).ToArray());
    }

    private void InvokeClosure(SyntaxNode call, State caller, ClosureTarget fn, SyntaxNode[] args, bool implicitReceiver = false)
    {
        var closure = fn.Node;
        if (closure?.SyntaxKind != ClosureExpr || closure.FirstChild(Block) is not { } body ||
            !_activeClosures.Add(closure.Start)) return;
        var point = _flowPoint;
        var previous = _context;
        var reads = _flowReads;
        var keys = _keyReads;
        var scope = _root.InnermostAt(closure.Start);
        var frame = new State(caller);
        try
        {
            _remainingCalls--;
            bool operation = call.SyntaxKind is BinaryExpr or AssignStat;
            int index = 0;
            foreach (var parameter in scope.Symbols.Where(s => s.Kind == SymbolKind.Param).OrderBy(s => s.Range.Start))
            {
                var arg = args.ElementAtOrDefault(index++);
                var expanded = call.SyntaxKind == CallExpr && arg == null && BindExpandedArgument(frame, parameter, args, index - 1);
                if (!expanded) frame[parameter] = arg == null ? LuaType.Nil : InferExpr(arg, _root.InnermostAt(arg.Start));
                if (arg?.SyntaxKind is TableEmptyExpr or TableObjectExpr or TableArrayExpr)
                {
                    frame.Tables[parameter] = Allocation(arg.Start);
                    frame[parameter] = arg.SyntaxKind == TableEmptyExpr ? new ObjectType([]) : InitializeTable(arg, frame, caller);
                }
                else if (TableIdentity(arg, caller) is int id) frame.Tables[parameter] = id;
                else if (!expanded) BindChoice(frame,parameter,caller,arg);
                if (closure.Parent?.SyntaxKind == CallArgList && parameter.Type.Equals(LuaType.Unknown) && (arg != null || expanded) &&
                    !frame[parameter].Equals(LuaType.Unknown))
                {
                    var actual = frame[parameter];
                    _callbackTypes[parameter] = !_callbackTypes.TryGetValue(parameter, out var prior) ? actual :
                        prior is ObjectType && actual is ObjectType ? JoinTableFields([prior, actual]) : LuaType.UnionOf(prior, actual);
                }
                if (FunctionValue(arg, caller) is { } callback) frame.Functions[parameter] = callback;
                if (KnownKey(arg) is { } key) frame.KnownConstants[parameter] = key;
            }
            var infer = fn.Signature is FunctionType { Returns.Count: 0, Overloads.Count: 0 };
            // __call includes an implicit receiver that is absent from the source argument list.
            if (infer && !operation && !implicitReceiver && fn.Signature is FunctionType signature)
            {
                var callScope = _root.InnermostAt(call.Start);
                CheckCallArgs(call, Instantiate(signature, call, callScope), callScope);
            }
            var callKey = (previous, point, call.Start);
            if (!_calls.TryGetValue(callKey, out _context)) _calls[callKey] = _context = _calls.Count + 1;
            _flowReads = [];
            _keyReads = [];
            var exits = new Dictionary<Point, (LuaType Type, int? Child)[]>();
            var paths = new Dictionary<Point, Dictionary<int, ClosureTarget>>();
            if (fn.Cells != null)
                foreach (var (s, cell) in fn.Cells) CopyBinding(frame, cell, s);
            var decisions = new Dictionary<Point,Dictionary<int,ReturnedChoice>>();
            _returnedChoices.Remove((previous,call.Range));
            var output = AnalyzeBlock(body, frame, true, infer ? (p, edge) =>
                exits[p] = CaptureReturns(p.Statement, edge, closure, paths[p] = [],decisions[p] = []) : null);
            if (output == null) return;
            if (fn.Cells != null)
                foreach (var (s, cell) in fn.Cells) CopyBinding(output, s, cell);
            if (paths.Count > 0)
                _returnedFunctions[call.Range] = paths.Values.First().Where(k => paths.Values.All(path =>
                    path.GetValueOrDefault(k.Key)?.Id == k.Value.Id)).ToDictionary();
            foreach (var cell in _cells.Values.Where(output.ContainsKey))
                ImportBinding(output, caller, cell);
            // Direct calls can rebind a lexical upvalue, not just mutate its table.
            // Escaped bindings have per-instance cells and must not overwrite the original symbol.
            // Literal-initialized locals often have no entry in the input state until
            // their first assignment. Inspect the output, not just existing caller keys.
            foreach (var outer in output.Keys)
            {
                if (outer.Kind is not (SymbolKind.Local or SymbolKind.Param) ||
                    outer.Range.Start >= closure.Start || fn.Cells?.ContainsKey(outer) == true ||
                    outer.Syntax == null) continue;
                ImportBinding(output, caller, outer);
            }
            // Only propagate objects reachable from the caller, never the callee's locals.
            foreach (var symbol in caller.Tables.Keys.Union(caller.TableChoices.Keys).ToArray())
            {
                if (output.TryGetValue(symbol, out var value)) caller[symbol] = value;
                if (output.Tables.TryGetValue(symbol, out var current)) caller.Tables[symbol] = current;
                else caller.Tables.Remove(symbol);
                caller.CopyChoices(output,symbol);
            }
            var pending = new Stack<int>(caller.Tables.Values);
            foreach (var alternatives in caller.TableChoices.Values)
                foreach (var id in alternatives) pending.Push(id);
            if (infer && exits.Values.Any(path => path.Length > 0))
            {
                var results = MergeReturns(exits.Values.ToArray());
                MergeChoiceReturns(previous,call,results,exits,decisions);
                SaveEvaluatedReturns(previous, call, results, exits.Values);
                foreach (var item in results)
                    if (item.Child is int id) pending.Push(id);
            }
            var seen = new HashSet<int>();
            while (pending.TryPop(out var parent))
            {
                if (!seen.Add(parent)) continue;
                foreach (var link in caller.Links.Keys.Where(k => k.Table == parent).ToArray()) caller.Links.Remove(link);
                foreach (var (link, dest) in output.Links.Where(k => k.Key.Table == parent))
                {
                    caller.Links[link] = dest;
                    pending.Push(dest);
                }
                foreach (var key in caller.Methods.Keys.Where(k => k.Parent == parent).ToArray()) caller.Methods.Remove(key);
                foreach (var (key, method) in output.Methods.Where(k => k.Key.Parent == parent).ToArray())
                    caller.Methods[key] = method;
                foreach (var edge in caller.Children.Keys.Where(k => k.Parent == parent).ToArray()) caller.Children.Remove(edge);
                foreach (var (edge, child) in output.Children)
                {
                    if (edge.Parent != parent) continue;
                    caller.Children[edge] = child;
                    pending.Push(child);
                }
            }
        }
        finally
        {
            _flowReads = reads;
            _keyReads = keys;
            _context = previous;
            _flowPoint = point;
            _activeClosures.Remove(closure.Start);
        }
    }
}
