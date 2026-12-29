using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private static LuaType IteratedValue(LuaType type)
    {
        if (type is NullableType optional) return optional.Inner;
        if (type is UnionType union) return LuaType.UnionOf(union.Types.Where(t => !t.Equals(LuaType.Nil)).Select(IteratedValue).ToArray());
        return type;
    }

    private LuaType[] TableIteration(LuaType table, bool sequential)
    {
        var integer = LuaType.Integer;
        if (table.Equals(LuaType.Any)) return [sequential ? integer : LuaType.Any,LuaType.Any];
        if (table is NamedType or GenericType && ClassMembers.Name(table) is {} typeName)
        {
            var indexes=Hierarchy(typeName).SelectMany(c=>c.Indexers).Where(f=>!sequential || f.KeyType?.Equals(integer)==true || f.KeyType is LiteralType {Value:long or int}).ToArray();
            if(indexes.Length>0) return [sequential ? integer : LuaType.UnionOf(indexes.Select(f=>f.KeyType??LuaType.Any).ToArray()),
                LuaType.UnionOf(indexes.Select(f=>IteratedValue(f.ValueType)).ToArray())];
        }
        if (table is ArrayType array) return [integer, IteratedValue(array.Element)];
        if (table is GenericType dict && dict.Base.DisplayName == "table" && dict.Args.Count == 2)
            return [sequential ? integer : dict.Args[0], IteratedValue(dict.Args[1])];
        var keys = new List<LuaType>();
        var values = new List<LuaType>();
        if (table is ObjectType obj)
        {
            if (sequential)
            {
                var slots = obj.Fields.Where(f => FieldKey(f) is long).ToLookup(f => (long)FieldKey(f));
                for (long i = 1; slots[i].LastOrDefault() is { } field && !field.ValueType.Equals(LuaType.Nil); i++)
                    values.Add(IteratedValue(field.ValueType));
                foreach (var field in obj.Fields.Where(f => FieldKey(f) == null && f.KeyType != null && TypeCheck.IsAssignable(f.KeyType, integer)))
                    values.Add(IteratedValue(field.ValueType));
            }
            else
            {
                foreach (var field in obj.Fields)
                {
                    if (field.ValueType.Equals(LuaType.Nil)) continue;
                    if (obj.OwnKeys != null && field.Name != null && !obj.OwnKeys.Contains(field.Name)) continue;
                    if (obj.Metatable != null && FieldKey(field) == null) continue;
                    keys.Add(FieldKey(field) switch { long => integer, bool => LuaType.Boolean, string => LuaType.String, _ => field.KeyType ?? LuaType.Unknown });
                    values.Add(IteratedValue(field.ValueType));
                }
            }
        }
        var key = sequential ? integer : keys.Count == 0 ? LuaType.Unknown : LuaType.UnionOf(keys.ToArray());
        var value = values.Count == 0 ? LuaType.Unknown : values.All(t => t is ObjectType)
            ? JoinTableFields(values.ToArray()) : LuaType.UnionOf(values.ToArray());
        return [key, value];
    }

    private IReadOnlyList<LuaType> IteratorReturns(LuaType step, LuaType status, SyntaxNode site)
    {
        if (step == null) return [];
        var resolved = ResolveAlias(step);
        var fn = CallTarget(resolved,site);
        if (fn == null) return [];
        return status == null ? fn.Returns : BindSlots(fn, [new(site, status)], false).Returns;
    }

    // Keep literal evidence for argument checks without narrowing the public loop variable type.
    private readonly Dictionary<Symbol,LuaType> _iterationLiterals = new();

    private void BindIteration(SyntaxNode loop, State state)
    {
        if (Operands(loop).FirstOrDefault() is not { } iterator) return;
        var scope = _root.InnermostAt(loop.Start);
        var outer = scope.Parent ?? scope;
        LuaType SourceType(SyntaxNode expr) => expr.SyntaxKind is TableObjectExpr or TableArrayExpr
            ? InitializeTable(expr, new State(state), state) : UnwrapModule(InferExpr(expr, outer));
        var status = Operands(loop).ElementAtOrDefault(1);
        LuaType literalValues = null;
        IReadOnlyList<LuaType> types;
        if (iterator.SyntaxKind == NameExpr && iterator.NameText() == "next" && VisibleDeclaration(iterator) == null && status != null)
            types = TableIteration(SourceType(status), false);
        else if (iterator.SyntaxKind == CallExpr && Operands(iterator).FirstOrDefault() is { SyntaxKind: NameExpr } fn &&
            fn.NameText() is "pairs" or "ipairs" && VisibleDeclaration(fn) == null &&
            iterator.FirstChild(CallArgList) is { } args && Operands(args).FirstOrDefault() is { } source)
        {
            var type = SourceType(source);
            if (fn.NameText()=="pairs" && type is NamedType or GenericType &&
                ClassMembers.Resolve(type,n=>_classByName.GetValueOrDefault(n) ?? _globals?.FindClass(n),FindTypeAlias).FirstOrDefault(f=>f.Name=="__pairs")?.Type is FunctionType method &&
                method.Returns.FirstOrDefault() is FunctionType stepFunction)
                types=IteratorReturns(stepFunction,method.Returns.ElementAtOrDefault(1),source);
            else if (fn.NameText() == "pairs" && type is ObjectType { Metatable: ObjectType meta } &&
                meta.Fields.FirstOrDefault(f => f.Name == "__pairs")?.ValueType is FunctionType factory)
            {
                var produced = BindSlots(factory, [new(source, type)], false).Returns;
                types = IteratorReturns(produced.FirstOrDefault(), produced.ElementAtOrDefault(1), source);
            }
            else if(fn.NameText()=="ipairs" && source.SyntaxKind==LuaSyntaxKind.TableArrayExpr && LiteralPairs(source) is {} ordered &&
                source.ChildrenOfKind(LuaSyntaxKind.TableFieldValue).All(f=>LiteralKey(Operands(f).First()) is string))
            {
                literalValues=ordered[1];
                types=[LuaType.Integer,LuaType.String];
            }
            else if(fn.NameText()=="pairs" && LiteralPairs(source) is {} literalPairs) types=literalPairs;
            else types = TableIteration(type, fn.NameText() == "ipairs");
        }
        else
        {
            var step = SourceType(iterator);
            var stateType = status == null ? null : SourceType(status);
            if (status == null && iterator.SyntaxKind == CallExpr && Operands(iterator).FirstOrDefault() is { } target &&
                SourceType(target) is FunctionType factory)
            {
                stateType = Instantiate(factory, iterator, outer).Returns.ElementAtOrDefault(1);
                // The implicit first iterator argument can bind slots not mentioned in the factory parameters.
                if (stateType is GenericType actual && factory.DeclaredReturns.FirstOrDefault() is FunctionType pattern &&
                    pattern.Params.FirstOrDefault()?.Type is GenericType expected && expected.Base.Equals(actual.Base) &&
                    expected.Args.Count==actual.Args.Count && step is FunctionType applied)
                {
                    var slots=new Dictionary<string,LuaType>();
                    for(int i=0;i<expected.Args.Count;i++)
                        if(expected.Args[i] is NamedType key && factory.TypeParameters.ContainsKey(key.Name) &&
                           !factory.Params.Any(p=>p.Type.Equals(key)) && !factory.GenericDefaults.ContainsKey(key.Name))
                            slots[key.Name]=actual.Args[i];
                    if(slots.Count>0)
                    {
                        var returns=applied.DeclaredReturns.ToArray();
                        for(int i=0;i<Math.Min(returns.Length,pattern.DeclaredReturns.Count);i++)
                            if(pattern.DeclaredReturns[i] is NamedType slot && slots.TryGetValue(slot.Name,out var inferred) &&
                                (returns[i].Equals(LuaType.Unknown) || returns[i].Equals(LuaType.Any))) returns[i]=inferred;
                        step=new FunctionType(applied.Params,returns,applied.Async);
                    }
                }
            }
            types = IteratorReturns(step, stateType, status ?? iterator);
        }
        var index = 0;
        foreach (var token in loop.ChildTokens().Where(t => t.TokenKind == LuaTokenKind.TkName))
        {
            var type = types.ElementAtOrDefault(index++) ?? LuaType.Unknown;
            var symbol = scope.Symbols.FirstOrDefault(s => s.Range.Start == token.Start);
            if (symbol == null) continue;
            if (index==2 && literalValues!=null) _iterationLiterals[symbol]=literalValues;
            symbol.Type = IteratedValue(type);
            state[symbol] = symbol.Type;
            state.Tables.Remove(symbol);
            state.ClearChoices(symbol);
            state.KnownConstants.Remove(symbol);
        }
    }
}
