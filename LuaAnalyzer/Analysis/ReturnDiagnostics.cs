using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private void CheckFunctionReturns()
    {
        foreach (var fn in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == ClosureExpr))
        {
            var owner = fn.Parent;
            if (owner == null) continue;
            IReadOnlyList<LuaType> expected = _returnAnnotations.GetValueOrDefault((owner.Range, owner.SyntaxKind));
            if (expected == null && TypeFromDocs(owner) is FunctionType signature) expected = signature.Returns;
            if (expected == null && owner.SyntaxKind==TableFieldAssign && ResolveAlias(ContextualFieldSignature(owner,_root.InnermostAt(owner.Start))) is FunctionType contextual) expected=contextual.Returns;
            if (expected == null || expected.Count == 0) continue;
            var min = expected.Count;
            while (min > 0 && (MayBeNil(expected[min - 1]) || expected[min - 1] is VariadicType
                || expected[min - 1].Equals(LuaType.Any) || expected[min - 1].Equals(LuaType.Unknown))) min--;
            var body = fn.FirstChild(Block);
            if (body != null)
                foreach (var ret in OwnReturns(body)) CheckReturnValues(ret, expected, min);
            if (min > 0 && (body == null || _fallThrough.Contains(body.Start)))
                ReportIssue("missing-return", fn.FirstToken(TkEnd)?.Range ?? fn.Range, "A path reaches the end of the function without returning a value.");
        }
    }

    private static IEnumerable<SyntaxNode> OwnReturns(SyntaxNode node)
    {
        foreach (var child in node.ChildNodes())
        {
            if (child.SyntaxKind == ClosureExpr) continue;
            if (child.SyntaxKind == ReturnStat) yield return child;
            else foreach (var ret in OwnReturns(child)) yield return ret;
        }
    }

    private void CheckReturnValues(SyntaxNode ret, IReadOnlyList<LuaType> expected, int min)
    {
        var expressions = Operands(ret).ToArray();
        var actual = new List<(LuaType Type, SyntaxNode Expr)>();
        bool open = false;
        foreach (var expr in expressions)
        {
            var scope = _root.InnermostAt(expr.Start);
            if (expr == expressions[^1])
            {
                if (expr.FirstToken(TkDots) != null) { open = true; break; }
                if (expr.SyntaxKind == CallExpr && _unpacked.TryGetValue(expr.Range, out var expanded))
                {
                    foreach (var slot in expanded) actual.Add((slot.Type, expr));
                    break;
                }
                if (expr.SyntaxKind == CallExpr && Operands(expr).FirstOrDefault() is { } callee)
                {
                    if (InferExpr(callee, scope) is FunctionType { Returns.Count: > 0 } fn)
                    {
                        foreach (var type in Instantiate(fn, expr, scope).Returns)
                        {
                            if (type is VariadicType) { open = true; break; }
                            actual.Add((type, expr));
                        }
                    }
                    else open = true;
                    break;
                }
            }
            actual.Add((expr.SyntaxKind == SetmetatableCallExpr ? LuaType.Any : InferExpr(expr, scope), expr));
        }
        if (!open && actual.Count < min)
            ReportIssue("missing-return-value", ret.Range, $"Expected at least {min} return value(s), got {actual.Count}.");
        var max = expected[^1] is VariadicType ? int.MaxValue : expected.Count == 1 && expected[0].Equals(LuaType.Nil) ? 0 : expected.Count;
        for (int i = 0; i < actual.Count; i++)
        {
            var (type, expr) = actual[i];
            if (i >= max)
            {
                if (!(i == max && i == actual.Count - 1 && type.Equals(LuaType.Nil)))
                    ReportIssue("redundant-return-value", expr.Range, $"Expected at most {max} return value(s), got {actual.Count}.");
                continue;
            }
            var target = expected[Math.Min(i, expected.Count - 1)];
            if (target is VariadicType variadic) target = variadic.Inner;
            if (target.Equals(type)) continue;
            target = ResolveAlias(target);
            if (target is GenericType {Base:NamedType {Name:"TypeGuard"},Args.Count:1}) target=LuaType.Boolean;
            if (CheckContainerLiteral(expr, target, _root.InnermostAt(expr.Start), "return-type-mismatch")) continue;
            if (type.Equals(LuaType.Table) && target is NamedType or ObjectType or ArrayType)
            {
                CheckRequiredFields(expr, target);
                continue;
            }
            if (!FitsDiagnostic(target, type, expr) || type is NullableType && !MayBeNil(target) && target != LuaType.Any && target != LuaType.Unknown)
                ReportIssue("return-type-mismatch", expr.Range, $"Return value {i + 1}: expected '{target.DisplayName}', got '{type.DisplayName}'.");
        }
    }

    // A return or non-terminating path cannot reach the next statement. Breaks exit only the nearest loop.
    [Flags] private enum Exit { None = 0, Next = 1, Break = 2, Continue = 4 }

    private static Exit Flow(SyntaxNode block)
    {
        if (block == null) return Exit.Next;
        var paths = Exit.Next;
        foreach (var stmt in block.ChildNodes())
        {
            if ((paths & Exit.Next) == 0) break;
            paths = (paths & ~Exit.Next) | StatementExit(stmt);
        }
        return paths;
    }

    private static Exit StatementExit(SyntaxNode stmt)
    {
        switch (stmt.SyntaxKind)
        {
            case ReturnStat: return Exit.None;
            case BreakStat: return Exit.Break;
            case ContinueStat: return Exit.Continue;
            case CallExprStat when stmt.FirstChild(ErrorCallExpr) != null: return Exit.None;
            case DoStat: return Flow(stmt.FirstChild(Block));
            case IfStat:
                var paths = Exit.None;
                foreach (var branch in new[] { stmt }.Concat(stmt.ChildNodes().Where(n => n.SyntaxKind is ElseIfClauseStat or ElseClauseStat)))
                {
                    var condition = Operands(branch).FirstOrDefault()?.GetText().Trim();
                    if (condition is "false" or "nil") continue;
                    paths |= Flow(branch.FirstChild(Block));
                    if (condition == "true" || branch.SyntaxKind == ElseClauseStat) return paths;
                }
                return paths | Exit.Next;
            case WhileStat or RepeatStat:
                var test = Operands(stmt).FirstOrDefault()?.GetText().Trim();
                var body = Flow(stmt.FirstChild(Block));
                if ((body & Exit.Break) != 0) return Exit.Next;
                if (stmt.SyntaxKind == WhileStat) return test == "true" ? Exit.None : Exit.Next;
                return body == Exit.None || test is "false" or "nil" ? Exit.None : Exit.Next;
            default: return Exit.Next;
        }
    }
}
