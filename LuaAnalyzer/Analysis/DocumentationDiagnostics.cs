using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private void CheckDocumentation()
    {
        CheckSignatureDocs();
        var readOnlyNames = new HashSet<int>();
        var readOnlyMembers = new Dictionary<(int, string), int>();
        var types = new List<(SyntaxToken Name, bool Partial, bool Constructor)>();
        foreach (var comment in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == Comment))
        {
            var owner = FindDocOwner(comment);
            var closure = owner?.SyntaxKind == ClosureExpr ? owner : owner?.FirstChild(ClosureExpr);
            foreach (var tag in comment.ChildNodes())
            {
                switch (tag.SyntaxKind)
                {
                    case DocTagOther when tag.FirstToken(TkTagOther) is { } token:
                        if (!_emmyrc.KnownTags.Contains(token.Text))
                            ReportIssue("unknown-doc-tag", token.Range, $"Unknown doc tag: '{token.Text}'.");
                        break;
                    case DocTagParam when closure?.FirstChild(ParamList) is { } parameters && tag.FirstToken(TkName) is { } param:
                        if (!parameters.ChildrenOfKind(ParamName).Any(p => p.NameText() == param.Text)
                            && !(param.Text == "self" && IsMethodDefinition(owner)))
                            ReportIssue("undefined-doc-param", param.Range, $"Undefined doc param: '{param.Text}'.");
                        break;
                    case DocTagReadonly when owner != null:
                        foreach (var target in owner.ChildNodes().TakeWhile(n => n.Start < (owner.FirstToken(TkAssign)?.Start ?? int.MaxValue)))
                        {
                            if (target.SyntaxKind is LocalName or NameExpr) readOnlyNames.Add(target.Start);
                            if (target.SyntaxKind == IndexExpr && MemberIdentity(target) is { } id) readOnlyMembers.TryAdd(id, target.Start);
                        }
                        break;
                    case DocTagClass or DocTagAlias or DocTagEnum or DocTagInterface when tag.FirstToken(TkName) is { } name:
                        var flags = tag.FirstChild(DocTypeFlag)?.ChildTokens().Select(t => t.Text).ToHashSet() ?? [];
                        if (!flags.Contains("meta")) types.Add((name, flags.Contains("partial"), flags.Contains("constructor")));
                        break;
                    case DocTagCast when Operands(tag).FirstOrDefault() is { } key:
                        var source = InferExpr(key, _root.InnermostAt(key.Start));
                        foreach (var op in tag.ChildrenOfKind(DocOpType))
                        {
                            if (op.FirstToken(TkPlus) != null || op.FirstToken(TkMinus) != null) continue;
                            var dest = ResolveAlias(DocTypeBinder.Bind(op.ChildNodes().FirstOrDefault()));
                            if (!CastCompatible(source, dest)) ReportIssue("cast-type-mismatch", op.Range, $"Cannot cast '{source}' to '{dest}'.");
                        }
                        break;
                }
            }
        }
        foreach (var group in types.GroupBy(t => (t.Name.Text, t.Constructor)))
        {
            if (group.Count() < 2 || !group.Key.Constructor && group.All(t => t.Partial)) continue;
            foreach (var t in group) ReportIssue("duplicate-type", t.Name.Range, $"Duplicate type '{t.Name.Text}'.");
        }
        if (readOnlyNames.Count == 0 && readOnlyMembers.Count == 0) return;
        foreach (var stmt in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == AssignStat))
        foreach (var lhs in Operands(stmt).TakeWhile(n => n.Start < stmt.FirstToken(TkAssign)?.Start))
        {
            if (lhs.SyntaxKind == NameExpr && VisibleDeclaration(lhs) is { } symbol && symbol.Range.Start != lhs.Start && readOnlyNames.Contains(symbol.Range.Start)
                || lhs.SyntaxKind == IndexExpr && MemberIdentity(lhs) is { } id && readOnlyMembers.TryGetValue(id, out var start) && start < lhs.Start)
                ReportIssue("read-only", lhs.Range, "The variable is marked as readonly and cannot be assigned to.");
        }
    }

    private bool CastCompatible(LuaType source, LuaType target)
    {
        if (source is UnionType a) return a.Types.Any(t => CastCompatible(t, target));
        if (target is UnionType b) return b.Types.Any(t => CastCompatible(source, t));
        if (source is NamedType x && target is NamedType y &&
            (Hierarchy(x.Name).Any(c => c.Name == y.Name) || Hierarchy(y.Name).Any(c => c.Name == x.Name))) return true;
        return TypeCheck.IsAssignable(source, target) || TypeCheck.IsAssignable(target, source);
    }
}
