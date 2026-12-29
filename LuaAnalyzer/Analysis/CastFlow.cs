using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    // Keep the write contract separate from the narrowed type read at this use.
    private readonly Dictionary<SourceRange,LuaType> _castContracts=[];
    private readonly Dictionary<SourceRange,LuaType> _castMemberReads=[];
    private static (LuaType Type,int Mode) CastOperand(SyntaxNode op)
    {
        if(op==null) return default;
        int mode=op.FirstToken(TkPlus)!=null?1:op.FirstToken(TkMinus)!=null?-1:0;
        var type=op.FirstToken(TkDocQuestion)!=null?LuaType.Nil:
            op.ChildNodes().FirstOrDefault() is {} child?DocTypeBinder.Bind(child):null;
        return (type,mode);
    }

    private LuaType ApplyCast(LuaType source,LuaType operand,int mode)
    {
        if(operand==null) return source;
        if(mode==0) return operand;
        static IEnumerable<LuaType> Parts(LuaType t)=>t switch {
            UnionType u=>u.Types.SelectMany(Parts), NullableType q=>Parts(q.Inner).Append(LuaType.Nil), _=>[t] };
        var before=Parts(ResolveAlias(source));
        var change=Parts(ResolveAlias(operand)).ToArray();
        if(mode>0) return LuaType.UnionOf(before.Concat(change).ToArray());
        var rest=before.Where(t=>!change.Any(c=>c.Equals(t) ||
            !t.Equals(LuaType.Unknown) && !t.Equals(LuaType.Any) && (c.Equals(LuaType.Function) && t is FunctionType || SatisfiesBound(c,t)))).ToArray();
        return rest.Length==0?LuaType.Never:LuaType.UnionOf(rest);
    }

    // LuaSyntaxTree.Root builds fresh wrappers each time. Keys must survive rebinding.
    private readonly Dictionary<SourceRange,List<SyntaxNode>> _castNodes=[];
    private readonly Dictionary<(SourceRange,LuaSyntaxKind),List<SyntaxNode>> _inlineCasts=[];
    private readonly Dictionary<(SourceRange,LuaSyntaxKind),LuaType> _inlineAs=[];
    private void IndexCastComments()
    {
        foreach(var tag in _tree.Root.Descendants().Where(n=>n.SyntaxKind==DocTagAs))
        {
            var comment=tag.Parent;
            var value=PreviousInlineNode(comment.Parent,comment);
            if(value?.SyntaxKind is LocalStat or AssignStat) value=CollectAssignValues(value).LastOrDefault();
            else if(value?.SyntaxKind==ReturnStat) value=Operands(value).LastOrDefault();
            if(value!=null && IsExpr(value.SyntaxKind) && tag.ChildNodes().FirstOrDefault(n=>n.SyntaxKind!=DocDescription) is {} annotation)
                _inlineAs[(value.Range,value.SyntaxKind)]=DocTypeBinder.Bind(annotation);
        }
        foreach(var comment in _tree.Root.Descendants().Where(n=>n.SyntaxKind==Comment && n.FirstChild(DocTagCast)!=null))
        {
            var owner=FindDocOwner(comment);
            if(comment.ChildrenOfKind(DocTagCast).Any(t=>!Operands(t).Any()))
            {
                var previous=PreviousInlineNode(comment.Parent,comment);
                var value=previous??(comment.Parent.SyntaxKind==Block?owner:comment.Parent);
                if(value?.SyntaxKind is LocalStat or AssignStat) value=CollectAssignValues(value).LastOrDefault();
                if(value!=null && IsExpr(value.SyntaxKind))
                {
                    var key=(value.Range,value.SyntaxKind);
                    if(!_inlineCasts.TryGetValue(key,out var tags)) _inlineCasts[key]=tags=[];
                    tags.AddRange(comment.ChildrenOfKind(DocTagCast).Where(t=>!Operands(t).Any()));
                }
            }
            if(!comment.ChildrenOfKind(DocTagCast).Any(t=>Operands(t).Any())) continue;
            var block=comment.Parent;
            // A comment-only branch has no Block node. BuildGraph places its casts on that edge.
            if (block.SyntaxKind is IfStat or ElseIfClauseStat or ElseClauseStat && block.FirstChild(Block)==null) continue;
            if(block.SyntaxKind!=Block && owner?.Parent?.SyntaxKind==Block && owner.Start>comment.Start) block=owner.Parent;
            while(block!=null && block.SyntaxKind!=Block) block=block.Parent;
            if(block==null) continue;
            if(!_castNodes.TryGetValue(block.Range,out var comments)) _castNodes[block.Range]=comments=[];
            comments.Add(comment);
        }
    }

    private LuaType ApplyInlineCasts(SyntaxNode expr,LuaType type)
    {
        if(_inlineAs.TryGetValue((expr.Range,expr.SyntaxKind),out var annotation)) type=ResolveAlias(annotation);
        if(_inlineCasts.TryGetValue((expr.Range,expr.SyntaxKind),out var tags))
            foreach(var op in tags.SelectMany(t=>t.ChildrenOfKind(DocOpType)))
            {
                var change=CastOperand(op);
                type=ApplyCast(type,change.Type,change.Mode);
            }
        return type;
    }

    private void CastComment(SyntaxNode comment,State state)
    {
        foreach(var tag in comment.ChildrenOfKind(DocTagCast))
        {
            var site=Operands(tag).FirstOrDefault();
            if(site==null || MemberIdentity(site) is not {} key || key.root<0) continue;
            RecordReads(site,state);
            var prior=InferExpr(site,_root.InnermostAt(site.Start));
            var value=prior;
            foreach(var op in tag.ChildrenOfKind(DocOpType))
            {
                var (type,mode)=CastOperand(op);
                value=ApplyCast(value,type,mode);
            }
            state.Casts[key]=value;
            if(site.SyntaxKind==NameExpr && VisibleDeclaration(site) is {} symbol)
            {
                state[symbol]=value;
                state.KnownConstants.Remove(symbol);
                state.Rows.Remove(symbol);
                state.Protected.Remove(symbol);
            }
            else state.MemberCasts[key]=value;
        }
    }

    private void RecordCast(SyntaxNode site,State state)
    {
        _castContracts.Remove(site.Range);
        _castMemberReads.Remove(site.Range);
        if(state.Casts.Count==0 && state.MemberCasts.Count==0 || MemberIdentity(site) is not {} key) return;
        if(state.Casts.TryGetValue(key,out var contract)) _castContracts[site.Range]=contract;
        if(site.SyntaxKind==IndexExpr && state.MemberCasts.TryGetValue(key,out var value)) _castMemberReads[site.Range]=value;
    }

    private void InvalidateCastMembers(SyntaxNode write,State state)
    {
        if(state.Casts.Count==0 && state.MemberCasts.Count==0 && state.Predicates.Count==0 || MemberIdentity(write) is not {} key) return;
        bool Affected((int root,string path) k)=>k.root==key.root && (k.path==key.path || k.path.StartsWith(key.path+".",StringComparison.Ordinal));
        foreach(var item in state.Predicates.Where(p=>Affected(p.Value.Key) || p.Key.Range.Start==key.root).ToArray()) state.Predicates.Remove(item.Key);
        foreach(var item in state.MemberCasts.Keys.Where(Affected).ToArray()) state.MemberCasts.Remove(item);
        foreach(var child in state.Casts.Keys.Where(k=>k.root==key.root && k.path.StartsWith(key.path+".",StringComparison.Ordinal)).ToArray())
        {
            state.Casts.Remove(child);
            state.MemberCasts.Remove(child);
        }
    }
}
