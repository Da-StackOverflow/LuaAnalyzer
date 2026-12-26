using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private (LuaType Type, int? Child)[] CaptureReturns(SyntaxNode statement, State state, SyntaxNode owner, Dictionary<int, ClosureTarget> functions)
    {
        if (statement?.SyntaxKind != ReturnStat) return [];
        var expressions = Operands(statement).ToArray();
        var result = new List<(LuaType, int?)>();
        foreach (var expr in expressions)
        {
            if (expr.SyntaxKind is BinaryExpr or UnaryExpr or ParenExpr)
            {
                EvaluateOperators(expr,state);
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
                    InferExpr(callee, scope) is FunctionType fn && Instantiate(fn, expr, scope).Returns is { Count: > 0 } returns)
                {
                    foreach (var type in returns) result.Add((type, null));
                    continue;
                }
            }
            if (FunctionValue(expr, state) is { } target)
                functions[result.Count] = Escape(target, owner, state);
            var id = TableIdentity(expr, state);
            var inferred = id is int table ? Shape(state, table) : InferExpr(expr, _root.InnermostAt(expr.Start));
            if (id != null && inferred.Equals(LuaType.Table)) inferred = new ObjectType([]);
            result.Add((inferred, id));
        }
        return result.ToArray();
    }

    private static (LuaType Type, int? Child)[] MergeReturns((LuaType Type, int? Child)[][] paths)
    {
        var slots = new (LuaType Type, int? Child)[paths.Max(p => p.Length)];
        for (var i = 0; i < slots.Length; i++)
        {
            var values = paths.Select(p => p.ElementAtOrDefault(i)).ToArray();
            var types = values.Select(v => v.Type ?? LuaType.Nil).ToArray();
            var type = types.All(t => t is ObjectType || t.Equals(LuaType.Table))
                ? JoinTableFields(types) : LuaType.UnionOf(types);
            var id = values[0].Child;
            slots[i] = (type, values.All(v => v.Child == id) ? id : null);
        }
        return slots;
    }
}
