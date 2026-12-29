using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private LuaType BranchValue(SyntaxNode expr,State state)
    {
        if(expr.SyntaxKind==NameExpr && VisibleDeclaration(expr) is {} symbol)
            return ResolveAlias(state.GetValueOrDefault(symbol,symbol.Type));
        return InferExpr(expr,_root.InnermostAt(expr.Start));
    }

    private void RefineEquality(SyntaxNode lhs,SyntaxNode rhs,State state)
    {
        if(lhs.SyntaxKind!=NameExpr || VisibleDeclaration(lhs) is not {} variable) return;
        var source=BranchValue(lhs,state);
        var other=BranchValue(rhs,state);
        if(source is NamedType && rhs.SyntaxKind==IndexExpr && other is NullableType {Inner:NamedType parent} &&
            Hierarchy(ClassMembers.Name(source)).Any(c=>c.Name==parent.Name)) { state[variable]=parent;return; }
        if(source is not UnionType union) return;
        if(other.Equals(LuaType.Unknown)||other.Equals(LuaType.Any)) return;
        var alternatives=other is UnionType u?u.Types:[other];
        var kept=union.Types.Where(t=>alternatives.Any(v=>TypeCheck.IsAssignable(t,v)||TypeCheck.IsAssignable(v,t))).ToArray();
        if(kept.Length>0 && kept.Length<union.Types.Count) state[variable]=LuaType.UnionOf(kept);
    }

    private object BranchKey(SyntaxNode index,State state)
    {
        if(IndexKey(index) is {} key) return key;
        if(Operands(index).ElementAtOrDefault(1) is not { SyntaxKind:IndexExpr } nested ||
            IndexKey(nested) is not {} slot || Operands(nested).FirstOrDefault() is not {} receiver ||
            BranchValue(receiver,state) is not ObjectType shape) return null;
        var field=shape.Fields.FirstOrDefault(f=>Equals(FieldKey(f),slot));
        return field?.Constant ?? (field?.ValueType as LiteralType)?.Value;
    }

    private void RefineField(SyntaxNode index,State state,bool truth,object exact,string kind)
    {
        if(Operands(index).FirstOrDefault() is not { SyntaxKind:NameExpr } receiver ||
            VisibleDeclaration(receiver) is not {} owner || BranchKey(index,state) is not string key) return;
        bool Possible(LuaType type)
        {
            if(type is NullableType optional) return Possible(optional.Inner)||Possible(LuaType.Nil);
            if(type is UnionType variants) return variants.Types.Any(Possible);
            if(type.Equals(LuaType.Unknown)||type.Equals(LuaType.Any)) return true;
            if(kind=="nil") return type.Equals(LuaType.Nil)==truth;
            if(exact==null) return TruthOf(type) is not bool known || known==truth;
            if(type is LiteralType literal) return Equals(literal.Value,exact)==truth;
            return !truth || TypeCheck.IsAssignable(type,new LiteralType(exact));
        }
        if(state.TableChoices.TryGetValue(owner,out var ids))
        {
            var candidates=ids.Where(id=> {
                var shape=state.ChoiceShapes.GetValueOrDefault((owner,id),Shape(state,id)) as ObjectType;
                var f=shape?.Fields.FirstOrDefault(f=>Equals(FieldKey(f),key));
                return f==null || Possible(f.Constant is {} c ? new LiteralType(c) : f.ValueType);
            }).ToArray();
            if(candidates.Length==1)
            {
                var id=candidates[0];
                var selected=state.ChoiceShapes.GetValueOrDefault((owner,id),Shape(state,id));
                state.ClearChoices(owner);
                state.Tables[owner]=id;
                if(selected!=null) state[owner]=selected;
                return;
            }
        }
        var original=state.GetValueOrDefault(owner,owner.Type);
        if((original as UnionType ?? ResolveAlias(original) as UnionType) is not {} union) return;
        bool Matches(LuaType branch)
        {
            if(ResolveAlias(branch) is ObjectType obj && obj.Fields.FirstOrDefault(f=>Equals(FieldKey(f),key)) is {} entry)
                return Possible(entry.Constant is {} value ? new LiteralType(value) : entry.ValueType);
            var field=ClassMembers.Resolve(branch,n=>_globals?.FindClass(n)??_classByName.GetValueOrDefault(n),FindTypeAlias).FirstOrDefault(f=>f.Name==key);
            if (field==null) return !RejectsField(branch,key) || Possible(LuaType.Nil);
            return Possible(ResolveAlias(field.Type)) || field.Optional && Possible(LuaType.Nil);
        }
        var kept=union.Types.Where(Matches).ToArray();
        if(kept.Length==union.Types.Count) return;
        state[owner]=LuaType.UnionOf(kept);
        if (kept.Length!=1 || MemberIdentity(receiver) is not {} root) return;
        foreach(var member in ClassMembers.Resolve(kept[0],n=>_globals?.FindClass(n)??_classByName.GetValueOrDefault(n),FindTypeAlias))
        {
            var id=(root.root,root.path+"."+member.Name);
            if(!state.MemberCasts.TryGetValue(id,out var narrowed) || MayBeNil(narrowed)) continue;
            var present=IteratedValue(member.Type);
            if(TypeCheck.IsAssignable(narrowed,present)) state.MemberCasts[id]=present;
        }
    }

    private void RefineGuardCall(SyntaxNode call,State state,bool truth)
    {
        if(Operands(call).FirstOrDefault() is not {} prefix || call.FirstChild(CallArgList) is not {} list) return;
        var args=Operands(list).ToArray();
        var callable=BranchValue(prefix,state);
        // The TypeGuard<T> alias is boolean at runtime, but its original return annotation carries the predicate.
        if(prefix.SyntaxKind==NameExpr && (VisibleDeclaration(prefix) ?? _globals?.FindValue(prefix.NameText())) is {} guardSymbol &&
           state.GetValueOrDefault(guardSymbol,guardSymbol.Type) is FunctionType raw &&
           raw.DeclaredReturns.FirstOrDefault() is GenericType {Base:NamedType {Name:"TypeGuard"}}) callable=raw;
        var receiver=prefix.SyntaxKind==IndexExpr && prefix.FirstToken(LuaTokenKind.TkColon)!=null ? Operands(prefix).FirstOrDefault() : null;
        if(receiver!=null && IndexKey(prefix) is {} method && TableIdentity(receiver,state) is int id &&
           state.Methods.TryGetValue((id,method),out var implementation) && implementation.Signature?.ReturnCasts.Length>0)
            callable=implementation.Signature;
        if(callable is FunctionType {ReturnCasts.Length:>0} signature)
        {
            var supplied=receiver==null?args:args.Prepend(receiver).ToArray();
            foreach(var cast in signature.ReturnCasts)
            {
                var position=signature.Params.ToList().FindIndex(p=>p.Name==cast.Parameter);
                if(position<0 || supplied.ElementAtOrDefault(position) is not {SyntaxKind:NameExpr} site || VisibleDeclaration(site) is not {} symbol) continue;
                if(truth || cast.Negative!=null)
                    state[symbol]=ApplyCast(state.GetValueOrDefault(symbol,symbol.Type),truth?cast.Positive:cast.Negative,truth?cast.TrueMode:cast.FalseMode);
                else if(cast.TrueMode==0)
                {
                    var old=BranchValue(site,state);
                    LuaType[] branches=old switch { UnionType u=>u.Types.ToArray(), NullableType q=>[q.Inner,LuaType.Nil], _=>[old] };
                    var kept=branches.Where(t=>!TypeCheck.IsAssignable(cast.Positive,t)).ToArray();
                    if(kept.Length>0 && kept.Length<branches.Length) state[symbol]=LuaType.UnionOf(kept);
                }
            }
            return;
        }
        if(args.FirstOrDefault() is not {} subject) return;
        if(callable is NullableType nullable) callable=nullable.Inner;
        if(callable is not FunctionType fn || fn.Returns.FirstOrDefault() is not GenericType { Base:NamedType {Name:"TypeGuard"}, Args.Count:1 } guard) return;
        var target=guard.Args[0];
        if (target is GenericType or ConditionalType && fn.ConstParameters.Count>0)
        {
            var constants=new Dictionary<string,LuaType>();
            foreach (var (parameter,argument) in fn.Params.Zip(args))
                if (parameter.Type is NamedType slot && fn.ConstParameters.Contains(slot.Name) && LiteralKey(argument) is {} literal)
                    constants[slot.Name]=new LiteralType(literal);
            if (constants.Count>0) target=ResolveAlias(ClassMembers.Replace(target,constants));
        }
        if(target is NamedType generic && fn.TypeParameters.ContainsKey(generic.Name))
        {
            var typeNames=args.Skip(1).Where((a,i)=>i+1<fn.Params.Count && fn.Params[i+1].Type.Equals(LuaType.String))
                .Select(LiteralKey).OfType<string>().ToArray();
            if(typeNames.Length!=1) return;
            target=LuaType.Named(typeNames[0]);
        }
        if(subject.SyntaxKind==IndexExpr && MemberIdentity(subject) is {root:>=0} member)
        {
            state.MemberCasts[member]=truth?target:ApplyCast(BranchValue(subject,state),target,-1);
            return;
        }
        if(subject.SyntaxKind!=NameExpr || VisibleDeclaration(subject) is not {} variable) return;
        if(truth) state[variable]=target;
        else if(BranchValue(subject,state) is UnionType union)
        {
            var remaining=union.Types.Where(t=>!TypeCheck.IsAssignable(target,t)).ToArray();
            if(remaining.Length>0) state[variable]=LuaType.UnionOf(remaining);
        }
    }
}
