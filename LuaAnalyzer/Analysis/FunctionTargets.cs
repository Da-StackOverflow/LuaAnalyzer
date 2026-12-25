using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    internal static SyntaxToken NavigationKey(SyntaxNode index) => ExportKey(index);

    internal static SyntaxNode ClosureBinding(SyntaxNode closure)
    {
        var owner = closure.Parent;
        if (owner.SyntaxKind is not (LocalStat or AssignStat)) return null;
        var slot = CollectAssignValues(owner).FindIndex(n => n.Start == closure.Start);
        if (slot < 0) return null;
        var names = owner.SyntaxKind == LocalStat ? owner.ChildrenOfKind(LocalName) :
            Operands(owner).TakeWhile(n => n.Start < owner.FirstToken(LuaTokenKind.TkAssign)?.Start);
        return names.ElementAtOrDefault(slot);
    }

    internal static (SemanticModel Model, int Start)? FunctionTarget(Workspace workspace, SemanticModel model, SyntaxNode expr)
    {
        var seen = new HashSet<(SemanticModel, int, LuaSyntaxKind, string)>();
        string member = null;
        int before = expr.Start;
        while (expr != null && seen.Add((model, expr.Start, expr.SyntaxKind, member)))
        {
            var builder = model.Builder;
            switch (expr.SyntaxKind)
            {
                case ClosureExpr:
                    return member == null ? (model, expr.Start) : null;
                case RequireCallExpr:
                    if (SemanticModel.ReadRequireModule(expr) is not string module || workspace.FindModule(module)?.Model is not { } imported ||
                        imported.SyntaxTree.Root.FirstChild(Block)?.ChildrenOfKind(ReturnStat).ToArray() is not [var ret]) return null;
                    model = imported;
                    before = ret.Start;
                    expr = Operands(ret).FirstOrDefault();
                    break;
                case IndexExpr:
                    if (member != null || ExportKey(expr) is not { } key) return null;
                    member = SemanticModel.UnquoteLuaString(key.Text);
                    expr = Operands(expr).FirstOrDefault();
                    break;
                case NameExpr:
                    var symbol = builder.VisibleDeclaration(expr) ?? model.ResolveNameAt(expr.Start);
                    if (symbol?.Syntax?.Parent is not { } declaration) return null;
                    if (member != null)
                    {
                        var write = model.SyntaxTree.Root.DescendantsAndSelf().LastOrDefault(n => n.Start < before && n.SyntaxKind == IndexExpr &&
                            (IsFieldWrite(n) || n.Parent?.SyntaxKind == FuncStat) && ExportKey(n) is { } token && SemanticModel.UnquoteLuaString(token.Text) == member &&
                            Operands(n).FirstOrDefault() is { SyntaxKind: NameExpr } receiver && builder.VisibleDeclaration(receiver) == symbol &&
                            n.Parent.Parent?.Start == declaration.Parent?.Start);
                        if (write != null)
                        {
                            var owner = write.Parent;
                            var slot = Operands(owner).TakeWhile(n => n.Start < write.Start).Count();
                            expr = owner.SyntaxKind == FuncStat ? owner.FirstChild(ClosureExpr) : CollectAssignValues(owner).ElementAtOrDefault(slot);
                            before = owner.Start;
                            member = null;
                            break;
                        }
                    }
                    expr = declaration.SyntaxKind is LocalFuncStat or FuncStat ? declaration.FirstChild(ClosureExpr) : Initializer(symbol);
                    break;
                case TableObjectExpr:
                    if (member == null) return null;
                    var field = expr.ChildrenOfKind(TableFieldAssign).LastOrDefault(f => KeyToken(f) is { } k && SemanticModel.UnquoteLuaString(k.Text) == member);
                    if (field == null) return null;
                    expr = Operands(field).LastOrDefault();
                    member = null;
                    break;
                default: return null;
            }
        }
        return null;
    }
}
