using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private static SyntaxNode Initializer(Symbol symbol)
    {
        if (symbol?.Syntax?.Parent is not { SyntaxKind: LocalStat } stmt) return null;
        var index = stmt.ChildrenOfKind(LocalName).TakeWhile(n => n.Start != symbol.Range.Start).Count();
        return CollectAssignValues(stmt).ElementAtOrDefault(index);
    }

    private static SyntaxToken ExportKey(SyntaxNode index) => index.FirstToken(TkName) ??
        Operands(index).Skip(1).FirstOrDefault()?.ChildTokens().FirstOrDefault(t => t.TokenKind is TkString or TkLongString);

    internal LuaType LocalExport(SyntaxNode expr, int before = int.MaxValue)
    {
        var symbol = VisibleDeclaration(expr);
        if (Initializer(symbol) is not { SyntaxKind: TableObjectExpr or TableEmptyExpr } table) return null;
        var stmt = symbol.Syntax.Parent;
        var cls = FindLeadingDocs(stmt).SelectMany(c => c.ChildrenOfKind(DocTagClass)).FirstOrDefault();
        if (cls?.NameText() is { } name) return LuaType.Named(name);
        if (TypeFromDocs(stmt) is { } tagged) return tagged;
        var indexesSelf = false;
        var fields = new Dictionary<string, ObjectField>();
        foreach (var entry in table.ChildrenOfKind(TableFieldAssign))
        {
            var key = KeyToken(entry);
            if (key == null) return LuaType.Table;
            if (key.TokenKind == TkInt) continue;
            var field = SemanticModel.UnquoteLuaString(key.Text);
            var value = Operands(entry).LastOrDefault();
            if (value != null) fields[field] = new(field, InferExpr(value, _root.InnermostAt(value.Start)));
        }
        foreach (var index in _tree.Root.DescendantsAndSelf().Where(n => n.Start < before && n.SyntaxKind == IndexExpr && (IsFieldWrite(n) || n.Parent?.SyntaxKind == FuncStat)))
        {
            if (Operands(index).FirstOrDefault() is not { SyntaxKind: NameExpr } receiver || VisibleDeclaration(receiver) != symbol) continue;
            if (ExportKey(index) is not { } key) return LuaType.Table;
            var field = SemanticModel.UnquoteLuaString(key.Text);
            var owner = index.Parent;
            var i = Operands(owner).TakeWhile(n => n.Start < index.Start).Count();
            var value = CollectAssignValues(owner).ElementAtOrDefault(i);
            var type = owner.SyntaxKind == FuncStat ? InferFunction(owner, owner.FirstChild(ClosureExpr)) :
                value == null ? LuaType.Unknown : InferExpr(value, _root.InnermostAt(value.Start));
            if (field == "__index") indexesSelf = owner.SyntaxKind == AssignStat && value?.SyntaxKind == NameExpr && VisibleDeclaration(value) == symbol;
            fields[field] = new(field, type);
        }
        return new ObjectType(fields.Values.ToArray()) { IndexesSelf = indexesSelf };
    }

    private void CheckExportFields()
    {
        if (!_emmyrc.IsDiagnosticEnabled("inject-field") && !_emmyrc.IsDiagnosticEnabled("undefined-field")) return;
        var locals = new Dictionary<Symbol, ObjectType>();
        foreach (var ret in OwnReturns(_tree.Root))
            if (Operands(ret).FirstOrDefault() is { SyntaxKind: NameExpr } result && LocalExport(result) is ObjectType obj)
                locals[VisibleDeclaration(result)] = obj;
        foreach (var index in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == IndexExpr))
        {
            if (ExportKey(index) is not { } key || Operands(index).FirstOrDefault() is not { } receiver) continue;
            var symbol = receiver.SyntaxKind == NameExpr ? VisibleDeclaration(receiver) : null;
            var imported = receiver.SyntaxKind == RequireCallExpr ? receiver : Initializer(symbol);
            var write = IsFieldWrite(index) || index.Parent?.SyntaxKind == FuncStat;
            var field = SemanticModel.UnquoteLuaString(key.Text);
            ObjectType surface;
            if (imported?.SyntaxKind == RequireCallExpr && SemanticModel.ReadRequireModule(imported) is { } module &&
                _workspace?.FindModule(module)?.ExportType is ObjectType export)
            {
                surface = export;
                if (write) ReportIssue("inject-field", key.Range, $"Cannot write field `{field}` on imported module `{module}`.");
            }
            else if (symbol == null || !locals.TryGetValue(symbol, out surface)) continue;
            if (!write && RejectsField(surface, field)) ReportIssue("undefined-field", key.Range, $"Undefined export field `{field}`.");
        }
    }
}
