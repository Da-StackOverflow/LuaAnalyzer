using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private bool AsyncContext(SyntaxNode closure)
    {
        while(closure?.Parent is {} owner)
        {
            if (owner.SyntaxKind!=CallArgList)
                return FindLeadingDocs(owner).Any(d=>d.FirstChild(DocTagAsync)!=null);
            var call=owner.Parent;
            if(call==null || Operands(call).FirstOrDefault() is not {} target) return false;
            int slot=Operands(owner).TakeWhile(n=>n.Start<closure.Start).Count();
            if(slot==0 && target.SyntaxKind==NameExpr && target.NameText() is "pcall" or "xpcall" && VisibleDeclaration(target)==null)
            {
                closure=call.Parent;
                while(closure!=null && closure.SyntaxKind!=ClosureExpr) closure=closure.Parent;
                continue;
            }
            if(call.Parent is {} statement && FindLeadingDocs(statement).Any(d=>d.FirstChild(DocTagAsync)!=null)) return true;
            var fn=CallTarget(InferExpr(target,_root.InnermostAt(call.Start)),target);
            return fn?.Params.ElementAtOrDefault(slot)?.Type is FunctionType {Async:true};
        }
        return false;
    }
}
