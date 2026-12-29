using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private bool IsGlobalTableArgument(SyntaxNode argument) => argument.SyntaxKind==NameExpr &&
        ResolveValueDeclaration(argument)?.Kind==SymbolKind.Global;

    // Replay only declaration-backed expressions. A declined expression is distinct from a declared unknown.
    internal LuaType ReplayDeclaration(SyntaxNode expr, int depth=0)
    {
        if(expr==null || depth>=64) return null;
        LuaType Replay(SyntaxNode node)=>ReplayDeclaration(node,depth+1);
        switch(expr.SyntaxKind)
        {
            case LiteralExpr: return InferLiteral(expr);
            case NameExpr: return ResolveValueDeclaration(expr)?.Type;
            case ParenExpr: return Replay(Operands(expr).FirstOrDefault());
            case CallExpr: break;
            default: return null;
        }
        var callee=Operands(expr).FirstOrDefault();
        if(Replay(callee) is not {} type || CallTarget(ResolveAlias(type),callee) is not {} fn ||
            expr.FirstChild(CallArgList) is not {} list) return null;
        var slots=Operands(list).Select(a=>new CallSlot(a,Replay(a))).ToArray();
        if(slots.All(s=>s.Type!=null))
        {
            var winner=SelectCallable(fn,slots,false,null,(f,_,m)=>BindSlots(f,slots,false,onMismatch:m));
            return FunctionType.SlotAt(winner.Returns,0);
        }
        var candidates=(fn.UnionBranches.Count==0 ? new[]{fn} : fn.UnionBranches)
            .SelectMany(b=>b.Overloads.Append(b)).ToArray();
        if(candidates.Any(f=>f.TypeParameters.Count!=0 || !f.Returns.SequenceEqual(candidates[0].Returns))) return null;
        return FunctionType.SlotAt(candidates[0].Returns,0);
    }
}
