namespace LuaAnalyzer.Analysis;

public static class TypeTraversal
{
    public static IEnumerable<LuaType> WalkTypes(this LuaType root, Func<LuaType,bool> descend=null)
    {
        var stack=new Stack<(LuaType Node,bool Exit)>();
        var ancestors=new HashSet<LuaType>(ReferenceEqualityComparer.Instance);
        stack.Push((root,false));
        while(stack.TryPop(out var frame))
        {
            var node=frame.Node;
            if(node==null) continue;
            if(frame.Exit) { ancestors.Remove(node); continue; }
            if(!ancestors.Add(node)) continue;
            yield return node;
            stack.Push((node,true));
            if(descend!=null && !descend(node)) continue;
            void Push(LuaType t) => stack.Push((t,false));
            void Many(IEnumerable<LuaType> types) { foreach(var t in types.Reverse()) Push(t); }
            switch(node)
            {
                case ArrayType a: Push(a.Element);break;
                case NullableType n: Push(n.Inner);break;
                case VariadicType v: Push(v.Inner);break;
                case UnionType u: Many(u.Types);break;
                case IntersectionType i: Many(i.Types);break;
                case TupleType t: Many(t.Elements);break;
                case GenericType g: Many(g.Args);Push(g.Base);break;
                case ModuleType m: Push(m.ExportType);break;
                case FunctionType f:
                    Many(f.Overloads);Many(f.UnionBranches);Many(f.ReturnRows.SelectMany(r=>r));Many(f.DeclaredReturns);Many(f.Params.Select(p=>p.Type));break;
                case ObjectType o:
                    Push(o.NewIndex);Push(o.CallSignature);
                    foreach(var field in o.Fields.Reverse()) { Push(field.ValueType);Push(field.KeyType); } break;
                case ConditionalType c: Push(c.No);Push(c.Yes);Push(c.Pattern);Push(c.Subject);break;
                case MappedType mapped: Push(mapped.Rename);Push(mapped.Value);Push(mapped.Keys);break;
                case IndexedType x: Push(x.Index);Push(x.Target);break;
                case KeyOfType k: Push(k.Target);break;
                case TypeArithmetic op: Push(op.Right);Push(op.Left);break;
            }
        }
    }
    public static bool ContainsTemplate(this LuaType root,IReadOnlySet<string> slots) =>
        root.WalkTypes().Any(t=>t is InferSlot || t is NamedType n && slots.Contains(n.Name));
    public static LuaType ResultSlot(this LuaType type,int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        if(type is VariadicType v) return v.Inner;
        if(type is UnionType u && u.Types.Any(t=>t is VariadicType))
            return LuaType.UnionOf(u.Types.Select(t=>t.ResultSlot(index)).ToArray());
        return index==0 ? type : LuaType.Nil;
    }
}
