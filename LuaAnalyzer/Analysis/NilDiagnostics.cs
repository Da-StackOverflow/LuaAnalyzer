using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private static bool MayBeNil(LuaType type) => type is NullableType || LuaType.Nil.Equals(type)
        || type is UnionType u && u.Types.Any(MayBeNil);

    private static IEnumerable<SyntaxNode> Operands(SyntaxNode node) => node.ChildNodes().Where(c => IsExpr(c.SyntaxKind));

    private void CheckNilUses()
    {
        foreach (var node in _tree.Root.DescendantsAndSelf())
        {
            var args = Operands(node);
            if (node.SyntaxKind is IndexExpr or CallExpr) args = args.Take(1);
            else if (node.SyntaxKind != BinaryExpr || !node.ChildTokens().Any(t => t.Text is "+" or "-" or "*" or "/" or "%")) continue;
            foreach (var arg in args)
            {
                if (arg.SyntaxKind == SafeIndexExpr) continue;
                var type = InferExpr(arg, _root.InnermostAt(arg.Start));
                var arrayLookup = arg.SyntaxKind == IndexExpr && Operands(arg).FirstOrDefault() is { } receiver &&
                    InferExpr(receiver, _root.InnermostAt(receiver.Start)) is ArrayType;
                if ((MayBeNil(type) || arrayLookup) && !NilGuarded(arg))
                    ReportIssue("need-check-nil", arg.Range, $"'{arg.GetText().Trim()}' may be nil.");
            }
        }
    }

    private static bool ProvesPresent(SyntaxNode cond, string path, bool truth)
    {
        if (cond == null) return false;
        if (cond.SyntaxKind == ParenExpr) return ProvesPresent(Operands(cond).FirstOrDefault(), path, truth);
        if (cond.SyntaxKind == UnaryExpr && cond.FirstToken(TkNot) != null)
            return ProvesPresent(Operands(cond).FirstOrDefault(), path, !truth);
        if (cond.SyntaxKind != BinaryExpr) return truth && cond.GetText().Trim() == path;
        var parts = Operands(cond).ToArray();
        if (parts.Length != 2) return false;
        if (cond.FirstToken(truth ? TkAnd : TkOr) != null) return parts.Any(p => ProvesPresent(p, path, truth));
        return cond.FirstToken(truth ? TkNe : TkEq) != null && parts.Any(p => p.GetText().Trim() == path)
            && parts.Any(p => p.FirstToken(TkNil) != null);
    }

    private static bool AssertsPath(SyntaxNode call, string path) => call.SyntaxKind == AssertCallExpr &&
        ProvesPresent(call.FirstChild(CallArgList)?.ChildNodes().FirstOrDefault(c => IsExpr(c.SyntaxKind)), path, true);

    private static bool NilGuarded(SyntaxNode value)
    {
        if (value.SyntaxKind is not (NameExpr or IndexExpr)) return false;
        var path = value.GetText().Trim();
        for (var child = value; child.Parent is { } parent; child = parent)
        {
            var first = Operands(parent).FirstOrDefault();
            if (parent.SyntaxKind == ClosureExpr) break;
            if (parent.SyntaxKind == ForStat && child.SyntaxKind == Block && Operands(parent).ToArray() is [var start, var limit] &&
                start.GetText().Trim()=="1" && limit.SyntaxKind==UnaryExpr && limit.FirstToken(TkLen)!=null &&
                Operands(limit).FirstOrDefault() is {SyntaxKind:NameExpr} array && parent.FirstToken(TkName) is {} index &&
                (path==array.NameText() || path==array.NameText()+"["+index.Text+"]") &&
                !child.Descendants().Any(s=>s.Start<value.Start && s.SyntaxKind==AssignStat && Operands(s).TakeWhile(x=>x.Start<s.FirstToken(TkAssign)?.Start).Any(x=>x.GetText().Trim()==array.NameText() || x.GetText().Trim()==path || x.GetText().Trim()==index.Text))) return true;
            if (parent.SyntaxKind == BinaryExpr && child != first &&
                ((parent.FirstToken(TkAnd) != null && ProvesPresent(first, path, true)) ||
                 (parent.FirstToken(TkOr) != null && ProvesPresent(first, path, false)))) return true;
            if (parent.SyntaxKind is IfStat or ElseIfClauseStat or WhileStat && child.SyntaxKind is Block or ElseClauseStat
                && ProvesPresent(first, path, child.SyntaxKind == Block)) return true;
            if (parent.SyntaxKind == AssignStat && child.SyntaxKind == IndexExpr && child.Start < parent.FirstToken(TkAssign)?.Start
                && CollectAssignValues(parent).Any(rhs => rhs.DescendantsAndSelf().Any(c => AssertsPath(c, path)))) return true;
            if (parent.SyntaxKind != Block) continue;
            foreach (var prev in parent.ChildNodes().TakeWhile(c => c != child).Reverse())
            {
                if (prev.SyntaxKind == AssignStat)
                {
                    var lhs = Operands(prev).TakeWhile(c => c.Start < prev.FirstToken(TkAssign)?.Start).ToList();
                    int i = lhs.FindIndex(c => c.GetText().Trim() == path);
                    if (i < 0) continue;
                    var rhs = CollectAssignValues(prev).ElementAtOrDefault(i);
                    return rhs != null && (rhs.SyntaxKind is TableEmptyExpr or TableArrayExpr or TableObjectExpr or ClosureExpr
                        || rhs.SyntaxKind == LiteralExpr && rhs.FirstToken(TkNil) == null);
                }
                if (prev.SyntaxKind == LocalStat && prev.ChildrenOfKind(LocalName).Any(n => n.NameText() == path)) return false;
                if (prev.SyntaxKind == CallExprStat && prev.ChildNodes().Any(c => AssertsPath(c, path))) return true;
                if (prev.SyntaxKind == IfStat && prev.FirstChild(ElseClauseStat)==null && prev.FirstChild(ElseIfClauseStat)==null &&
                    ProvesPresent(Operands(prev).FirstOrDefault(),path,false) && prev.FirstChild(Block)?.ChildNodes().LastOrDefault() is {} last)
                {
                    if (last.SyntaxKind==ReturnStat || last.SyntaxKind==CallExprStat && last.ChildNodes().Any(c=>AssertsPath(c,path))) return true;
                    if (last.SyntaxKind==AssignStat)
                    {
                        int slot=Operands(last).TakeWhile(c=>c.Start<last.FirstToken(TkAssign)?.Start).ToList().FindIndex(c=>c.GetText().Trim()==path);
                        if (slot>=0 && CollectAssignValues(last).ElementAtOrDefault(slot)?.SyntaxKind is TableEmptyExpr or TableArrayExpr or TableObjectExpr or ClosureExpr) return true;
                    }
                }
            }
        }
        return false;
    }
}
