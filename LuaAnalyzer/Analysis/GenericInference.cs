using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    internal FunctionType Instantiate(FunctionType fn, SyntaxNode call, Scope scope, List<FunctionType> choices = null)
    {
        if (_cdefs.Count > 0 && ReferenceEquals(fn, StdLib.FfiMember("load")) && fn.Returns[0] is ObjectType ns)
        {
            var declarations = DeclarationsAt(call.Start);
            var functions = declarations.Symbols.Where(p => p.Value is FunctionType).ToArray();
            var fields = functions.Select(p => new ObjectField(p.Key,p.Value)).Concat(ns.Fields).ToArray();
            var library = new ObjectType(fields) { LibrarySites = functions.ToDictionary(p => p.Key,p => declarations.SymbolSites[p.Key]) };
            var loaded = new FunctionType(fn.Params, [library]);
            choices?.Add(loaded);
            return loaded;
        }
        if (ReferenceEquals(fn, StdLib.FfiMember("metatype")) && call.FirstChild(LuaSyntaxKind.CallArgList) is { } metaArgs &&
            Operands(metaArgs).ToArray() is [var specNode, _] &&
            (LiteralKey(specNode) is string specName ? DeclarationsAt(call.Start).Resolve(specName) :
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
            (LiteralKey(firstType) is string cName ? DeclarationsAt(call.Start).Resolve(cName) :
                (InferExpr(firstType, scope) as CConstructor)?.Instance) is LuaType record &&
            record is CRecord or CSequence or FunctionType &&
            !(ReferenceEquals(fn, StdLib.FfiMember("typeof")) && LiteralKey(firstType) is string spec && spec.Contains("[?]", StringComparison.Ordinal)))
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
        if (fn.Overloads.Count == 0)
        {
            var single = BindCandidate(fn, call, scope, choices == null);
            choices?.Add(single);
            return single;
        }
        var args = ArgumentSlots(call, scope, out var open);
        var actual = args.Select(a => a.Type).ToArray();
        var best = fn;
        var bestRank = (int.MaxValue, int.MaxValue, int.MaxValue);
        foreach (var candidate in fn.Overloads.Append(fn))
        {
            var resolved = BindCandidate(candidate, call, scope, false);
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
                if (target is LiteralType { Value: string text } && LiteralKey(args[i].Site) is string key)
                {
                    if (key != text) errors++;
                    else cost--;
                    continue;
                }
                if (!TypeCheck.IsAssignable(target, actual[i])) errors++;
                else if (target == LuaType.Unknown || target == LuaType.Any) cost += 8;
                else if (!target.Equals(actual[i])) cost += 2;
                if (candidate.Params[Math.Min(i, ps.Count - 1)].Type is NamedType n && candidate.TypeParameters.ContainsKey(n.Name)) cost++;
            }
            var rank = (arity, errors, cost);
            if (rank.CompareTo(bestRank) >= 0) continue;
            bestRank = rank;
            best = choices == null ? candidate : resolved;
        }
        return choices == null ? BindCandidate(best, call, scope, true) : best;
    }

    private FunctionType BindCandidate(FunctionType fn, SyntaxNode call, Scope scope, bool report)
        => fn.TypeParameters.Count == 0 ? fn : BindSlots(fn, ArgumentSlots(call, scope, out _), report);

    private FunctionType BindSlots(FunctionType fn, CallSlot[] args, bool report)
    {
        if (fn.TypeParameters.Count == 0) return fn;
        var bindings = new Dictionary<string, LuaType>();
        var sites = new Dictionary<string, SyntaxNode>();
        void Match(LuaType pattern, LuaType actual, SyntaxNode site)
        {
            if (actual == LuaType.Unknown) return;
            switch (pattern)
            {
                case NamedType n when fn.TypeParameters.ContainsKey(n.Name):
                    bindings[n.Name] = bindings.TryGetValue(n.Name, out var old) && !old.Equals(actual) ? LuaType.UnionOf(old, actual) : actual;
                    sites[n.Name] = site;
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
                case GenericType g when actual is GenericType h && g.Base.Equals(h.Base):
                    foreach (var (p,v) in g.Args.Zip(h.Args)) Match(p,v,site);
                    break;
                case FunctionType f when actual is FunctionType callback:
                    foreach (var (p,v) in f.Params.Zip(callback.Params)) Match(p.Type,v.Type,site);
                    foreach (var (p,v) in f.Returns.Zip(callback.Returns)) Match(p,v,site);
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
            var actual = args[i].Type;
            if (actual.Equals(LuaType.Table) && args[i].Site?.SyntaxKind is LuaSyntaxKind.TableObjectExpr or LuaSyntaxKind.TableArrayExpr &&
                fn.Params.Any(param => param.Type is FunctionType))
            {
                var scratch = new State();
                actual = InitializeTable(args[i].Site, scratch, scratch);
            }
            Match(p.Type is VariadicType rest ? rest.Inner : p.Type, actual, args[i].Site);
        }

        LuaType Apply(LuaType t) => t switch
        {
            NamedType n when fn.TypeParameters.TryGetValue(n.Name, out var bound) => bindings.GetValueOrDefault(n.Name, bound),
            ArrayType a => new ArrayType(Apply(a.Element)),
            NullableType q => new NullableType(Apply(q.Inner)),
            VariadicType v => new VariadicType(Apply(v.Inner)),
            GenericType g => new GenericType(Apply(g.Base),g.Args.Select(Apply).ToArray()),
            UnionType u => LuaType.UnionOf(u.Types.Select(Apply).ToArray()),
            TupleType tuple => new TupleType(tuple.Elements.Select(Apply).ToArray()),
            ObjectType o => new ObjectType(o.Fields.Select(f => new ObjectField(f.Name,Apply(f.ValueType),f.Optional,Apply(f.KeyType))).ToArray()),
            FunctionType f => new FunctionType(f.Params.Select(p => new FunctionParam(p.Name,Apply(p.Type),p.Optional,p.Vararg)).ToArray(),f.Returns.Select(Apply).ToArray(),f.Async),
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
                foreach (var (parameter, expected) in parameters.Zip(pattern.Params))
                {
                    if (!parameter.Type.Equals(LuaType.Unknown)) continue;
                    var actual = Apply(expected.Type);
                    foreach (var use in body.Descendants().Where(n => n.SyntaxKind == LuaSyntaxKind.NameExpr && VisibleDeclaration(n) == parameter))
                        _flowReads[use.Start] = actual;
                }
                foreach (var ret in body.ChildrenOfKind(LuaSyntaxKind.ReturnStat))
                    foreach (var (expected, value) in pattern.Returns.Zip(Operands(ret)))
                        Match(expected, InferExpr(value, _root.InnermostAt(value.Start)), value);
            }
            finally { _flowReads = reads; }
        }
        foreach (var name in fn.TypeParameters.Keys)
            if (!bindings.ContainsKey(name) && fn.GenericDefaults.TryGetValue(name, out var fallback))
                bindings[name] = Apply(fallback);
        foreach (var (name,value) in bindings)
        {
            var constraint = Apply(fn.TypeParameters[name]);
            if (report && sites.ContainsKey(name) && !TypeCheck.IsAssignable(constraint,value))
                ReportIssue("generic-constraint-mismatch",sites[name].Range,$"Type '{value}' does not satisfy constraint '{constraint}' for {name}.");
        }
        return (FunctionType)Apply(fn);
    }
}
