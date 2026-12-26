using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    internal FunctionType CallTarget(LuaType type, SyntaxNode target)
    {
        type = UnwrapModule(type);
        if (type is NullableType optional) type = optional.Inner;
        if (type is UnionType union)
        {
            var branches = union.Types.Select(part => CallTarget(part,null)).OfType<FunctionType>().ToArray();
            if (branches.Length < 2) return branches.FirstOrDefault();
            return new FunctionType(branches[0].Params,branches[0].Returns) { UnionBranches = branches };
        }
        return type as FunctionType ?? (type as ObjectType)?.CallSignature ??
               StdLib.ConstructorOf(type) ?? ClassCall(type,target);
    }

    private FunctionType ClassCall(LuaType type, SyntaxNode target)
    {
        var name = type is NamedType or GenericType ? ClassMembers.Name(type) : target == null ? null : ReceiverClassName(target);
        if (name == null || (_classByName.GetValueOrDefault(name) ?? _globals?.FindClass(name)) is not { } cls) return null;
        var signatures = cls.Operators.Where(op => op.Name == "call")
            .Select(op => op.Operand as FunctionType ?? new FunctionType(
                op.Operand == null ? [] : [new FunctionParam("value", op.Operand)], [op.Result])).ToArray();
        if (signatures.Length == 0) return null;
        var fixedArgs = type is GenericType g ? cls.Generics.Zip(g.Args).ToDictionary(p=>p.First,p=>p.Second) : new Dictionary<string,LuaType>();
        LuaType self = new NamedType(name);
        if (cls.Generics.Count != 0) self = new GenericType(self,cls.Generics.Select(k=>fixedArgs.GetValueOrDefault(k,new NamedType(k))).ToArray());
        fixedArgs["self"] = self;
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
            return new FunctionType(fn.Params,fn.Returns,fn.Async) { TypeParameters=bounds,GenericDefaults=defaults,Overloads=alternatives };
        }
        return Bind(signatures[^1],signatures.SkipLast(1).Select(f=>Bind(f,[])).ToArray());
    }

    internal FunctionType Instantiate(FunctionType fn, SyntaxNode call, Scope scope, List<FunctionType> choices = null)
    {
        if (_cdefs.Count > 0 && ReferenceEquals(fn, StdLib.FfiMember("load")) && fn.Returns[0] is ObjectType ns)
        {
            var declarations = DeclarationsAt(call.Start);
            var exports = declarations.Symbols.Where(p => p.Value is FunctionType || declarations.ExternalData.Contains(p.Key)).ToArray();
            var fields = exports.Select(p => new ObjectField(p.Key,p.Value)).Concat(ns.Fields).ToArray();
            var library = new ObjectType(fields) { LibrarySites = exports.ToDictionary(p => p.Key,p => declarations.SymbolSites[p.Key]) };
            var loaded = new FunctionType(fn.Params, [library]);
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
            (FfiSpec(firstType) is string cName ? DeclarationsAt(call.Start).Resolve(cName) :
                (InferExpr(firstType, scope) as CConstructor)?.Instance) is LuaType record &&
            record is CRecord or CSequence or FunctionType &&
            !(ReferenceEquals(fn, StdLib.FfiMember("typeof")) && FfiSpec(firstType) is string spec && spec.Contains("[?]", StringComparison.Ordinal)))
        {
            var instance = new FunctionType(fn.Params, [ReferenceEquals(fn, StdLib.FfiMember("typeof")) ? new CConstructor(record) : record]);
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
                if (target is LiteralType literal && LiteralKey(args[i].Site) is { } key)
                {
                    if (!Equals(key,literal.Value)) errors++;
                    else cost--;
                    continue;
                }
                if (!SatisfiesBound(target,actual[i])) errors++;
                else if (target == LuaType.Unknown || target == LuaType.Any) cost += 8;
                else if (!target.Equals(actual[i])) cost += 2;
                if (candidate.Params[Math.Min(i, ps.Count - 1)].Type is NamedType n && candidate.TypeParameters.ContainsKey(n.Name)) cost++;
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
        var returns = Enumerable.Range(0,winners.Max(w => w.Returns.Count))
            .Select(i => LuaType.UnionOf(winners.Select(w => i < w.Returns.Count ? w.Returns[i] : LuaType.Nil).ToArray())).ToArray();
        return new FunctionType(result.Params,returns,winners.Any(w => w.Async)) { NoDiscardMessage=result.NoDiscardMessage };
    }

    private FunctionType BindCandidate(FunctionType fn, SyntaxNode call, Scope scope, bool report, Action onMismatch = null)
    {
        if (fn.TypeParameters.Count == 0) return fn;
        var args = call.FirstChild(LuaSyntaxKind.CallArgList);
        var callee = Operands(call).FirstOrDefault();
        // Only the comment between this callee and its own argument list applies.
        var explicitTypes = call.ChildrenOfKind(LuaSyntaxKind.Comment)
            .Where(n=>n.Start >= callee?.End && n.Range.End <= args?.Start).Select(n=>n.FirstChild(LuaSyntaxKind.DocTagCallGeneric))
            .LastOrDefault(n=>n != null)?.FirstChild(LuaSyntaxKind.DocTypeList)?.ChildNodes().ToArray();
        return BindSlots(fn,ArgumentSlots(call,scope,out _),report,explicitTypes,onMismatch);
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

    private FunctionType BindSlots(FunctionType fn, CallSlot[] args, bool report, SyntaxNode[] explicitTypes = null, Action onMismatch = null)
    {
        if (fn.TypeParameters.Count == 0) return fn;
        var bindings = new Dictionary<string, LuaType>();
        var sites = new Dictionary<string, SyntaxNode>();
        var fixedSlots = new HashSet<string>();
        var returnPacks = new Dictionary<string,LuaType[]>();
        void MatchReturns(FunctionType pattern,IReadOnlyList<LuaType> supplied,SyntaxNode site)
        {
            int fixedCount = pattern.Returns.Count;
            if (pattern.Returns.LastOrDefault() is VariadicType { Inner: NamedType pack } &&
                fn.TypeParameters.ContainsKey(pack.Name) && !fixedSlots.Contains(pack.Name))
            {
                fixedCount--;
                var tail = supplied.Skip(fixedCount).ToArray();
                if (returnPacks.TryGetValue(pack.Name,out var prior))
                    tail = Enumerable.Range(0,Math.Max(prior.Length,tail.Length)).Select(j => LuaType.UnionOf(
                        prior.ElementAtOrDefault(j) ?? LuaType.Nil,tail.ElementAtOrDefault(j) ?? LuaType.Nil)).ToArray();
                returnPacks[pack.Name] = tail;
            }
            for (int j=0;j<Math.Min(fixedCount,supplied.Count);j++) Match(pattern.Returns[j],supplied[j],site);
        }
        if (explicitTypes != null)
            foreach (var (name,node) in fn.TypeParameters.Keys.Zip(explicitTypes))
            {
                bindings[name] = ResolveAlias(DocTypeBinder.Bind(node));
                sites[name] = node;
                fixedSlots.Add(name);
            }
        void Match(LuaType pattern, LuaType actual, SyntaxNode site)
        {
            if (actual == LuaType.Unknown) return;
            switch (pattern)
            {
                case NamedType n when fn.TypeParameters.ContainsKey(n.Name) && !fixedSlots.Contains(n.Name):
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
                case ArrayType a when actual is ArrayType b: Match(a.Element,b.Element,site); break;
                case ArrayType a when actual is ObjectType sequence:
                    Match(a.Element, TableIteration(sequence, true)[1], site);
                    break;
                case GenericType g when g.Base.DisplayName == "table" && g.Args.Count == 2 && actual is ObjectType or ArrayType:
                    var fields = TableIteration(actual, false);
                    Match(g.Args[0], fields[0], site);
                    Match(g.Args[1], fields[1], site);
                    break;
                case NullableType q when actual != LuaType.Nil: Match(q.Inner,actual is NullableType t ? t.Inner : actual,site); break;
                case GenericType when actual is UnionType alternatives:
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
                    foreach (var (p,v) in f.Params.Zip(callback.Params)) Match(p.Type,v.Type,site);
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
            if (p.TypeNameSlot is { } slot && fn.TypeParameters.ContainsKey(slot) &&
                LiteralKey(args[i].Site) is string className && !string.IsNullOrWhiteSpace(className))
            {
                Match(new NamedType(slot),new NamedType(className),args[i].Site);
                continue;
            }
            var actual = args[i].Type;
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
                    : SelectCallable(inner,forwarded,false,null,(candidate,_,mismatch) =>
                        BindSlots(candidate,forwarded,false,onMismatch:mismatch),forwardedCall:true);
            }
            if (p.Type is NamedType keyParam && fn.TypeParameters.GetValueOrDefault(keyParam.Name) is KeyOfType &&
                LiteralKey(args[i].Site) is { } literal) actual = new LiteralType(literal);
            if (actual.Equals(LuaType.Table) && args[i].Site?.SyntaxKind is LuaSyntaxKind.TableObjectExpr or LuaSyntaxKind.TableArrayExpr &&
                (p.Type is ObjectType or ArrayType || fn.Params.Any(param => param.Type is FunctionType) ||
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
        IEnumerable<LuaType> ExpandReturn(LuaType t) => t is VariadicType { Inner: NamedType n } &&
            returnPacks.TryGetValue(n.Name,out var pack) ? pack : new[] { Apply(t) };
        LuaType Apply(LuaType t) => t switch
        {
            NamedType n when fn.TypeParameters.TryGetValue(n.Name, out var bound) => ResolveSlot(n.Name,bound),
            ConditionalType or MappedType => ResolveAlias(ClassMembers.Replace(t,fn.TypeParameters.ToDictionary(p=>p.Key,p=>ResolveSlot(p.Key,p.Value)))),
            KeyOfType keys => ResolveAlias(new KeyOfType(Apply(keys.Target))),
            IndexedType access => ResolveAlias(new IndexedType(Apply(access.Target),Apply(access.Index))),
            IntersectionType intersection => new IntersectionType(intersection.Types.Select(Apply).ToArray()),
            ArrayType a => new ArrayType(Apply(a.Element)),
            NullableType q => new NullableType(Apply(q.Inner)),
            VariadicType v => new VariadicType(Apply(v.Inner)),
            GenericType g => ResolveAlias(new GenericType(Apply(g.Base),g.Args.Select(Apply).ToArray())),
            UnionType u => LuaType.UnionOf(u.Types.Select(Apply).ToArray()),
            TupleType tuple => new TupleType(tuple.Elements.Select(Apply).ToArray()),
            ObjectType o => new ObjectType(o.Fields.Select(f => new ObjectField(f.Name,Apply(f.ValueType),f.Optional,Apply(f.KeyType),f.ReadOnly) { Definition=f.Definition }).ToArray()),
            FunctionType f => new FunctionType(f.Params.Select(p => new FunctionParam(p.Name,Apply(p.Type),p.Optional,p.Vararg)).ToArray(),f.DeclaredReturns.SelectMany(ExpandReturn).ToArray(),f.Async)
                { ReturnRows = f.ReturnRows.Select(row=>row.SelectMany(ExpandReturn).ToArray()).ToArray() },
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
                var forwardedPack = pattern.Params.Count == 1 && IsRest(pattern.Params[0]) && i+2 == fn.Params.Count &&
                    IsRest(fn.Params[i+1]) && pattern.Params[0].Type.Equals(fn.Params[i+1].Type);
                for (int j=0;j<parameters.Length && (forwardedPack || j<pattern.Params.Count);j++)
                {
                    var parameter = parameters[j];
                    if (!parameter.Type.Equals(LuaType.Unknown)) continue;
                    var actual = forwardedPack ? (i+1+j < args.Length ? args[i+1+j].Type : LuaType.Nil) : Apply(pattern.Params[j].Type);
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
        foreach (var name in fn.TypeParameters.Keys)
            if (!bindings.ContainsKey(name) && fn.GenericDefaults.TryGetValue(name, out var fallback))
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
