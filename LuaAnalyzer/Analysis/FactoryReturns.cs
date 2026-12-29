using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private sealed record ReturnedChoice(int[] Ids, Dictionary<int,LuaType> Shapes);
    private readonly Dictionary<(int Context,SourceRange Range),Dictionary<int,ReturnedChoice>> _returnedChoices = [];

    private void MergeChoiceReturns(int context,SyntaxNode call,(LuaType Type,int? Child)[] results,
        Dictionary<Point,(LuaType Type,int? Child)[]> exits,Dictionary<Point,Dictionary<int,ReturnedChoice>> decisions)
    {
        var returned = new Dictionary<int,ReturnedChoice>();
        for (int slot=0;slot<results.Length;slot++)
        {
            if (results[slot].Child != null) continue;
            var variants = new List<ReturnedChoice>();
            foreach (var (point,path) in exits)
            {
                if (slot >= path.Length) break;
                if (decisions[point].TryGetValue(slot,out var choice)) variants.Add(choice);
                else if (path[slot].Child is int identity)
                    variants.Add(new([identity],new() { [identity] = path[slot].Type }));
                else break;
            }
            if (variants.Count != exits.Count || variants.Count == 0) continue;
            var ids = variants.All(v=>ReferenceEquals(v.Ids,variants[0].Ids)) ? variants[0].Ids :
                variants.SelectMany(v=>v.Ids).Distinct().Order().ToArray();
            returned[slot] = new(ids,ids.ToDictionary(id=>id,id=>JoinTableFields(variants
                .Where(v=>v.Shapes.ContainsKey(id)).Select(v=>v.Shapes[id]).ToArray())));
        }
        if (returned.Count != 0) _returnedChoices[(context,call.Range)] = returned;
    }

    private void BindChoice(State target,Symbol symbol,State input,SyntaxNode expr,int slot=0)
    {
        while (expr?.SyntaxKind == ParenExpr) expr = Operands(expr).FirstOrDefault();
        if (expr?.SyntaxKind == NameExpr && VisibleDeclaration(expr) is { } source)
        {
            target.CopyChoices(input,symbol,source);
            return;
        }
        target.ClearChoices(symbol);
        if (expr?.SyntaxKind == BinaryExpr && expr.FirstToken(LuaTokenKind.TkOr)!=null &&
            Operands(expr).ToArray() is [{ SyntaxKind:BinaryExpr } left,{} right] && left.FirstToken(LuaTokenKind.TkAnd)!=null &&
            Operands(left).ToArray() is [{} condition,{} yes])
        {
            if(LiteralKey(yes) is false || yes.FirstToken(LuaTokenKind.TkNil)!=null)
            {
                BindChoice(target,symbol,input,right,slot);
                return;
            }
            if(TableIdentity(yes,input) is int guarded && (LiteralKey(right) is false || right.FirstToken(LuaTokenKind.TkNil)!=null) &&
                input.Methods.Any(m=>m.Key.Parent==guarded && m.Value.Signature?.ReturnCasts.Length>0))
            {
                target.TableChoices[symbol]=[guarded];
                return;
            }
            if(TableIdentity(yes,input) is int a && TableIdentity(right,input) is int b && a!=b &&
                input.Methods.Any(m=>(m.Key.Parent==a || m.Key.Parent==b) && m.Value.Signature?.ReturnCasts.Length>0) &&
                TruthOf(InferExpr(condition,_root.InnermostAt(condition.Start)))==null)
            {
                target.TableChoices[symbol]=[a,b];
                foreach(var id in target.TableChoices[symbol])
                    if(Shape(input,id) is {} shape) target.ChoiceShapes[(symbol,id)]=shape;
                return;
            }
        }
        if (expr?.SyntaxKind != CallExpr || !_returnedChoices.TryGetValue((_context,expr.Range),out var slots) ||
            !slots.TryGetValue(slot,out var result)) return;
        target.TableChoices[symbol] = result.Ids;
        foreach (var (id,shape) in result.Shapes) target.ChoiceShapes[(symbol,id)] = shape;
    }

    private (LuaType Type, int? Child)[] CaptureReturns(SyntaxNode statement, State state, SyntaxNode owner, Dictionary<int, ClosureTarget> functions, Dictionary<int,ReturnedChoice> choices = null)
    {
        if (statement?.SyntaxKind != ReturnStat) return [];
        var expressions = Operands(statement).ToArray();
        var result = new List<(LuaType, int?)>();
        foreach (var expr in expressions)
        {
            var origin = expr;
            while (origin?.SyntaxKind == ParenExpr) origin = Operands(origin).FirstOrDefault();
            if (choices != null && origin?.SyntaxKind == NameExpr && VisibleDeclaration(origin) is { } source &&
                state.TableChoices.TryGetValue(source,out var ids))
                choices[result.Count] = new(ids,ids.ToDictionary(id=>id,id=>state.ChoiceShapes.GetValueOrDefault((source,id),Shape(state,id))));
            if (expr.SyntaxKind is BinaryExpr or UnaryExpr or ParenExpr)
            {
                EvaluateOperators(expr,state);
                // Parentheses truncate a forwarded call to its first result only.
                if (choices != null && origin?.SyntaxKind == CallExpr &&
                    _returnedChoices.TryGetValue((_context,origin.Range),out var grouped) &&
                    grouped.TryGetValue(0,out var firstChoice)) choices[result.Count] = firstChoice;
                if (_sequenceResults.TryGetValue(expr.Range,out var operation))
                {
                    if (FunctionValue(expr,state) is { } returned) functions[result.Count]=returned;
                    result.Add(operation);
                    continue;
                }
            }
            if (expr.SyntaxKind is TableObjectExpr or TableArrayExpr or TableEmptyExpr)
            {
                var shape = InitializeTable(expr, state, state);
                result.Add((shape.Equals(LuaType.Table) ? new ObjectType([]) : shape, Allocation(expr.Start)));
                continue;
            }
            if (expr.SyntaxKind == CallExpr)
            {
                ApplyCallEffects(expr, state);
                if (choices != null && _returnedChoices.TryGetValue((_context,expr.Range),out var nested))
                    foreach (var (slot,choice) in nested)
                        if (slot == 0 || expr == expressions[^1]) choices[result.Count+slot] = choice;
                if (_returnedFunctions.TryGetValue(expr.Range, out var forwarded))
                    foreach (var (slot, function) in forwarded)
                        if (slot == 0 || expr == expressions[^1]) functions[result.Count + slot] = function;
                if (expr == expressions[^1] && _unpacked.TryGetValue(expr.Range, out var expanded))
                {
                    result.AddRange(expanded);
                    continue;
                }
                if (_sequenceResults.TryGetValue(expr.Range, out var single))
                {
                    result.Add(single);
                    continue;
                }
                var scope = _root.InnermostAt(expr.Start);
                if (expr == expressions[^1] && Operands(expr).FirstOrDefault() is { } callee &&
                    CallTarget(InferExpr(callee, scope), callee) is { } fn && Instantiate(fn, expr, scope).Returns is { Count: > 0 } returns)
                {
                    foreach (var type in returns) result.Add((type, null));
                    continue;
                }
            }
            if (FunctionValue(expr, state) is { } target)
                functions[result.Count] = Escape(target, owner, state);
            var id = TableIdentity(expr, state);
            var inferred = id is int table ? Shape(state, table) : InferExpr(expr, _root.InnermostAt(expr.Start));
            if (expressions.Length>1 && result.Count==0 && expr.SyntaxKind==LiteralExpr && LiteralKey(expr) is string text && inferred.Equals(LuaType.String))
                inferred=new LiteralType(text);
            if (id != null && inferred.Equals(LuaType.Table)) inferred = new ObjectType([]);
            result.Add((inferred, id));
        }
        return result.ToArray();
    }

    private readonly Dictionary<(int Context, SourceRange Range), LuaType[][]> _evaluatedRows = [];

    private void SaveEvaluatedReturns(int context, SyntaxNode call, (LuaType Type, int? Child)[] results,
        IEnumerable<(LuaType Type, int? Child)[]> paths)
    {
        _unpacked[call.Range] = results;
        _sequenceResults[call.Range] = EvaluatedSlot(results, 0);
        if (call.SyntaxKind != CallExpr || results.Length < 2) return;
        var rows = paths.Select(path => path.Select(value => value.Type).ToArray()).ToArray();
        if (rows.Length > 1) _evaluatedRows[(context, call.Range)] = rows;
    }

    private static (LuaType Type, int? Child) EvaluatedSlot((LuaType Type, int? Child)[] values, int slot)
    {
        if (slot >= values.Length)
            return (values.LastOrDefault().Type is VariadicType tail ? tail.Inner : LuaType.Nil, null);
        var item = values[slot];
        return item.Type is VariadicType rest ? (rest.Inner, null) : item;
    }

    private static (LuaType Type, int? Child)[] MergeReturns((LuaType Type, int? Child)[][] paths)
    {
        var open = paths.Any(path => path.LastOrDefault().Type is VariadicType);
        var width = paths.Max(path => path.Length - (path.LastOrDefault().Type is VariadicType ? 1 : 0));
        var slots = new (LuaType Type, int? Child)[width + (open ? 1 : 0)];
        for (var i = 0; i < slots.Length; i++)
        {
            var values = paths.Select(p => EvaluatedSlot(p, i)).ToArray();
            var types = values.Select(v => v.Type ?? LuaType.Nil).ToArray();
            var type = types.All(t => t is ObjectType || t.Equals(LuaType.Table))
                ? JoinTableFields(types) : LuaType.UnionOf(types);
            var id = values[0].Child;
            slots[i] = (open && i == width ? new VariadicType(type) : type, values.All(v => v.Child == id) ? id : null);
        }
        return slots;
    }
}
