using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    internal FunctionType CallTarget(LuaType type, SyntaxNode target)
    {
        type = UnwrapModule(type);
        if (type is NullableType optional) type = optional.Inner;
        if (type is IntersectionType intersection)
        {
            var signatures=intersection.Types.Select(t=>t is NamedType or GenericType ? ClassCall(t,null,intersection) ?? CallTarget(t,null) : CallTarget(t,null)).OfType<FunctionType>().ToArray();
            if(signatures.Length<2) return signatures.FirstOrDefault();
            var primary=signatures[^1];
            if(signatures.All(f=>f.TypeParameters.Count==0 && f.Overloads.Count==0 && f.Params.Select(p=>(p.Type,p.Optional,p.Vararg)).SequenceEqual(primary.Params.Select(p=>(p.Type,p.Optional,p.Vararg)))))
                return new FunctionType(primary.Params,primary.Returns) { UnionBranches=signatures };
            return new FunctionType(primary.Params,primary.DeclaredReturns,primary.Async)
            {
                Overloads=signatures.SkipLast(1).SelectMany(f=>f.Overloads.Append(f)).Concat(primary.Overloads).ToArray(),
                TypeParameters=primary.TypeParameters, GenericDefaults=primary.GenericDefaults,
                ReturnRows=primary.ReturnRows, ReturnCasts=primary.ReturnCasts, ReceiverResult=primary.ReceiverResult,
                NoDiscardMessage=primary.NoDiscardMessage, IsCFunctionPointer=primary.IsCFunctionPointer,
                UnionBranches=primary.UnionBranches
            };
        }
        if (type is UnionType union)
        {
            var branches = union.Types.Select(part => CallTarget(part,null)).OfType<FunctionType>().ToArray();
            if (branches.Length < 2) return branches.FirstOrDefault();
            return new FunctionType(branches[0].Params,branches[0].Returns) { UnionBranches = branches };
        }
        return type as FunctionType ?? (type as ObjectType)?.CallSignature ??
               StdLib.ConstructorOf(type) ?? ClassCall(type,target);
    }

    private FunctionType ClassCall(LuaType type, SyntaxNode target, LuaType receiver = null)
    {
        var name = type is NamedType or GenericType ? ClassMembers.Name(type) : target == null ? null : ReceiverClassName(target);
        if (name == null || (_classByName.GetValueOrDefault(name) ?? _globals?.FindClass(name)) is not { } cls) return null;
        var signatures = cls.Operators.Where(op => op.Name == "call")
            .Select(op => op.Operand as FunctionType ?? new FunctionType(
                op.Operand == null ? [] : [new FunctionParam("value", op.Operand)], [op.Result])).ToArray();
        if (signatures.Length == 0 && cls.Constructor is {} options && cls.Fields.LastOrDefault(f=>f.Name==options.Name)?.Type is FunctionType init)
        {
            var skip=options.StripSelf && init.Params.FirstOrDefault()?.Name=="self" ? 1 : 0;
            var useDoc=options.ReturnMode==ConstructorReturnMode.Doc || options.ReturnMode==ConstructorReturnMode.Default && init.DeclaredReturns.Count>0;
            signatures=[new FunctionType(init.Params.Skip(skip).ToArray(),useDoc ? init.DeclaredReturns : [new NamedType("self")])
                { TypeParameters=init.TypeParameters, GenericDefaults=init.GenericDefaults, ConstParameters=init.ConstParameters }];
        }
        if (signatures.Length == 0) return null;
        var fixedArgs = type is GenericType g ? cls.Generics.Zip(g.Args).ToDictionary(p=>p.First,p=>p.Second) : new Dictionary<string,LuaType>();
        LuaType self = new NamedType(name);
        if (cls.Generics.Count != 0) self = new GenericType(self,cls.Generics.Select(k=>fixedArgs.GetValueOrDefault(k,new NamedType(k))).ToArray());
        fixedArgs["self"] = receiver ?? self;
        FunctionType Bind(FunctionType template, FunctionType[] alternatives)
        {
            var fn = (FunctionType)ClassMembers.Replace(template,fixedArgs);
            var bounds = new Dictionary<string,LuaType>();
            var defaults = new Dictionary<string,LuaType>();
            foreach (var key in cls.Generics)
            {
                if (fixedArgs.ContainsKey(key) || fn.TypeParameters.ContainsKey(key)) continue;
                bounds[key] = ClassMembers.Replace(cls.GenericBounds.GetValueOrDefault(key,LuaType.Unknown),fixedArgs);
                if (cls.GenericDefaults.TryGetValue(key,out var fallback)) defaults[key] = ClassMembers.Replace(fallback,fixedArgs);
            }
            foreach (var pair in fn.TypeParameters) bounds[pair.Key] = pair.Value;
            foreach (var pair in fn.GenericDefaults) defaults[pair.Key] = pair.Value;
            return new FunctionType(fn.Params, fn.DeclaredReturns, fn.Async)
            {
                TypeParameters = bounds, GenericDefaults = defaults, Overloads = alternatives,
                ReturnRows = fn.ReturnRows, NoDiscardMessage = fn.NoDiscardMessage, ReceiverResult = fn.ReceiverResult
            };
        }
        return Bind(signatures[^1],signatures.SkipLast(1).Select(f=>Bind(f,[])).ToArray());
    }

    internal FunctionType Instantiate(FunctionType fn, SyntaxNode call, Scope scope, List<FunctionType> choices = null)
    {
        if (SpecialLibraryCall(fn,call,scope) is { } specialized)
        {
            choices?.Add(specialized);
            return specialized;
        }
        if (_cdefs.Count > 0 && ReferenceEquals(fn, StdLib.FfiMember("load")) && fn.Returns[0] is ObjectType ns)
        {
            var declarations = DeclarationsAt(call.Start);
            var exports = declarations.Symbols.Where(p => p.Value is FunctionType || declarations.ExternalData.Contains(p.Key)).ToArray();
            var fields = exports.Select(p => new ObjectField(p.Key,p.Value)).Concat(ns.Fields).ToArray();
            var library = new ObjectType(fields) { LibrarySites = exports.ToDictionary(p => p.Key,p => declarations.SymbolSites[p.Key]) };
            var loaded = new FunctionType(fn.Params, [library]) { NoDiscardMessage = fn.NoDiscardMessage };
            choices?.Add(loaded);
            return loaded;
        }
        if (ReferenceEquals(fn, StdLib.FfiMember("metatype")) && call.FirstChild(LuaSyntaxKind.CallArgList) is { } metaArgs &&
            Operands(metaArgs).ToArray() is [var specNode, _] &&
            (FfiSpec(specNode) is string specName ? DeclarationsAt(call.Start).Resolve(specName) :
                (InferExpr(specNode, scope) as CConstructor)?.Instance) is CRecord data)
        {
            var prototype = InferMetatable(call, scope) as ObjectType;
            var typed = new FunctionType(fn.Params, [new CConstructor(data.WithPrototype(prototype))]);
            choices?.Add(typed);
            return typed;
        }
        if ((ReferenceEquals(fn, StdLib.FfiMember("new")) || ReferenceEquals(fn, StdLib.FfiMember("cast")) ||
             ReferenceEquals(fn, StdLib.FfiMember("typeof"))) && call.FirstChild(LuaSyntaxKind.CallArgList) is { } ffiArgs &&
            Operands(ffiArgs).FirstOrDefault() is { } firstType &&
            ResolveFfiInstance(firstType,ffiArgs,call.Start,scope,ReferenceEquals(fn,StdLib.FfiMember("typeof"))) is LuaType record &&
            record is CRecord or CSequence or FunctionType &&
            !(ReferenceEquals(fn, StdLib.FfiMember("typeof")) && FfiSpec(firstType) is string spec && spec.Contains("[?]", StringComparison.Ordinal)))
        {
            var instance = new FunctionType(fn.Params, [ReferenceEquals(fn, StdLib.FfiMember("typeof")) ? new CConstructor(record) : record])
                { NoDiscardMessage = fn.NoDiscardMessage };
            choices?.Add(instance);
            return instance;
        }
        if (GlobalCallSignature(fn, call, scope, choices == null) is { } global)
        {
            choices?.Add(global);
            return global;
        }
        if (StdLib.IsBufferGet(fn))
        {
            var slots = ArgumentSlots(call, scope, out var unbounded);
            if (!unbounded)
            {
                var get = new FunctionType(fn.Params, Enumerable.Repeat<LuaType>(LuaType.String, Math.Max(1, slots.Length - 1)).ToArray());
                choices?.Add(get);
                return get;
            }
        }
        if (ReferenceEquals(fn, StdLib.FindMember("coroutine", "wrap")) &&
            ArgumentSlots(call, scope, out _) is [{ Type: FunctionType callback }])
        {
            var fallback = (FunctionType)fn.Returns[0];
            var wrapped = new FunctionType(callback.Params, callback.Returns.Count == 0 || callback.Async
                ? fallback.Returns : callback.Returns)
            {
                TypeParameters = callback.TypeParameters, GenericDefaults = callback.GenericDefaults
            };
            var factory = new FunctionType(fn.Params, [wrapped]);
            choices?.Add(factory);
            return factory;
        }
        if ((BinaryFormatSignature(fn, call, choices == null) ?? PatternSignature(fn, call)) is { } binary)
        {
            choices?.Add(binary);
            return binary;
        }
        if (ReferenceEquals(fn, StdLib.FindMember("io", "read")) || ReferenceEquals(fn, StdLib.FindMember("file", "read")))
        {
            var slots = ArgumentSlots(call, scope, out var unbounded);
            int start = fn.Params[0].Name == "self" ? 1 : 0;
            if (!unbounded && slots.Length >= start)
            {
                var results = new List<LuaType>();
                if (slots.Length == start) results.Add(new NullableType(LuaType.String));
                foreach (var slot in slots.Skip(start))
                {
                    results.Add(LiteralKey(slot.Site) switch
                    {
                        "n" or "*n" => new NullableType(LuaType.Number),
                        "a" or "*a" => LuaType.String,
                        "l" or "*l" or "L" or "*L" or long => new NullableType(LuaType.String),
                        _ => LuaType.Any
                    });
                }
                var read = new FunctionType(fn.Params, results);
                choices?.Add(read);
                return read;
            }
        }
        if (fn.Overloads.Count == 0 && fn.UnionBranches.Count == 0)
        {
            var single = BindCandidate(fn, call, scope, choices == null);
            choices?.Add(single);
            return single;
        }
        var args = ArgumentSlots(call, scope, out var open);
        return SelectCallable(fn,args,open,choices,(candidate,report,mismatch) => BindCandidate(candidate,call,scope,report,mismatch));
    }

    private FunctionType SelectCallable(FunctionType fn, CallSlot[] args, bool open, List<FunctionType> choices,
        Func<FunctionType,bool,Action,FunctionType> bind, bool forwardedCall = false)
    {
        var actual = args.Select(a => a.Type).ToArray();
        var ambiguous = forwardedCall && actual.Any(t => t.Equals(LuaType.Unknown));
        var best = fn;
        var bestRank = (int.MaxValue, int.MaxValue, int.MaxValue);
        var winners = new List<FunctionType>();
        var branches = fn.UnionBranches.Count > 0 ? fn.UnionBranches : [fn];
        // Unknown forwarded slots cannot distinguish equally ranked overloads.
        var groups = ambiguous ? branches.SelectMany(b => b.Overloads.Append(b)) : branches;
        foreach (var branch in groups)
        {
        var branchRank = (int.MaxValue,int.MaxValue,int.MaxValue);
        FunctionType template = null, selected = null;
        foreach (var candidate in ambiguous ? Enumerable.Repeat(branch,1) : branch.Overloads.Append(branch))
        {
            int constraintErrors = 0;
            var resolved = bind(candidate, false, () => constraintErrors++);
            choices?.Add(resolved);
            var ps = resolved.Params;
            var variadic = ps.Count > 0 && IsRest(ps[^1]);
            int minimum = ps.ToList().FindLastIndex(RequiredParameter) + 1;
            int missing = open ? 0 : Math.Max(0, minimum - args.Length);
            int excess = variadic ? 0 : Math.Max(0, args.Length - ps.Count);
            // Equal distances prefer missing arguments over redundant ones.
            int arity = 2 * (missing + excess) + (excess > 0 ? 1 : 0);
            int errors = 0, cost = variadic ? 2 : Math.Max(0, ps.Count - args.Length);
            for (int i = 0; i < args.Length && (i < ps.Count || variadic); ++i)
            {
                var target = ps[Math.Min(i, ps.Count - 1)].Type;
                if (target is VariadicType rest) target = rest.Inner;
                if (target is LiteralType literal && LiteralKey(args[i].Site) is { } key)
                {
                    if (!Equals(key,literal.Value)) errors++;
                    else cost--;
                    continue;
                }
                if (!SatisfiesBound(target,actual[i])) errors++;
                else if (target == LuaType.Unknown || target == LuaType.Any) cost += 8;
                else if (!target.Equals(actual[i])) cost += 2;
                if (candidate.Params[Math.Min(i, ps.Count - 1)].Type is NamedType n && candidate.TypeParameters.ContainsKey(n.Name))
                {
                    // A bare generic can absorb a callback as a value. Prefer a compatible
                    // callback contract, even when the contract accepts a variadic tail.
                    cost += actual[i] is FunctionType && branch.Params.ElementAtOrDefault(i)?.Type is FunctionType ? 6 : 1;
                }
            }
            var rank = (arity, errors + constraintErrors, cost);
            if (rank.CompareTo(branchRank) >= 0) continue;
            branchRank = rank;
            template = candidate;
            selected = resolved;
        }
        if (branchRank.CompareTo(bestRank) < 0)
        {
            bestRank = branchRank;
            best = choices == null ? template : selected;
            winners.Clear();
        }
        if (branchRank == bestRank) winners.Add(selected);
        }
        // Signature help needs the original selected candidate. Only merge successful
        // branches for inference, never competing overloads of the same function.
        if (choices != null) return best;
        if (forwardedCall && (bestRank.Item1 != 0 || bestRank.Item2 != 0))
            return new FunctionType(fn.Params,[LuaType.Unknown]);
        var result = bind(best,true,null);
        if (winners.Count < 2 || bestRank.Item1 != 0 || bestRank.Item2 != 0) return result;
        // Keep correlated slots together until the caller projects or narrows them.
        var rows = winners.SelectMany(w => w.ReturnRows.Length == 0
            ? new[] { w.DeclaredReturns.ToArray() } : w.ReturnRows).ToArray();
        var declared = winners.Any(w => w.ReturnRows.Length != 0)
            ? Enumerable.Range(0, winners.Max(w => w.Returns.Count))
                .Select(i => LuaType.UnionOf(winners.Select(w => FunctionType.SlotAt(w.Returns, i)).ToArray())).ToArray()
            : Array.Empty<LuaType>();
        return new FunctionType(result.Params, declared, winners.Any(w => w.Async))
        {
            ReturnRows = rows, NoDiscardMessage = result.NoDiscardMessage
        };
    }

    private FunctionType BindCandidate(FunctionType fn, SyntaxNode call, Scope scope, bool report, Action onMismatch = null)
    {
        if (fn.TypeParameters.Count == 0 && !HasPackOperator(fn)) return fn;
        var args = call.FirstChild(LuaSyntaxKind.CallArgList);
        var callee = Operands(call).FirstOrDefault();
        // Only the comment between this callee and its own argument list applies.
        var explicitTypes = call.ChildrenOfKind(LuaSyntaxKind.Comment)
            .Where(n=>n.Start >= callee?.End && n.Range.End <= args?.Start).Select(n=>n.FirstChild(LuaSyntaxKind.DocTagCallGeneric))
            .LastOrDefault(n=>n != null)?.FirstChild(LuaSyntaxKind.DocTypeList)?.ChildNodes().ToArray();
        return BindSlots(fn,ArgumentSlots(call,scope,out _,retainTail:true),report,explicitTypes,onMismatch);
    }

    private IEnumerable<GenericType> AncestorInstances(LuaType value,GenericType target) =>
        ClassMembers.Instances(value,ClassMembers.Name(target),n=>_classByName.GetValueOrDefault(n) ?? _globals?.FindClass(n),FindTypeAlias);

    private bool SatisfiesBound(LuaType bound,LuaType value)
    {
        if (TypeCheck.IsAssignable(bound,value)) return true;
        if (value is UnionType actual) return actual.Types.All(t=>SatisfiesBound(bound,t));
        if (bound is UnionType alternatives) return alternatives.Types.Any(t=>SatisfiesBound(t,value));
        if (bound is IntersectionType required) return required.Types.All(t=>SatisfiesBound(t,value));
        if (bound is GenericType generic)
            return AncestorInstances(value,generic).Any(instance=>TypeCheck.IsAssignable(generic,instance));
        return bound is NamedType parent && value is NamedType or GenericType &&
            Hierarchy(ClassMembers.Name(value)).Any(c=>c.Name==parent.Name);
    }

    private static bool HasPackOperator(FunctionType fn) => fn.DeclaredReturns.Concat(fn.ReturnRows.SelectMany(row=>row))
        .Any(t=>t is GenericType { Base:NamedType { Name:"std.Select" or "std.Unpack" } });

    private static IEnumerable<LuaType> UnpackResult(LuaType source, long start)
    {
        switch (source)
        {
            case TupleType tuple:
                if (start > tuple.Elements.Count + 1L) return [LuaType.Unknown];
                // The upstream operator keeps the original tuple at exactly length + 1.
                return start > 1 && start <= tuple.Elements.Count ? tuple.Elements.Skip((int)start-1) : tuple.Elements;
            case ArrayType array: return [new VariadicType(LuaType.UnionOf(array.Element,LuaType.Nil))];
            case GenericType table when table.Base.DisplayName=="table" && table.Args.Count==2:
                return [new VariadicType(LuaType.UnionOf(table.Args[1],LuaType.Nil))];
            case ObjectType obj:
                var result=new List<LuaType>();
                for(long i=1;i<10;i++)
                {
                    var fields=obj.Fields.Where(f=>Equals(FieldKey(f),i)).Select(f=>f.Constant is {} c ? new LiteralType(c) : f.ValueType).ToArray();
                    if(fields.Length==0) break;
                    result.Add(LuaType.UnionOf(fields));
                }
                return result;
            default: return [LuaType.Unknown];
        }
    }

    private FunctionType BindSlots(FunctionType fn, CallSlot[] args, bool report, SyntaxNode[] explicitTypes = null, Action onMismatch = null)
    {
        if (fn.TypeParameters.Count == 0 && !HasPackOperator(fn)) return fn;
        var bindings = new Dictionary<string, LuaType>();
        var sites = new Dictionary<string, SyntaxNode>();
        var fixedSlots = new HashSet<string>();
        var returnPacks = new Dictionary<string,LuaType[]>();
        var parameterPacks = new Dictionary<string,FunctionParam[]>();
        if (fn.Params.LastOrDefault()?.Type is VariadicType { Inner:NamedType input } && fn.TypeParameters.ContainsKey(input.Name) &&
            fn.DeclaredReturns.OfType<FunctionType>().Any(f=>f.Params.Any(p=>p.Type is VariadicType {Inner:NamedType slot} && slot.Name==input.Name)))
            parameterPacks[input.Name]=args.Skip(fn.Params.Count-1).Select((a,i)=>new FunctionParam($"arg{i+1}",a.Type,false,a.Type is VariadicType)).ToArray();
        // Keep heterogeneous argument packs positional when directly returned.
        // Scalar uses of T still use the ordinary inferred union.
        if (fn.Params.LastOrDefault() is { Type: VariadicType { Inner: NamedType inputPack } } &&
            fn.TypeParameters.ContainsKey(inputPack.Name) &&
            (fn.DeclaredReturns is [NamedType directPack] && directPack.Name==inputPack.Name ||
             fn.DeclaredReturns.LastOrDefault() is VariadicType { Inner: NamedType outputPack } && outputPack.Name == inputPack.Name ||
             fn.ReturnRows.Any(row => row.LastOrDefault() is VariadicType { Inner: NamedType tail } && tail.Name == inputPack.Name)))
        {
            var offset = fn.Params.Count - 1;
            returnPacks[inputPack.Name] = offset >= args.Length && args.LastOrDefault().Type is VariadicType openInput
                ? [openInput] : args.Skip(offset).Select(arg => !fn.ConstParameters.Contains(inputPack.Name) && arg.Site?.Parent?.Parent?.Parent?.SyntaxKind==LuaSyntaxKind.AssignStat && arg.Type is LiteralType { Value:bool } ? LuaType.Boolean : arg.Type).ToArray();
        }
        void MatchReturns(FunctionType pattern,IReadOnlyList<LuaType> supplied,SyntaxNode site)
        {
            int fixedCount = pattern.Returns.Count;
            if (pattern.Returns.LastOrDefault() is VariadicType { Inner: NamedType pack } &&
                fn.TypeParameters.ContainsKey(pack.Name) && !fixedSlots.Contains(pack.Name))
            {
                fixedCount--;
                var tail = supplied.Skip(fixedCount).ToArray();
                if (tail.Length == 0 && supplied.LastOrDefault() is VariadicType repeated) tail = [repeated];
                if (returnPacks.TryGetValue(pack.Name,out var prior))
                {
                    var merged = MergeReturns([prior.Select(t => (t, (int?)null)).ToArray(),
                        tail.Select(t => (t, (int?)null)).ToArray()]);
                    tail = merged.Select(item => item.Type).ToArray();
                }
                if (pattern.Async && tail is [var single] && single is not VariadicType)
                    tail = [new VariadicType(single)];
                returnPacks[pack.Name] = tail;
            }
            for (int j = 0; j < fixedCount; j++)
            {
                if (j >= supplied.Count && supplied.LastOrDefault() is not VariadicType &&
                    site?.SyntaxKind is not (LuaSyntaxKind.ReturnStat or LuaSyntaxKind.Block)) break;
                Match(pattern.Returns[j], FunctionType.SlotAt(supplied, j), site);
            }
        }
        if (explicitTypes != null)
            foreach (var (name,node) in fn.TypeParameters.Keys.Zip(explicitTypes))
            {
                bindings[name] = ResolveAlias(DocTypeBinder.Bind(node));
                sites[name] = node;
                fixedSlots.Add(name);
                returnPacks.Remove(name);
            }
        var matchingAliases=new HashSet<string>(StringComparer.Ordinal);
        void Match(LuaType pattern, LuaType actual, SyntaxNode site, bool callbackSuffix=false)
        {
            if (actual == LuaType.Unknown) return;
            // Substitute alias formals before binding function slots, including Id<T> = T.
            if(pattern is GenericType {Base:NamedType aliasName} aliasPattern &&
                FindTypeAlias(aliasName.Name) is {} alias && alias.Generics.Count>=aliasPattern.Args.Count &&
                matchingAliases.Add(aliasName.Name))
            {
                try
                {
                    var map=alias.Generics.Zip(aliasPattern.Args).ToDictionary(p=>p.First,p=>p.Second);
                    ClassMembers.FillGenericDefaults(alias.Generics,alias.GenericDefaults,map);
                    if(map.Count==alias.Generics.Count)
                    {
                        Match(ClassMembers.Replace(alias.Type,map),actual,site,callbackSuffix);
                        return;
                    }
                }
                finally { matchingAliases.Remove(aliasName.Name); }
            }
            // Packed arrays carry metadata (e.g. n) in a separate intersection component.
            if (actual is IntersectionType packed && (pattern is ArrayType || pattern is GenericType mapPattern && mapPattern.Base.Equals(LuaType.Table)))
            {
                var sequences=packed.Types.Where(t=>t is ArrayType or TupleType || t is GenericType map && map.Base.Equals(LuaType.Table)).ToArray();
                if(sequences.Length!=0)
                {
                    foreach(var sequencePart in sequences) Match(pattern,sequencePart,site,callbackSuffix);
                    return;
                }
            }
            switch (pattern)
            {
                case NamedType n when fn.TypeParameters.ContainsKey(n.Name) && !fixedSlots.Contains(n.Name):
                    if (fn.ConstParameters.Contains(n.Name) && site?.SyntaxKind == LuaSyntaxKind.LiteralExpr && LiteralKey(site) is {} constant)
                        actual = new LiteralType(constant);
                    // A previously inferred nominal generic constrains subsequent derived instances.
                    // Do not widen Holder<string> to a union with a conflicting Holder<number>.
                    if(bindings.GetValueOrDefault(n.Name) is GenericType prior && !prior.Base.Equals(LuaType.Table) &&
                        actual is NamedType or GenericType && ClassMembers.Name(actual)!=ClassMembers.Name(prior) &&
                        AncestorInstances(actual,prior).Any()) break;
                    bindings[n.Name] = bindings.TryGetValue(n.Name, out var old) && !old.Equals(actual) ? LuaType.UnionOf(old, actual) : actual;
                    sites[n.Name] = site;
                    break;
                case ObjectType patternObject when actual is ObjectType suppliedObject:
                    foreach (var field in patternObject.Fields)
                    {
                        if (FieldKey(field) is not { } key) continue;
                        var suppliedField=suppliedObject.Fields.LastOrDefault(f=>Equals(FieldKey(f),key));
                        if (suppliedField!=null) Match(field.ValueType,suppliedField.ValueType,site);
                    }
                    break;
                case ArrayType a when actual is TupleType elements:
                    foreach (var element in elements.Elements) Match(a.Element, element, site);
                    break;
                case ArrayType a when actual is ArrayType b: Match(a.Element,b.Element,site); break;
                case ArrayType a when actual is ObjectType sequence:
                    Match(a.Element, TableIteration(sequence, true)[1], site);
                    break;
                case GenericType g when g.Base.DisplayName == "table" && g.Args.Count == 2 && actual is TupleType tupleMap:
                    Match(g.Args[0],LuaType.Integer,site);
                    foreach(var element in tupleMap.Elements) Match(g.Args[1],element,site);
                    break;
                case GenericType g when g.Base.DisplayName == "table" && g.Args.Count == 2 && actual is ObjectType or ArrayType:
                    var fields = TableIteration(actual, false);
                    Match(g.Args[0], fields[0], site);
                    Match(g.Args[1], fields[1], site);
                    break;
                case UnionType options when actual is UnionType given:
                    foreach(var alternative in given.Types)
                    {
                        var chosen=options.Types.FirstOrDefault(t=>t is ArrayType && alternative is ArrayType ||
                            t is GenericType generic && alternative is GenericType concrete && generic.Base.Equals(concrete.Base)) ??
                            options.Types.FirstOrDefault(t=>t is NamedType variable && fn.TypeParameters.ContainsKey(variable.Name));
                        if (chosen!=null) Match(chosen,alternative,site);
                    }
                    break;
                case NullableType q when actual is UnionType nullableUnion:
                    foreach (var member in nullableUnion.Types.Where(member => !member.Equals(LuaType.Nil))) Match(q.Inner, member, site);
                    break;
                case NullableType q when actual != LuaType.Nil: Match(q.Inner,actual is NullableType t ? t.Inner : actual,site); break;
                case GenericType or ArrayType or ObjectType or TupleType or FunctionType when actual is UnionType alternatives:
                    foreach (var alternative in alternatives.Types) Match(pattern,alternative,site);
                    break;
                case GenericType g when actual is GenericType h && g.Base.Equals(h.Base):
                    foreach (var (p,v) in g.Args.Zip(h.Args)) Match(p,v,site);
                    break;
                case GenericType ancestor when actual is NamedType or GenericType or IntersectionType:
                    // Check fixed arguments before any inference from this inheritance path.
                    var wildcards = fn.TypeParameters.Keys.ToDictionary(key => key,
                        key => fixedSlots.Contains(key) ? bindings[key] : LuaType.Unknown);
                    var filters = ancestor.Args.Select(arg => ClassMembers.Replace(arg,wildcards)).ToArray();
                    foreach (var instance in AncestorInstances(actual,ancestor))
                    {
                        if (filters.Length != instance.Args.Count ||
                            !filters.Zip(instance.Args).All(pair => SatisfiesBound(pair.First,pair.Second))) continue;
                        foreach (var (expected,suppliedArg) in ancestor.Args.Zip(instance.Args)) Match(expected,suppliedArg,site);
                    }
                    break;
                case FunctionType f when actual is FunctionType callback:
                    // A pack before a fixed callback suffix consumes only the middle slots.
                    int split = f.Params.ToList().FindIndex(p => p.Type is VariadicType { Inner: NamedType n } && fn.TypeParameters.ContainsKey(n.Name) && !fixedSlots.Contains(n.Name));
                    if (split==0 && f.Params.Count==2 && f.Params[0].Type is VariadicType {Inner:NamedType firstPack} &&
                        f.Params[1].Type is VariadicType {Inner:NamedType lastPack} && fn.TypeParameters.ContainsKey(lastPack.Name) &&
                        fn.Params.LastOrDefault()?.Type is VariadicType {Inner:NamedType suppliedPack} && suppliedPack.Name==firstPack.Name)
                    {
                        int consumed=Math.Clamp(args.Length-fn.Params.Count+1,0,callback.Params.Count);
                        parameterPacks[firstPack.Name]=callback.Params.Take(consumed).ToArray();
                        parameterPacks[lastPack.Name]=callback.Params.Skip(consumed).ToArray();
                    }
                    else if (split >= 0 && callback.Params.Count >= f.Params.Count - 1 &&
                        (split < f.Params.Count - 1 || fn.DeclaredReturns.OfType<FunctionType>().Any(r=>r.Params.Any(p=>p.Type.Equals(f.Params[split].Type))) ||
                         site?.SyntaxKind != LuaSyntaxKind.ClosureExpr &&
                         (callbackSuffix && fn.DeclaredReturns.Contains(f.Params[split].Type) ||
                          fn.DeclaredReturns.OfType<FunctionType>().Any(r => r.DeclaredReturns.Contains(f.Params[split].Type)))))
                    {
                        int width = callback.Params.Count - f.Params.Count + 1;
                        var slotName = ((NamedType)((VariadicType)f.Params[split].Type).Inner).Name;
                        var captured = callback.Params.Skip(split).Take(width).ToArray();
                        if (site?.SyntaxKind == LuaSyntaxKind.ClosureExpr && site.Parent?.Parent?.Parent is {} owner &&
                            owner.SyntaxKind is LuaSyntaxKind.AssignStat or LuaSyntaxKind.LocalStat)
                        {
                            var docs = FindLeadingDocs(owner).SelectMany(c=>c.ChildrenOfKind(LuaSyntaxKind.DocTagParam)).ToArray();
                            for (int k=0;k<captured.Length;k++)
                            {
                                var param=captured[k];
                                if (!param.Type.Equals(LuaType.Unknown) || param.Name==null) continue;
                                var doc=docs.LastOrDefault(d=>d.FirstToken(LuaTokenKind.TkName)?.Text==param.Name);
                                if (doc?.ChildNodes().LastOrDefault(n=>n.SyntaxKind!=LuaSyntaxKind.DocDescription) is {} annotation)
                                    captured[k]=new FunctionParam(param.Name,DocTypeBinder.Bind(annotation),param.Optional,param.Vararg);
                            }
                        }
                        parameterPacks.TryAdd(slotName,captured);
                        returnPacks.TryAdd(slotName,captured.Select(p=>p.Type).ToArray());
                        for (int j=0;j<f.Params.Count;j++)
                            if (j != split) Match(f.Params[j].Type,callback.Params[j < split ? j : j+width-1].Type,site,callbackSuffix:j>split);
                    }
                    else foreach (var (p,v) in f.Params.Zip(callback.Params)) Match(p.Type,v.Type,site);
                    if (site?.SyntaxKind != LuaSyntaxKind.ClosureExpr || !OwnReturns(site).Any())
                        MatchReturns(f,callback.Returns,site);
                    break;
                case TupleType tuple when actual is TupleType supplied:
                    foreach (var (p,v) in tuple.Elements.Zip(supplied.Elements)) Match(p,v,site);
                    break;
            }
        }
        for (int i = 0; i < args.Length && fn.Params.Count > 0; i++)
        {
            var p = fn.Params[Math.Min(i, fn.Params.Count - 1)];
            if (i >= fn.Params.Count && !IsRest(p)) break;
            if (p.TypeNameSlot?.Split('`') is [var prefixText,var templateName,var suffixText] && fn.TypeParameters.ContainsKey(templateName) &&
                LiteralKey(args[i].Site) is string substitution)
            {
                Match(new NamedType(templateName),new NamedType(prefixText+substitution+suffixText),args[i].Site);
                continue;
            }
            if (p.TypeNameSlot is { } slot && fn.TypeParameters.ContainsKey(slot) &&
                LiteralKey(args[i].Site) is string className && !string.IsNullOrWhiteSpace(className))
            {
                if (report && p.Type is UnionType && LuaType.Named(className) is NamedType && !_classByName.ContainsKey(className) &&
                    _globals?.FindClass(className)==null && FindTypeAlias(className)==null && !_enums.Any(e=>e.Name==className) && _globals?.FindEnum(className)==null)
                    ReportIssue("generic-constraint-mismatch",args[i].Site.Range,$"Unknown type '{className}' for generic parameter '{slot}'.");
                Match(new NamedType(slot),new NamedType(className),args[i].Site);
                continue;
            }
            var actual = args[i].Type;
            if (p.Type is UnionType alternatives && alternatives.Types.Contains(LuaType.String) &&
                alternatives.Types.OfType<NamedType>().FirstOrDefault(t=>fn.TypeParameters.ContainsKey(t.Name)) is {} typeSlot &&
                fn.Params.Any(x=>x.Type is VariadicType { Inner:ConditionalType { ConstructorPattern:true, Subject:NamedType input } } && input.Name==typeSlot.Name))
            {
                var classKey=LiteralKey(args[i].Site) as string ?? ReceiverClassName(args[i].Site);
                if (classKey!=null && ClassCall(new NamedType(classKey),null)!=null)
                {
                    Match(typeSlot,new NamedType(classKey),args[i].Site);
                    continue;
                }
            }
            if (i>=fn.Params.Count && p.Vararg && p.Type is NamedType repeatedSlot && bindings.ContainsKey(repeatedSlot.Name)) continue;
            // Match the declared callback slots before alias expansion erases their public names.
            if (p.Type is FunctionType patternFn && patternFn.Params.Any(x=>x.Type is FunctionType nested && nested.Params.Any(y=>y.Type is VariadicType)) &&
                args[i].Site is { SyntaxKind:LuaSyntaxKind.NameExpr } refSite && VisibleDeclaration(refSite)?.Type is FunctionType declaredFn &&
                actual is FunctionType actualFn && actualFn.Params.Count==declaredFn.Params.Count && ResolveAlias(declaredFn).Equals(actualFn))
                actual=declaredFn;
            if (actual is VariadicType repeated)
            {
                for (var j = i; j < fn.Params.Count; j++)
                    Match(fn.Params[j].Type is VariadicType v ? v.Inner : fn.Params[j].Type, repeated.Inner, args[i].Site);
                if (i >= fn.Params.Count) Match(p.Type is VariadicType vRest ? vRest.Inner : p.Type, repeated.Inner, args[i].Site);
                break;
            }
            // Bind only when the callback's parameter list mirrors the wrapper's trailing arguments.
            if (p.Type is FunctionType callbackPattern && callbackPattern.Params.Count > 0 &&
                i+1+callbackPattern.Params.Count == fn.Params.Count &&
                callbackPattern.Params.Zip(fn.Params.Skip(i+1)).All(pair =>
                    IsRest(pair.First) == IsRest(pair.Second) && pair.First.Type.Equals(pair.Second.Type)) &&
                (actual is FunctionType or UnionType) && CallTarget(actual,null) is { } inner)
            {
                var forwarded = args[(i+1)..];
                actual = inner.Overloads.Count == 0 && inner.UnionBranches.Count == 0
                    ? BindSlots(inner,forwarded,false)
                    : SelectCallable(inner,forwarded.LastOrDefault().Type is VariadicType ? forwarded[..^1] : forwarded,
                        forwarded.LastOrDefault().Type is VariadicType,null,(candidate,_,mismatch) =>
                        BindSlots(candidate,forwarded,false,onMismatch:mismatch),forwardedCall:true);
            }
            if (p.Type is NamedType keyParam && (fn.TypeParameters.GetValueOrDefault(keyParam.Name) is KeyOfType ||
                fn.DeclaredReturns.Any(r=>r is IndexedType { Index:NamedType key } && key.Name==keyParam.Name)) &&
                LiteralKey(args[i].Site) is { } literal) actual = new LiteralType(literal);
            if (actual.Equals(LuaType.Table) && args[i].Site?.SyntaxKind is LuaSyntaxKind.TableObjectExpr or LuaSyntaxKind.TableArrayExpr &&
                (p.Type is ObjectType or ArrayType || fn.Params.Any(param => param.Type is FunctionType) ||
                 fn.DeclaredReturns.Any(r=>r is GenericType { Base:NamedType { Name:"Merge" } } or IndexedType) ||
                 fn.TypeParameters.Values.Any(bound => bound is KeyOfType)))
            {
                var scratch = new State();
                actual = InitializeTable(args[i].Site, scratch, scratch);
            }
            Match(p.Type is VariadicType rest ? rest.Inner : p.Type, actual, args[i].Site);
        }

        // A default can supply callback context without becoming a binding. A later
        // concrete callback result must still take precedence over that default.
        var resolving=new HashSet<string>();
        LuaType ResolveSlot(string name,LuaType bound)
        {
            if (bindings.TryGetValue(name,out var actual)) return actual;
            if (!resolving.Add(name)) return LuaType.Unknown;
            try { return Apply(fn.GenericDefaults.GetValueOrDefault(name,bound)); }
            finally { resolving.Remove(name); }
        }
        object OperandValue(LuaType type)
        {
            if (type is NamedType n && !fixedSlots.Contains(n.Name) && sites.TryGetValue(n.Name,out var site) && site!=null && LiteralKey(site) is {} value)
                return value;
            return (Apply(type) as LiteralType)?.Value;
        }
        IEnumerable<LuaType> ExpandReturn(LuaType t)
        {
            if(t is NamedType scalarPack && fn.DeclaredReturns.Count==1 && fn.Params.LastOrDefault()?.Type is VariadicType {Inner:NamedType packSource} && packSource.Name==scalarPack.Name && returnPacks.TryGetValue(packSource.Name,out var direct)) return direct;
            if(t is VariadicType { Inner:NamedType n } && returnPacks.TryGetValue(n.Name,out var pack)) return pack;
            if (t is VariadicType mappedTail && ResolveAlias(mappedTail.Inner) is MappedType { Keys:KeyOfType { Target:NamedType sourceSlot }, Rename:null } mapping &&
                fn.Params.LastOrDefault()?.Type is VariadicType { Inner:NamedType inputSlot } && inputSlot.Name == sourceSlot.Name &&
                !fixedSlots.Contains(inputSlot.Name))
            {
                var items = args.Skip(fn.Params.Count-1).Select(a=>a.Type).ToArray();
                var tuple = new TupleType(items);
                return items.Select((_,index)=>ResolveAlias(ClassMembers.Replace(mapping.Value,new Dictionary<string,LuaType>
                {
                    [sourceSlot.Name]=tuple, [mapping.Slot]=new LiteralType((long)index+1)
                }))).ToArray();
            }
            if(t is GenericType { Base:NamedType { Name:"std.Unpack" }, Args.Count:>0 } unpack)
            {
                var source=ResolveAlias(Apply(unpack.Args[0]));
                if (fn.Params.FirstOrDefault() is { Name:"self" } receiver && source is TupleType)
                {
                    var instance=args.FirstOrDefault().Type;
                    if (instance is not (NamedType or GenericType)) instance=Apply(receiver.Type);
                    if (_emmyrc.LoadStandardLibrary && args.FirstOrDefault().Site is { SyntaxKind:LuaSyntaxKind.NameExpr } site &&
                        site.NameText()=="table" && VisibleDeclaration(site)==null && _globals?.FindValue("table")==null)
                        instance=new NamedType("tablelib");
                    source=ClassMembers.Replace(source,new Dictionary<string,LuaType> { ["self"]=instance });
                }
                if(unpack.Args[0] is NamedType input && !fixedSlots.Contains(input.Name) && sites.TryGetValue(input.Name,out var table) &&
                    table?.SyntaxKind is LuaSyntaxKind.TableArrayExpr or LuaSyntaxKind.TableObjectExpr)
                {
                    var scratch=new State();
                    source=InitializeTable(table,scratch,scratch);
                    if(table.SyntaxKind==LuaSyntaxKind.TableArrayExpr && source is ObjectType obj)
                        source=new TupleType(obj.Fields.Select(f=>f.Constant is {} c ? new LiteralType(c) : f.ValueType).ToArray());
                }
                var start=unpack.Args.Count>1 ? OperandValue(unpack.Args[1]) : null;
                return UnpackResult(source,start is long i ? i : start is int j ? j : 1);
            }
            if(t is GenericType { Base:NamedType { Name:"std.Select" }, Args.Count:2 } select)
            {
                LuaType[] values=null;
                if(select.Args[0] is VariadicType { Inner:NamedType slot } && !fixedSlots.Contains(slot.Name))
                {
                    if(!returnPacks.TryGetValue(slot.Name,out values) && fn.Params.LastOrDefault()?.Type is VariadicType { Inner:NamedType rest } && rest.Name==slot.Name)
                        values=args.Skip(fn.Params.Count-1).Select(a=>a.Type).ToArray();
                }
                var key=OperandValue(select.Args[1]);
                if(key is string text) return [text=="#" && values!=null && values.LastOrDefault() is not VariadicType ? new LiteralType((long)values.Length) : LuaType.Integer];
                long index=key is long number ? number : key is int small ? small : 0;
                if(index==0) return [LuaType.Unknown];
                if(values==null) return [Apply(select.Args[0]) is VariadicType tail ? tail : new VariadicType(Apply(select.Args[0]))];
                long offset=index<0 ? values.Length+index : index-1;
                return offset>=0 && offset<values.Length ? values.Skip((int)offset) : values;
            }
            return [Apply(t)];
        }
        LuaType Apply(LuaType t) => t switch
        {
            NamedType n when fn.TypeParameters.TryGetValue(n.Name, out var bound) => ResolveSlot(n.Name,bound),
            ConditionalType or MappedType => ResolveAlias(ClassMembers.Replace(t,fn.TypeParameters.ToDictionary(p=>p.Key,p=>ResolveSlot(p.Key,p.Value)))),
            TypeArithmetic op => ResolveAlias(new TypeArithmetic(Apply(op.Left),Apply(op.Right),op.Remove)),
            KeyOfType keys => ResolveAlias(new KeyOfType(Apply(keys.Target))),
            IndexedType access => ResolveAlias(new IndexedType(Apply(access.Target),Apply(access.Index))),
            IntersectionType intersection => new IntersectionType(intersection.Types.Select(Apply).ToArray()),
            ArrayType a => new ArrayType(Apply(a.Element)) { ProvenLength = a.ProvenLength },
            NullableType q => new NullableType(Apply(q.Inner)),
            VariadicType v => new VariadicType(Apply(v.Inner)),
            GenericType g => ResolveAlias(new GenericType(Apply(g.Base),g.Args.Select(Apply).ToArray())),
            UnionType u => LuaType.UnionOf(u.Types.Select(Apply).ToArray()),
            TupleType tuple => new TupleType(tuple.Elements.Select(Apply).ToArray()),
            ObjectType o => ClassMembers.MapChildren(o, Apply),
            FunctionType f when !ReferenceEquals(f, fn) && f.TypeParameters.Count > 0 =>
                ClassMembers.Replace(f, fn.TypeParameters.Where(p => !f.TypeParameters.ContainsKey(p.Key))
                    .ToDictionary(p => p.Key, p => ResolveSlot(p.Key, p.Value))),
            FunctionType f => new FunctionType(f.Params.SelectMany(p => p.Type is VariadicType { Inner: NamedType packName } &&
                parameterPacks.TryGetValue(packName.Name,out var parameters) ? parameters : new[] { new FunctionParam(p.Name,Apply(p.Type),p.Optional,p.Vararg)
                { TypeNameSlot = p.TypeNameSlot } }).ToArray(),f.DeclaredReturns.SelectMany(ExpandReturn).ToArray(),f.Async)
                {
                    ReturnCasts = f.ReturnCasts,
                    ReturnRows = f.ReturnRows.Select(row=>row.SelectMany(ExpandReturn).ToArray()).ToArray(),
                    IsCFunctionPointer = f.IsCFunctionPointer, NoDiscardMessage = f.NoDiscardMessage,
                    ReceiverResult = f.ReceiverResult,
                    Overloads = f.Overloads.Select(o => (FunctionType)Apply(o)).ToArray(),
                    UnionBranches = f.UnionBranches.Select(o => (FunctionType)Apply(o)).ToArray()
                },
            _ => t
        };
        // Resolve callback inputs after all ordinary arguments, even when the callback comes first.
        for (int i = 0; i < Math.Min(args.Length, fn.Params.Count); i++)
        {
            var node = args[i].Site;
            if (node?.SyntaxKind != LuaSyntaxKind.ClosureExpr || fn.Params[i].Type is not FunctionType pattern ||
                node.FirstChild(LuaSyntaxKind.Block) is not { } body) continue;
            var parameters = _root.InnermostAt(node.Start).Symbols.Where(s => s.Kind == SymbolKind.Param)
                .OrderBy(s => s.Range.Start).ToArray();
            var reads = _flowReads;
            try
            {
                _flowReads = new(reads);
                var restIndex = pattern.Params.Count > 0 && IsRest(pattern.Params[^1]) ? pattern.Params.Count - 1 : -1;
                var forwardedPack = restIndex >= 0 && i+2 == fn.Params.Count &&
                    IsRest(fn.Params[i+1]) && pattern.Params[restIndex].Type.Equals(fn.Params[i+1].Type);
                for (int j=0;j<parameters.Length && (restIndex >= 0 || j<pattern.Params.Count);j++)
                {
                    var parameter = parameters[j];
                    if (!parameter.Type.Equals(LuaType.Unknown)) continue;
                    var inRest = restIndex >= 0 && j >= restIndex;
                    var sourceIndex = i + 1 + j - restIndex;
                    var actual = inRest && forwardedPack
                        ? (sourceIndex < args.Length ? args[sourceIndex].Type :
                            args.LastOrDefault().Type is VariadicType openTail ? openTail.Inner : LuaType.Nil)
                        : Apply(pattern.Params[inRest ? restIndex : j].Type);
                    if (inRest && actual is VariadicType tail) actual = tail.Inner;
                    foreach (var use in body.Descendants().Where(n => n.SyntaxKind == LuaSyntaxKind.NameExpr && VisibleDeclaration(n) == parameter))
                        _flowReads[use.Start] = actual;
                }
                var reachable = CallbackPaths(body);
                foreach (var ret in OwnReturns(body).Where(r => reachable.Returns.Contains(r.Start)))
                {
                    var expressions = Operands(ret).ToArray();
                    var values = new List<LuaType>();
                    foreach (var value in expressions)
                    {
                        var scope = _root.InnermostAt(value.Start);
                        // Only an unparenthesized final call expands into multiple slots.
                        if (value == expressions[^1] && value.SyntaxKind == LuaSyntaxKind.CallExpr &&
                            _unpacked.TryGetValue(value.Range, out var evaluated))
                            values.AddRange(evaluated.Select(slot => slot.Type));
                        else if (value == expressions[^1] && value.SyntaxKind == LuaSyntaxKind.CallExpr &&
                            Operands(value).FirstOrDefault() is { } callee &&
                            CallTarget(InferExpr(callee,scope),callee) is { } target &&
                            Instantiate(target,value,scope).Returns is { Count: > 0 } returns)
                            values.AddRange(returns);
                        else values.Add(InferExpr(value,scope));
                    }
                    MatchReturns(pattern,values,ret);
                }
                if (reachable.FallsThrough) MatchReturns(pattern,[],body);
            }
            finally { _flowReads = reads; }
        }
        var completedDefaults = new Dictionary<string, LuaType>(bindings);
        ClassMembers.FillGenericDefaults(fn.TypeParameters.Keys.ToArray(), fn.GenericDefaults, completedDefaults);
        foreach (var name in fn.TypeParameters.Keys)
            if (!bindings.ContainsKey(name) && completedDefaults.TryGetValue(name, out var fallback))
                bindings[name] = Apply(fallback);
        foreach (var (name,value) in bindings)
        {
            var constraint = Apply(fn.TypeParameters[name]);
            if (!sites.TryGetValue(name,out var site) || SatisfiesBound(ResolveAlias(constraint),ResolveAlias(value))) continue;
            onMismatch?.Invoke();
            if (report) ReportIssue("generic-constraint-mismatch",site.Range,$"Type '{value}' does not satisfy constraint '{constraint}' for {name}.");
        }
        return (FunctionType)Apply(fn);
    }
}
