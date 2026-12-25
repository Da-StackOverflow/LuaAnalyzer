using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private void CheckCodeStyle()
    {
        var nodes = _tree.Root.DescendantsAndSelf();
        foreach (var n in nodes)
        {
            if (n.SyntaxKind == IfStat && _emmyrc.IsDiagnosticEnabled("invert-if")) CheckInversion(n);
            if (n.SyntaxKind != AssertCallExpr || n.Parent?.SyntaxKind != LocalStat || n.FirstChild(CallArgList) is not { } args) continue;
            if (n.FirstChild(NameExpr) is { } target && VisibleDeclaration(target) != null) continue;
            var msg = Operands(args).ElementAtOrDefault(1);
            if (msg == null || msg.SyntaxKind is LiteralExpr or IndexExpr || msg.SyntaxKind == NameExpr && VisibleDeclaration(msg)?.Kind == SymbolKind.Local) continue;
            ReportIssue("non-literal-expressions-in-assert", msg.Range, "Use a literal, local variable or field for the assertion message.");
        }
        if (!_emmyrc.IsDiagnosticEnabled("preferred-local-alias")) return;
        var changed = new HashSet<Symbol>();
        foreach (var stmt in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == AssignStat))
            foreach (var lhs in stmt.ChildrenOfKind(NameExpr).Where(n => n.Start < stmt.FirstToken(TkAssign)?.Start))
                if (VisibleDeclaration(lhs) is { } symbol) changed.Add(symbol);
        var aliases = new List<((int root, string path) Id, SyntaxNode Name, int End)>();
        foreach (var n in _tree.Root.DescendantsAndSelf())
        {
            if (n.SyntaxKind == LocalStat)
                foreach (var (name, value) in n.ChildrenOfKind(LocalName).Zip(CollectAssignValues(n)))
                    if (DotPath(value) && MemberIdentity(value) is { } id && (id.root >= 0 || StdLib.FindMember(id.path.Split('.')[0], id.path.Split('.')[1]) != null))
                        aliases.Add((id, name, n.End));
            if (!DotPath(n) || MemberIdentity(n) is not { } member) continue;
            if (IsFieldWrite(n) || n.Parent?.SyntaxKind == FuncStat)
            {
                aliases.RemoveAll(a => a.Id == member || a.Id.root == member.root && a.Id.path.StartsWith(member.path + ".", StringComparison.Ordinal));
                continue;
            }
            foreach (var a in aliases.AsEnumerable().Reverse())
            {
                if (a.End > n.Start || a.Id != member || a.Name.NameText() is not { } name) continue;
                var binding = _root.InnermostAt(n.Start).Lookup(name);
                if (binding?.Range.Start != a.Name.Start || changed.Contains(binding)) continue;
                ReportIssue("preferred-local-alias", n.Range, $"Prefer local alias '{name}'.");
                break;
            }
        }
    }

    private static bool DotPath(SyntaxNode n)
    {
        if (n.SyntaxKind != IndexExpr) return false;
        while (n?.SyntaxKind == IndexExpr)
        {
            if (n.FirstToken(TkDot) == null) return false;
            n = Operands(n).FirstOrDefault();
        }
        return n?.SyntaxKind == NameExpr;
    }

    private void CheckInversion(SyntaxNode n)
    {
        if (n.FirstChild(ElseIfClauseStat) != null || n.FirstChild(Block) is not { } body ||
            n.FirstChild(ElseClauseStat)?.FirstChild(Block) is not { } other) return;
        var main = body.ChildNodes().Where(s => s.SyntaxKind is not (Comment or EmptyStat)).ToArray();
        var exits = other.ChildNodes().Where(s => s.SyntaxKind != Comment).ToArray();
        if (main.Length < 3 || main[^1].SyntaxKind is ReturnStat or BreakStat || exits.Length != 1 ||
            !n.Parent.ChildNodes().Any(s => s.Start > n.Start && s.SyntaxKind is not (Comment or EmptyStat))) return;
        if (exits[0].SyntaxKind == BreakStat)
        {
            var p = n.Parent;
            while (p != null && p.SyntaxKind is not (WhileStat or RepeatStat or ForStat or ForRangeStat or ClosureExpr)) p = p.Parent;
            if (p == null || p.SyntaxKind == ClosureExpr) return;
        }
        else if (exits[0].SyntaxKind != ReturnStat || Operands(exits[0]).Count() > 1) return;
        if (n.FirstToken(TkIf) is { } token) ReportIssue("invert-if", token.Range, "Consider inverting 'if' to reduce nesting.");
    }
}
