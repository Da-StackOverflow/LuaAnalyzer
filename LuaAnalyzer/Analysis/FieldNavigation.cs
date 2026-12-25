using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private sealed record FieldSite(int Table, string Name, SourceRange Range, SyntaxNode Node, bool Write);
    private Point _flowPoint;
    private readonly Dictionary<(int Offset, Point Context), FieldSite> _fieldSites = [];

    private void RecordRawField(SyntaxNode call, State state)
    {
        if (call.FirstChild(NameExpr) is not { } callee || callee.NameText() is not ("rawget" or "rawset") ||
            VisibleDeclaration(callee) != null || call.FirstChild(CallArgList) is not { } list) return;
        var args = Operands(list).ToArray();
        var write = callee.NameText() == "rawset";
        if (args.Length != (write ? 3 : 2) || args[0].SyntaxKind != NameExpr ||
            VisibleDeclaration(args[0]) is not { } owner || args[1].SyntaxKind != LiteralExpr ||
            args[1].FirstToken(LuaTokenKind.TkString) is not { } key) return;
        _fieldSites.Remove((key.Start, _flowPoint));
        if (state.Tables.TryGetValue(owner, out var id))
            RecordFieldSite(id, key, call, write);
    }

    private void RecordFieldSite(int id, SyntaxToken key, SyntaxNode node, bool write)
    {
        var name = SemanticModel.UnquoteLuaString(key.Text);
        var range = key.Range;
        if (key.TokenKind == LuaTokenKind.TkString && key.Text.Length == name.Length + 2)
            range = SourceRange.FromStartEnd(key.Start + 1, key.End - 1);
        else if (key.TokenKind != LuaTokenKind.TkName) return;
        _fieldSites[(key.Start, _flowPoint)] = new(id,name,range,node,write);
    }

    internal (SourceRange Definition, SourceRange[] Uses, LuaType Type)? FieldAt(int start)
    {
        if (CBindingAt(start) is { } c) return (c.Definition,c.Uses.OrderBy(r => r.Start).ToArray(),c.Type);
        var site = _fieldSites.Values.FirstOrDefault(f => f.Range.Start == start);
        if (site == null) return null;
        var related = _fieldSites.Values.Where(f => f.Name == site.Name).ToArray();
        var tables = related.Where(f => f.Range.Start == start).Select(f => f.Table).ToHashSet();
        var definition = related.Where(f => f.Write && tables.Contains(f.Table)).MinBy(f => f.Range.Start);
        // Shared loop sites must be renamed together, with only one edit per token.
        var uses = new HashSet<SourceRange>();
        bool changed;
        do
        {
            changed = false;
            foreach (var field in related)
            {
                if (tables.Contains(field.Table)) changed |= uses.Add(field.Range);
                if (uses.Contains(field.Range)) changed |= tables.Add(field.Table);
            }
        } while (changed);
        if (definition == null) return null;
        var expr = site.Node;
        if (expr.SyntaxKind == TableFieldAssign) expr = Operands(expr).LastOrDefault();
        else if (expr.SyntaxKind == CallExpr && site.Write) expr = Operands(expr.FirstChild(CallArgList)).ElementAtOrDefault(2);
        else if (IsFieldWrite(expr))
        {
            var slot = Operands(expr.Parent).TakeWhile(n => n.Start < expr.Start).Count();
            expr = CollectAssignValues(expr.Parent).ElementAtOrDefault(slot);
        }
        var type = expr == null ? LuaType.Unknown : InferExpr(expr, _root.InnermostAt(expr.Start));
        return (definition.Range,uses.OrderBy(r => r.Start).ToArray(),type);
    }
}
