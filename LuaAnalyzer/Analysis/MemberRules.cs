using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private IEnumerable<ClassSymbol> Hierarchy(string name)
    {
        var pending = new Queue<string>();
        var seen = new HashSet<string>();
        pending.Enqueue(name);
        while (pending.TryDequeue(out var current))
        {
            if (!seen.Add(current)) continue;
            var cls = _globals?.FindClass(current) ?? _classByName.GetValueOrDefault(current);
            if (cls == null) continue;
            yield return cls;
            foreach (var parent in cls.Bases) pending.Enqueue(parent);
        }
    }

    private void CheckVisibility()
    {
        foreach (var expr in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind is IndexExpr or SafeIndexExpr))
        {
            var receiver = Operands(expr).FirstOrDefault();
            var key = expr.FirstToken(TkName);
            if (receiver == null || key == null) continue;
            var type = UnwrapModule(InferExpr(receiver, _root.InnermostAt(expr.Start)));
            var member = ClassMembers.Resolve(type, n => _globals?.FindClass(n) ?? _classByName.GetValueOrDefault(n), FindTypeAlias).FirstOrDefault(f => f.Name == key.Text);
            if (member?.Visibility is not ("private" or "protected")) continue;
            if (IsFieldWrite(expr) && receiver.SyntaxKind==NameExpr && VisibleDeclaration(receiver)?.Syntax?.Parent is {} declaration &&
                !FindLeadingDocs(declaration).Any(d=>d.FirstChild(DocTagType)!=null) &&
                FindLeadingDocs(declaration).SelectMany(d=>d.ChildrenOfKind(DocTagClass)).LastOrDefault()?.NameText()==member.DeclaringClass) continue;
            SyntaxNode owner = expr.Parent;
            while (owner != null && owner.SyntaxKind != FuncStat) owner = owner.Parent;
            var context = owner?.FirstChild(IndexExpr)?.NameText();
            if (context == member.DeclaringClass || (context != null && member.Visibility == "protected" && Hierarchy(context).Any(c => c.Name == member.DeclaringClass))) continue;
            ReportIssue("access-invisible", key.Range, $"Field '{member.DeclaringClass}.{key.Text}' is {member.Visibility}.");
        }
    }

    private LuaType OperatorResult(LuaType receiver, LuaTokenKind token, LuaType other = null)
    {
        if (receiver is not (NamedType or GenericType)) return null;
        var name = token switch
        {
            TkPlus => "add", TkMinus => other == null ? "unm" : "sub", TkMul => "mul", TkDiv => "div",
            TkIDiv => "idiv", TkPow => "pow", TkMod => "mod", TkConcat => "concat", TkLen => "len",
            TkBitAnd => "band", TkBitOr => "bor", TkBitXor => other == null ? "bnot" : "bxor",
            TkShl => "shl", TkShr => "shr", _ => null
        };
        if (name == null) return null;
        foreach (var cls in Hierarchy(ClassMembers.Name(receiver)))
        foreach (var op in cls.Operators.Where(o => o.Name == name).OrderByDescending(o => Equals(o.Operand, other)))
        {
            if (op.Operand == null ? other != null : other == null || !TypeCheck.IsAssignable(op.Operand, other)) continue;
            return op.Result.DisplayName == "self" ? receiver : op.Result;
        }
        return null;
    }
}
