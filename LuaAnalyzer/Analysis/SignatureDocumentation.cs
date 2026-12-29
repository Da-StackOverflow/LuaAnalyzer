using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private void CheckSignatureDocs()
    {
        foreach (var fn in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == ClosureExpr))
        {
            var owner = fn.Parent;
            if (owner?.SyntaxKind is not (LocalFuncStat or FuncStat or LocalStat or AssignStat or GlobalStat)) continue;
            var target = owner.ChildNodes().FirstOrDefault(n => n.SyntaxKind is NameExpr or IndexExpr or LocalName);
            if (target == null) continue;
            var global = owner.SyntaxKind == GlobalStat || target.SyntaxKind == NameExpr &&
                VisibleDeclaration(target)?.Kind is not (SymbolKind.Local or SymbolKind.Param);
            var code = global ? "missing-global-doc" : "incomplete-signature-doc";
            if (!_emmyrc.IsDiagnosticEnabled(code)) continue;
            var name = target.GetText().Trim();
            var parameters = fn.FirstChild(ParamList)?.ChildrenOfKind(ParamName).ToArray() ?? [];
            var docs = FindLeadingDocs(owner).ToArray();
            if (docs.Length == 0)
            {
                if (global || parameters.Length > 0)
                    ReportIssue(code, owner.Range, $"Missing comment for {(global ? "global " : "")}function `{name}`.");
                continue;
            }
            var documented = docs.SelectMany(d => d.ChildrenOfKind(DocTagParam)).Select(t => t.FirstToken(TkName)?.Text).ToHashSet();
            foreach (var p in parameters)
                if (p.FirstToken(TkName) is { } token && token.Text != "_" && !documented.Contains(token.Text))
                    ReportIssue(code, token.Range, $"Missing @param annotation for parameter `{token.Text}` in function `{name}`.");

            if (fn.FirstChild(Block) is not { } body) continue;
            var returns = _returnAnnotations.GetValueOrDefault((owner.Range, owner.SyntaxKind));
            if (returns?.LastOrDefault() is VariadicType || docs.SelectMany(d=>d.ChildrenOfKind(DocTagReturnOverload))
                .Any(tag=>tag.ChildNodes().LastOrDefault(n=>n.SyntaxKind!=DocDescription) is {} last && DocTypeBinder.Bind(last) is VariadicType)) continue;
            var max = returns?.Count == 1 && returns[0].Equals(LuaType.Nil) ? 0 : returns?.Count ?? 0;
            foreach (var overload in docs.SelectMany(d => d.ChildrenOfKind(DocTagReturnOverload)))
                max = Math.Max(max, overload.ChildNodes().Count(n => n.SyntaxKind != DocDescription));
            foreach (var ret in OwnReturns(body))
            {
                var values = Operands(ret).ToArray();
                for (int i = 0; i < values.Length; i++)
                {
                    var expr = values[i];
                    var count = i + 1;
                    if (i == values.Length - 1)
                    {
                        if (expr.FirstToken(TkDots) != null) break;
                        var scope = _root.InnermostAt(expr.Start);
                        if (expr.SyntaxKind == CallExpr && Operands(expr).FirstOrDefault() is { } callee &&
                            UnwrapModule(InferExpr(callee, scope)) is FunctionType { Returns.Count: > 0 } signature)
                            count = i + Instantiate(signature, expr, scope).Returns.TakeWhile(t => t is not VariadicType).Count();
                    }
                    if (count > max) ReportIssue(code, expr.Range, $"Missing @return annotation at index `{Math.Max(i, max) + 1}` in function `{name}`.");
                }
            }
        }
    }
}
