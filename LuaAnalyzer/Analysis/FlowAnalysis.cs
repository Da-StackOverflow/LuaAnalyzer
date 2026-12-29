using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private static readonly Dictionary<LuaTokenKind,string> OperatorHooks = new()
    {
        [TkPlus]="__add", [TkMinus]="__sub", [TkMul]="__mul", [TkDiv]="__div",
        [TkIDiv]="__idiv", [TkMod]="__mod", [TkPow]="__pow", [TkConcat]="__concat",
        [TkBitAnd]="__band", [TkBitOr]="__bor", [TkBitXor]="__bxor", [TkShl]="__shl", [TkShr]="__shr"
    };

    private static readonly Dictionary<LuaTokenKind,string> UnaryHooks = new()
    {
        [TkMinus]="__unm", [TkLen]="__len", [TkBitXor]="__bnot"
    };

    private void EvaluateOperators(SyntaxNode expr, State state)
    {
        if (expr.SyntaxKind is not (BinaryExpr or UnaryExpr or ParenExpr)) return;
        // Preserve left-to-right effects and apply the parent hook only after both operands.
        var stack=new Stack<(SyntaxNode Node,SyntaxNode[] Args,LuaTokenKind Op)>();
        stack.Push((expr,null,default));
        while(stack.TryPop(out var frame))
        {
            var (node,args,op)=frame;
            if(args!=null)
            {
                if(node.SyntaxKind!=ParenExpr)ApplyOperator(node,op,args,state);
                else
                {
                    var range=args[0].Range;
                    if(_sequenceResults.TryGetValue(range,out var result))_sequenceResults[node.Range]=result;
                    if(_returnedFunctions.TryGetValue(range,out var functions))_returnedFunctions[node.Range]=functions;
                }
                continue;
            }
            args=Operands(node).ToArray();
            if(node.SyntaxKind==ParenExpr)
            {
                _sequenceResults.Remove(node.Range);_returnedFunctions.Remove(node.Range);
                if(args is not [var inner] || inner.SyntaxKind is not (BinaryExpr or UnaryExpr or ParenExpr or CallExpr))continue;
                if(inner.SyntaxKind==CallExpr)ApplyCallEffects(inner,state);
            }
            else
            {
                var hooks=node.SyntaxKind==UnaryExpr?UnaryHooks:OperatorHooks;
                op=node.ChildTokens().Select(t=>t.TokenKind).FirstOrDefault(hooks.ContainsKey);
                if(!hooks.ContainsKey(op))continue;
            }
            stack.Push((node,args,op));
            for(int i=args.Length-1;i>=0;i--)
                if(args[i].SyntaxKind is BinaryExpr or UnaryExpr or ParenExpr)stack.Push((args[i],null,default));
        }
    }

    private bool ApplyOperator(SyntaxNode site, LuaTokenKind token, SyntaxNode[] args, State state)
    {
        _sequenceResults.Remove(site.Range);
        _returnedFunctions.Remove(site.Range);
        var unary = site.SyntaxKind == UnaryExpr;
        if (args.Length != (unary ? 1 : 2) || !(unary ? UnaryHooks : OperatorHooks).TryGetValue(token,out var hook) || _remainingCalls <= 0 || _activeClosures.Count >= 24) return false;
        foreach (var operand in args)
        {
            if (TableIdentity(operand,state) is not int id) continue;
            var fn = state.Links.TryGetValue((id,"metatable"),out var mt)
                ? state.Methods.GetValueOrDefault((mt,hook)) : state.Methods.GetValueOrDefault((id,("operator",hook)));
            if (fn == null) continue;
            InvokeClosure(site,state,fn,args);
            // Operators consume exactly one return value, even in tail position.
            _unpacked.Remove(site.Range);
            return _sequenceResults.ContainsKey(site.Range);
        }
        return false;
    }

    private sealed record RowBinding(int Site,int Slot,LuaType[][] Rows,bool IsTypeName=false);

    private static bool SameRows(RowBinding a,RowBinding b) => a==b || a!=null && b!=null &&
        a.Site==b.Site && a.Slot==b.Slot && a.IsTypeName==b.IsTypeName && a.Rows.Length==b.Rows.Length &&
        a.Rows.Zip(b.Rows).All(pair=>pair.First.SequenceEqual(pair.Second));

    private static void JoinReturnRows(List<State> paths,State result)
    {
        // Rebuild the columns of a correlated assignment together. A plain assignment
        // contributes its actual value, not a stale column from the earlier call.
        var done = new HashSet<Symbol>();
        foreach (var path in paths)
        foreach (var group in path.Rows.GroupBy(p=>p.Value.Rows))
        {
            var columns=group.Where(p=>!done.Contains(p.Key)).OrderBy(p=>p.Key.Range.Start).ToArray();
            if (columns.Length<2) continue;
            foreach (var col in columns) done.Add(col.Key);
            if (paths.All(p=>columns.All(c=>p.Rows.GetValueOrDefault(c.Key)==c.Value)))
            {
                foreach (var col in columns) result.Rows[col.Key]=col.Value;
                continue;
            }
            var rows=new List<LuaType[]>();
            foreach (var branch in paths)
            {
                var links=columns.Select(c=>branch.Rows.GetValueOrDefault(c.Key)).ToArray();
                var source=links.Where(l=>l!=null).GroupBy(l=>l.Rows).OrderByDescending(g=>g.Count()).FirstOrDefault()?.Key;
                foreach (var row in source ?? new LuaType[][] { [] })
                {
                    var values=columns.Select((c,i)=>links[i] is { } link && ReferenceEquals(link.Rows,source)
                        ? FunctionType.SlotAt(row, link.Slot)
                        : branch.GetValueOrDefault(c.Key,c.Key.Type)).ToArray();
                    if (!rows.Any(r=>r.SequenceEqual(values))) rows.Add(values);
                }
            }
            var joined=rows.ToArray();
            for (int i=0;i<columns.Length;i++)
            {
                var col=columns[i];
                result.Rows[col.Key]=new(col.Value.Site,i,joined,col.Value.IsTypeName && paths.All(p=>p.Rows.GetValueOrDefault(col.Key)?.IsTypeName==true));
            }
        }
    }
    private sealed class State : Dictionary<Symbol,LuaType>
    {
        public readonly Dictionary<(int Table,string Hook),int> Links = [];
        public readonly Dictionary<Symbol,int> Tables = [];
        public readonly Dictionary<(int root,string path),LuaType> Casts=[];
        public readonly Dictionary<(int root,string path),LuaType> MemberCasts=[];
        public readonly Dictionary<Symbol,((int root,string path) Key,LuaType Type,bool Present)> Predicates=[];
        // Alternatives are immutable after publication; never use them as a definite write target.
        public readonly Dictionary<Symbol,int[]> TableChoices = [];
        public readonly Dictionary<(Symbol Symbol,int Id),LuaType> ChoiceShapes = [];
        public readonly Dictionary<Symbol, ClosureTarget> Functions = [];
        public readonly Dictionary<Symbol,RowBinding> Rows = [];
        public State() { }
        public readonly Dictionary<Symbol, object> KnownConstants = [];
        public readonly Dictionary<Symbol, ProtectedResult> Protected = [];
        public readonly Dictionary<(int Parent, object Key), ClosureTarget> Methods = [];
        public readonly Dictionary<(int Parent, object Key), int> Children = [];
        public State(State other) : base(other)
        {
            Casts=new(other.Casts);
            MemberCasts=new(other.MemberCasts);
            Predicates=new(other.Predicates);
            Links = new(other.Links);
            Tables = new(other.Tables);
            TableChoices = new(other.TableChoices);
            ChoiceShapes = new(other.ChoiceShapes);
            Functions = new(other.Functions);
            KnownConstants = new(other.KnownConstants);
            Rows = new(other.Rows);
            Protected = new(other.Protected);
            Methods = new(other.Methods);
            Children = new(other.Children);
        }
        public void ClearChoices(Symbol symbol)
        {
            if (TableChoices.Remove(symbol,out var previous))
                foreach (var id in previous) ChoiceShapes.Remove((symbol,id));
        }

        public void CopyChoices(State source,Symbol symbol,Symbol origin = null)
        {
            origin ??= symbol;
            if (ReferenceEquals(this,source) && origin == symbol) return;
            ClearChoices(symbol);
            if (!source.TableChoices.TryGetValue(origin,out var ids)) return;
            TableChoices[symbol] = ids;
            foreach (var id in ids)
                ChoiceShapes[(symbol,id)] = source.ChoiceShapes.GetValueOrDefault((origin,id),Shape(source,id));
        }

        public void UpdateTable(Symbol owner, LuaType value)
        {
            this[owner] = value;
            if (Tables.TryGetValue(owner, out var id))
                SetShape(this, id, value);
        }
    }

    private void TrackTable(State state, Symbol symbol, SyntaxNode value, State input)
    {
        if (FunctionValue(value, input) is { } target) state.Functions[symbol] = target;
        else state.Functions.Remove(symbol);
        // Reads are recorded before writes, including parallel assignments.
        if (KnownKey(value) is { } constant) state.KnownConstants[symbol] = constant;
        else state.KnownConstants.Remove(symbol);
        BindChoice(state,symbol,input,value);
        state.Tables.Remove(symbol);
        if (value?.SyntaxKind is TableEmptyExpr or TableObjectExpr or TableArrayExpr or SetmetatableCallExpr)
        {
            state.Tables[symbol] = Allocation(value.Start);
            if (value.SyntaxKind == SetmetatableCallExpr && value.FirstChild(CallArgList) is { } arguments &&
                value.FirstChild(NameExpr) is { } builtin && VisibleDeclaration(builtin) == null)
            {
                if (Operands(arguments).FirstOrDefault() is {} sourceTable && !IsGlobalTableArgument(sourceTable) &&
                    TableIdentity(sourceTable, input) is int existing)
                {
                    state.Tables[symbol] = existing;
                    state.UpdateTable(symbol, InferMetatable(value, _root.InnermostAt(value.Start)));
                }
                LinkMeta(value, state.Tables[symbol], state);
            }
            var table = value.SyntaxKind == SetmetatableCallExpr && value.FirstChild(CallArgList) is { } args ? Operands(args).FirstOrDefault() : value;
            if (table != null)
                foreach (var entry in table.ChildrenOfKind(TableFieldAssign))
                    if (KeyToken(entry) is { } key) RecordFieldSite(Allocation(value.Start), key, entry, true);
        }
        else if (value?.SyntaxKind is CallExpr or ParenExpr or UnaryExpr or BinaryExpr or AssignStat && _sequenceResults.TryGetValue(value.Range, out var sequence))
        {
            state[symbol] = sequence.Type;
            if (sequence.Child is int child) state.Tables[symbol] = child;
        }
        else if (TableIdentity(value, input) is int id)
        {
            state.Tables[symbol] = id;
            if (value.SyntaxKind == IndexExpr) state[symbol] = InferExpr(value, _root.InnermostAt(value.Start));
        }
    }

    private readonly Dictionary<(int Offset,int Id),LuaType> _choiceSnapshots = [];
    private Dictionary<int,LuaType> _flowReads = [];

    private LuaType GlobalResult(SyntaxNode statement,SyntaxNode source,State input,LuaType result)
    {
        if(source?.SyntaxKind==NameExpr && VisibleDeclaration(source) is {} reference)
        {
            var raw=input.GetValueOrDefault(reference,reference.Type);
            if(raw is NamedType named && FindTypeAlias(named.Name)!=null && ResolveAlias(raw).Equals(result)) result=raw;
        }
        if(result is PrimitiveType or FunctionType) return result;
        for(var node=statement.Parent;node!=null;node=node.Parent)
        {
            if(node.SyntaxKind!=ClosureExpr || node.Parent==null) continue;
            var slots=FindLeadingDocs(node.Parent).SelectMany(d=>d.ChildrenOfKind(DocTagGeneric))
                .SelectMany(tag=>tag.Descendants().Where(n=>n.SyntaxKind==DocGenericParameter))
                .Select(n=>n.NameText()).OfType<string>().Distinct().ToDictionary(n=>n,_=>LuaType.Unknown);
            if(slots.Count!=0) result=ClassMembers.Replace(result,slots);
        }
        return result;
    }

    private readonly Dictionary<int,Dictionary<Symbol,LuaType>> _closureNarrowings=[];
    private readonly Dictionary<Symbol,int> _lastWrite=[];
    private readonly Dictionary<Symbol,List<int>> _writes=[];
    private bool StableBetween(Symbol symbol,int start,int end) => !_writes.TryGetValue(symbol,out var sites) || !sites.Any(p=>p>=start && p<end);
    private void AnalyzeFlow()
    {
        foreach(var statement in _tree.Root.Descendants().Where(n=>n.SyntaxKind==AssignStat))
        {
            var boundary=statement.FirstToken(TkAssign)?.Start;
            foreach(var target in Operands(statement).TakeWhile(n=>n.Start<boundary))
                if(target.SyntaxKind==NameExpr && VisibleDeclaration(target) is {} symbol)
                {
                    _lastWrite[symbol]=target.Start;
                    if (!_writes.TryGetValue(symbol,out var sites)) _writes[symbol]=sites=[];
                    sites.Add(target.Start);
                }
        }
        var delayed = new Dictionary<Symbol,LuaType>();
        foreach (var block in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == Block && n.Parent?.SyntaxKind is Chunk or ClosureExpr))
        {
            var initial = new State();
            foreach (var (symbol,type) in delayed) initial[symbol]=type;
            if (block.Parent?.SyntaxKind==ClosureExpr && _closureNarrowings.TryGetValue(block.Parent.Start,out var captured))
                foreach(var (symbol,type) in captured) initial[symbol]=type;
            if (block.Parent?.SyntaxKind == ClosureExpr)
                foreach (var parameter in _root.InnermostAt(block.Parent.Start).Symbols.Where(s => s.Kind == SymbolKind.Param))
                    if (_callbackTypes.TryGetValue(parameter, out var actual)) initial[parameter] = parameter.Type = actual;
            var final = AnalyzeBlock(block, initial);
            if (block.Parent?.SyntaxKind == Chunk && final != null)
                foreach (var (symbol,type) in final)
                    if (symbol.Kind==SymbolKind.Local && symbol.Syntax?.Parent is { SyntaxKind:LocalStat } declaration &&
                        _lastWrite.ContainsKey(symbol) && AttributesOf(declaration).Any(a=>a.Optimization==OptimizationCode.DelayedDefinition))
                        delayed[symbol]=type;
        }
    }

    internal LuaType TableAt(int offset) => _flowReads.GetValueOrDefault(offset) as ObjectType;

    private static bool SameFlowType(LuaType a, LuaType b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (!Equals(a, b)) return false;
        if (a is ArrayType aa && b is ArrayType ab) return aa.ProvenLength == ab.ProvenLength;
        var left = (a as ObjectType)?.ClearedKeys;
        var right = (b as ObjectType)?.ClearedKeys;
        return left == null ? right == null : right != null && left.SetEquals(right);
    }

    private static LuaType JoinTableFields(LuaType[] types)
    {
        // Only merge known local shapes. Metatables and dynamic indexers have their own lookup rules.
        // Equal display types may hide different literal values or declaration sites.
        if (types.All(t => ReferenceEquals(t, types[0]))) return types[0];
        if (types.Any(t => !t.Equals(LuaType.Table) && (t is not ObjectType obj || obj.Metatable != null ||
            obj.NewIndex != null || obj.CallSignature != null || obj.Fields.Any(f => FieldKey(f) == null))))
            return LuaType.UnionOf(types);
        var keys = types.OfType<ObjectType>().SelectMany(o => o.Fields).Select(FieldKey).Distinct();
        var fields = new List<ObjectField>();
        foreach (var key in keys)
        {
            var entries = types.Select(t => (t as ObjectType)?.Fields.LastOrDefault(f => Equals(FieldKey(f), key))).ToArray();
            var values = entries.Select(f => f?.ValueType ?? LuaType.Nil).ToArray();
            var value = values.All(v => v is ObjectType || v.Equals(LuaType.Table)) ? JoinTableFields(values) : LuaType.UnionOf(values);
            var optional = entries.Any(f => f == null || f.Optional);
            var definitions = entries.Select(f => f?.Definition).OfType<SyntaxToken>()
                .DistinctBy(t => (t.Green, t.Start)).ToArray();
            var field = ExactField(key, value, optional);
            var constant = entries[0]?.Constant;
            fields.Add(new ObjectField(field.Name, value, optional, field.KeyType,
                entries.Any(entry => entry?.ReadOnly == true))
            {
                Definition = definitions.Length == 1 ? definitions[0] : null,
                Constant = !optional && constant != null && entries.All(entry => Equals(entry?.Constant, constant))
                    ? constant : null
            });
        }
        // A deletion is definite only if every incoming shape records it.
        var cleared = (types[0] as ObjectType)?.ClearedKeys?.ToHashSet();
        if (cleared != null)
            foreach (var other in types.Skip(1))
            {
                if (other is not ObjectType { ClearedKeys: { } keysRemoved }) { cleared = null; break; }
                cleared.IntersectWith(keysRemoved);
                if (cleared.Count == 0) { cleared = null; break; }
            }
        return new ObjectType(fields) { ClearedKeys = cleared };
    }

    private static State JoinPaths(IEnumerable<State> paths)
    {
        var reachable = paths.Where(p => p != null).ToList();
        if (reachable.Count == 0) return null;
        var result = new State();
        JoinReturnRows(reachable,result);
        foreach(var (key,type) in reachable[0].Casts)
            if(reachable.All(s=>type.Equals(s.Casts.GetValueOrDefault(key)))) result.Casts[key]=type;
        foreach(var (flag,predicate) in reachable[0].Predicates)
            if(reachable.All(s=>s.Predicates.TryGetValue(flag,out var other) && other.Equals(predicate))) result.Predicates[flag]=predicate;
        foreach(var (key,type) in reachable[0].MemberCasts)
            if(reachable.All(s=>type.Equals(s.MemberCasts.GetValueOrDefault(key)))) result.MemberCasts[key]=type;
        foreach (var (symbol, fn) in reachable[0].Functions)
            if (reachable.All(p => p.Functions.GetValueOrDefault(symbol)?.Id == fn.Id)) result.Functions[symbol] = fn;
        foreach (var (key, link) in reachable[0].Protected)
            if (reachable.All(p => p.Protected.GetValueOrDefault(key) == link)) result.Protected[key] = link;
        foreach (var (symbol, key) in reachable[0].KnownConstants)
        {
            var keys = new HashSet<object>();
            foreach (var path in reachable)
            {
                if (!path.KnownConstants.TryGetValue(symbol, out var candidate)) { keys.Clear(); break; }
                if (candidate is KeyChoices set) keys.UnionWith(set.Keys);
                else keys.Add(candidate);
                if (keys.Count > 16) break;
            }
            if (keys.Count == 1) result.KnownConstants[symbol] = keys.First();
            else if (keys.Count is > 1 and <= 16) result.KnownConstants[symbol] = new KeyChoices(keys);
        }
        foreach (var (link, id) in reachable[0].Links)
            if (reachable.All(p => p.Links.TryGetValue(link, out var other) && other == id)) result.Links[link] = id;
        foreach (var (slot, method) in reachable[0].Methods)
            if (reachable.All(p => p.Methods.GetValueOrDefault(slot)?.Id == method.Id)) result.Methods[slot] = method;
        foreach (var (slot, child) in reachable[0].Children)
            if (reachable.All(p => p.Children.TryGetValue(slot, out var other) && other == child)) result.Children[slot] = child;
        foreach (var (symbol,id) in reachable[0].Tables)
            if (reachable.All(p => p.Tables.TryGetValue(symbol,out var other) && id == other)) result.Tables[symbol] = id;
        foreach (var symbol in reachable.SelectMany(p => p.Keys).Distinct())
        {
            if (!result.Tables.ContainsKey(symbol) && reachable.All(p => p.Tables.ContainsKey(symbol) || p.TableChoices.ContainsKey(symbol)))
            {
                var ids = reachable.SelectMany(p => p.Tables.TryGetValue(symbol,out var id) ? new[]{id} : p.TableChoices[symbol])
                    .Distinct().Order().ToArray();
                // Preserve the decision identity through unrelated branches. Equal sets from
                // two independent decisions must not imply that their selected tables agree.
                if (ids.Length > 1)
                {
                    var prior = reachable[0].TableChoices.GetValueOrDefault(symbol);
                    result.TableChoices[symbol] = prior != null && reachable.All(p =>
                        ReferenceEquals(prior,p.TableChoices.GetValueOrDefault(symbol))) ? prior : ids;
                    foreach (var id in ids)
                    {
                        var shapes = reachable.Where(p => (p.Tables.TryGetValue(symbol,out var actualId) && actualId == id) ||
                            p.TableChoices.GetValueOrDefault(symbol)?.Contains(id) == true)
                            .Select(p => p.Tables.ContainsKey(symbol) ? p.GetValueOrDefault(symbol,symbol.Type) :
                                p.ChoiceShapes.GetValueOrDefault((symbol,id),p.GetValueOrDefault(symbol,symbol.Type))).ToArray();
                        result.ChoiceShapes[(symbol,id)] = JoinTableFields(shapes);
                    }
                }
            }
            var types = reachable.Select(p => p.GetValueOrDefault(symbol,symbol.Type)).ToArray();
            if (types.FirstOrDefault() is ArrayType array && types.All(t=>t is ArrayType a && a.Element.Equals(array.Element)))
                result[symbol]=new ArrayType(array.Element){ ProvenLength=types.Cast<ArrayType>().Min(a=>a.ProvenLength) };
            else if (types.OfType<NullableType>().FirstOrDefault() is {} nullable &&
                types.All(t=>t.Equals(nullable) || t.Equals(nullable.Inner) || t.Equals(LuaType.Nil)))
                result[symbol]=nullable;
            else result[symbol] = result.Tables.ContainsKey(symbol) ? JoinTableFields(types) : LuaType.UnionOf(types);
        }
        return result;
    }

    private void RecordReads(SyntaxNode node, State state)
    {
        var work=new Stack<(SyntaxNode Node,State Input,SyntaxNode Guard,bool Post)>();
        work.Push((node,state,null,false));
        while(work.TryPop(out var item))
        {
            node=item.Node;
            state=item.Input;
            if(item.Post) { ReadHook(node,state); continue; }
            if(item.Guard!=null)
            {
                state=new State(state);
                Refine(item.Guard,state,IsAnd(node.Parent));
            }
            if(!RecordReadSite(node,state)) continue;
            if(node.SyntaxKind==BinaryExpr && (IsAnd(node)||IsOr(node)) && Operands(node).ToArray() is [var left,var right])
            {
                work.Push((right,state,left,false));
                work.Push((left,state,null,false));
                continue;
            }
            if(node.SyntaxKind==IndexExpr && !IsFieldWrite(node)) work.Push((node,state,null,true));
            foreach(var child in node.ChildNodes().Reverse()) work.Push((child,state,null,false));
        }
    }

    private bool RecordReadSite(SyntaxNode node,State state)
    {
        if (node?.SyntaxKind==ClosureExpr && _context==0 && _foreignAllocation==null)
        {
            // Capture a narrowed local only when no subsequent assignment can invalidate it.
            var snapshot=new Dictionary<Symbol,LuaType>();
            foreach(var (symbol,type) in state)
                if(symbol.Kind is SymbolKind.Local or SymbolKind.Param && symbol.Type is NullableType or UnionType &&
                    !symbol.Type.Equals(type) && _lastWrite.GetValueOrDefault(symbol,-1)<node.Start)
                    snapshot[symbol]=type;
            if(snapshot.Count>0) _closureNarrowings[node.Start]=snapshot;
            else _closureNarrowings.Remove(node.Start);
        }
        if (node == null || node.SyntaxKind is ClosureExpr or Block or ElseClauseStat or ElseIfClauseStat) return false;
        if (node.SyntaxKind is NameExpr or IndexExpr) RecordCast(node,state);
        if (node.SyntaxKind == CallExpr) RecordRawField(node, state);
        if (node.SyntaxKind == IndexExpr && _context == 0 && _foreignAllocation == null)
        {
            if (TableIdentity(node,state) is int child) _exportIndexReads[node.Range] = child;
            else _exportIndexReads.Remove(node.Range);
        }
        if (node.SyntaxKind == IndexExpr && _emmyrc.IndexHint && _emmyrc.HintsEnabled)
            RecordIndexHint(node,state);
        if (node.SyntaxKind == IndexExpr && ExportKey(node) is { } token)
        {
            _fieldSites.Remove((token.Start, _flowPoint));
            if (TableIdentity(Operands(node).FirstOrDefault(), state) is int id)
                RecordFieldSite(id, token, node, IsFieldWrite(node) || node.Parent?.SyntaxKind == FuncStat);
        }
        if (node.SyntaxKind == NameExpr && VisibleDeclaration(node) is { } s)
        {
            if (_context == 0 && _foreignAllocation == null)
            {
                if (state.Tables.TryGetValue(s,out var allocation)) _exportReads[node.Start] = allocation;
                else _exportReads.Remove(node.Start);
                if (!state.Tables.ContainsKey(s) && state.TableChoices.TryGetValue(s,out var choices))
                {
                    _exportChoices[node.Start] = choices;
                    foreach (var id in choices)
                        if (state.ChoiceShapes.TryGetValue((s,id),out var candidate)) _choiceSnapshots[(node.Start,id)] = candidate;
                }
                else _exportChoices.Remove(node.Start);
            }
            if (state.KnownConstants.TryGetValue(s, out var key)) _keyReads[node.Start] = key;
            else _keyReads.Remove(node.Start);
            if (state.Tables.TryGetValue(s, out var source) && state.Links.ContainsKey((source,"__index")))
                _flowReads[node.Start] = LivePrototype(state, source, state.GetValueOrDefault(s, s.Type));
            else if (state.TryGetValue(s, out var t)) _flowReads[node.Start] = t;
        }
        return true;
    }

    private bool UnshadowedCall(SyntaxNode call) =>
        call?.FirstChild(NameExpr) is { } name && VisibleDeclaration(name) == null;

    private static bool IsAnd(SyntaxNode n)=>n.FirstToken(TkAnd)!=null || n.FirstToken(TkLogicalAnd)!=null;
    private static bool IsOr(SyntaxNode n)=>n.FirstToken(TkOr)!=null || n.FirstToken(TkLogicalOr)!=null;

    private void Refine(SyntaxNode cond, State state, bool truth)
    {
        if(cond==null)return;
        var pending=new Stack<(SyntaxNode Node,bool Truth)>();
        pending.Push((cond,truth));
        while(pending.TryPop(out var frame))
        {
            var (node,positive)=frame;
            if(node.SyntaxKind==ParenExpr || node.FirstToken(TkNot)!=null)
            {
                if(Operands(node).FirstOrDefault() is {} child)pending.Push((child,node.SyntaxKind==ParenExpr?positive:!positive));
            }
            else if(node.SyntaxKind==BinaryExpr && (positive?IsAnd(node):IsOr(node)))
            {
                var children=node.Children;
                for(int i=children.Count-1;i>=0;i--)
                    if(children[i] is SyntaxNode part && IsExpr(part.SyntaxKind))pending.Push((part,positive));
            }
            else RefineSingle(node,state,positive);
        }
    }

    private void RefineSingle(SyntaxNode cond,State state,bool truth)
    {
        var parts=Operands(cond).ToArray();
        if (_emmyrc.StrictArrayIndex && cond.SyntaxKind == BinaryExpr && parts.Length == 2)
        {
            var reversed=parts[1].SyntaxKind==UnaryExpr;
            var length=parts[reversed?1:0];
            if (length.SyntaxKind==UnaryExpr && length.FirstToken(TkLen)!=null &&
                Operands(length).FirstOrDefault() is { SyntaxKind:NameExpr } arrayName &&
                VisibleDeclaration(arrayName) is { } variable && state.GetValueOrDefault(variable,variable.Type) is ArrayType array &&
                LiteralKey(parts[reversed?0:1]) is long limit)
            {
                var op=cond.ChildTokens().Select(t=>t.Text).FirstOrDefault(t=>t is "<" or ">" or "<=" or ">=" or "==" or "~=");
                if(reversed) op=op switch {"<"=>">",">"=>"<","<="=>">=",">="=>"<=",_=>op};
                if(!truth) op=op switch {"<"=>">=","<="=>">","~="=>"==",_=>null};
                if(op is ">" or ">=" or "==")
                {
                    var proven=op==">" && limit<long.MaxValue?limit+1:limit;
                    if(proven>array.ProvenLength) state[variable]=new ArrayType(array.Element){ProvenLength=proven};
                    return;
                }
            }
        }
        if (truth && cond.SyntaxKind==CallExpr && cond.FirstChild(CallArgList) is {} rawArgs &&
            Operands(rawArgs).ToArray() is [var receiver,var fieldArg] && LiteralKey(fieldArg) is string fieldName &&
            MemberIdentity(receiver) is {} identity && Operands(cond).FirstOrDefault() is {} callable)
        {
            var fn=InferExpr(callable,_root.InnermostAt(cond.Start));
            var declared=callable.SyntaxKind==IndexExpr && Operands(callable).FirstOrDefault() is {} source && IndexKey(callable) is string methodName
                ? ClassMembers.Resolve(BranchValue(source,state),n=>_globals?.FindClass(n)??_classByName.GetValueOrDefault(n),FindTypeAlias).FirstOrDefault(f=>f.Name==methodName)?.Type : null;
            if (ReferenceEquals(fn,StdLib.FindGlobal("rawget",_emmyrc.RuntimeVersion)) ||
                (declared??fn) is FunctionType signature && (signature.DeclaredReturns.FirstOrDefault() is GenericType { Base:NamedType { Name:"std.RawGet" } } ||
                    signature.DeclaredReturns.FirstOrDefault() is IndexedType { Index:LiteralType { Value:string literalKey } } access && literalKey==fieldName &&
                    access.Target.Equals(BranchValue(receiver,state))))
            {
                var field=ClassMembers.Resolve(BranchValue(receiver,state),n=>_globals?.FindClass(n)??_classByName.GetValueOrDefault(n),FindTypeAlias).FirstOrDefault(f=>f.Name==fieldName);
                if(field!=null) state.MemberCasts[(identity.root,identity.path+"."+fieldName)]=IteratedValue(field.Type);
            }
        }
        // Replay immutable type predicates only if neither the flag nor its source was reassigned.
        if (cond.SyntaxKind==NameExpr && VisibleDeclaration(cond) is { Kind:SymbolKind.Local } flagLocal &&
            !_lastWrite.ContainsKey(flagLocal) && Initializer(flagLocal) is { SyntaxKind:BinaryExpr } test &&
            (test.FirstToken(TkEq)!=null || test.FirstToken(TkNe)!=null) && Operands(test).FirstOrDefault(p=>p.SyntaxKind==TypeCallExpr) is {} typeCall &&
            typeCall.FirstChild(CallArgList)?.FirstChild(NameExpr) is {} originName && VisibleDeclaration(originName) is {} original &&
            _lastWrite.GetValueOrDefault(original,-1)<test.Start) Refine(test,state,truth);
        var subject = cond;
        string kind = null;
        object exact = null;
        if (cond.SyntaxKind == BinaryExpr && (cond.FirstToken(TkEq) != null || cond.FirstToken(TkNe) != null))
        {
            var literal = parts.FirstOrDefault(p => p.SyntaxKind == LiteralExpr);
            subject = parts.FirstOrDefault(p => p != literal);
            if (subject == null) return;
            if (cond.FirstToken(TkNe) != null) truth = !truth;
            if (literal == null)
            {
                // A singleton operand constrains the other variable in either order.
                if (parts.Length != 2) return;
                // Identify the original singleton before intersection can turn the row tag into one.
                for (int i = 0; i < 2 && parts.All(p=>p.SyntaxKind==NameExpr); i++)
                {
                    if (VisibleDeclaration(parts[i]) is not { } operand ||
                        state.GetValueOrDefault(operand, operand.Type) is not LiteralType { Value: { } value }) continue;
                    exact = value;
                    subject = parts[1 - i];
                    break;
                }
                if (exact == null)
                {
                    if (truth && parts.All(p=>p.SyntaxKind is NameExpr or IndexExpr))
                    {
                        RefineEquality(parts[0],parts[1],state);
                        RefineEquality(parts[1],parts[0],state);
                    }
                    return;
                }
            }
            else if (subject.SyntaxKind == TypeCallExpr)
            {
                if (!UnshadowedCall(subject)) return;
                kind = SemanticModel.UnquoteLuaString(literal.GetText().Trim());
                subject = subject.FirstChild(CallArgList)?.FirstChild(NameExpr);
            }
            else if (subject.SyntaxKind == CallExpr && LiteralKey(literal) is bool guardResult)
                truth = truth == guardResult;
            else if (LiteralKey(literal) is bool flag && subject.SyntaxKind == NameExpr &&
                VisibleDeclaration(subject) is { } guard && state.Protected.Values.Any(link => link.Status == guard))
                truth = truth == flag;
            else if (literal.FirstToken(TkNil) != null) kind = "nil";
            else if (LiteralKey(literal) is { } key) exact = key;
            else return;
        }
        if (subject?.SyntaxKind == IndexExpr && kind is null or "nil")
        {
            RefineField(subject,state,truth,exact,kind);
            // A truthy read excludes nil; a falsy read may still be boolean false.
            if (MemberIdentity(subject) is {root:>=0} key)
            {
                var before=BranchValue(subject,state);
                if (truth && exact!=null) state.MemberCasts[key]=new LiteralType(exact);
                else if ((kind=="nil" || truth) && MayBeNil(before))
                    state.MemberCasts[key]=kind=="nil" && truth ? LuaType.Nil : IteratedValue(before);
            }
        }
        if(cond.SyntaxKind==NameExpr && VisibleDeclaration(cond) is {} flagSymbol && state.Predicates.TryGetValue(flagSymbol,out var predicate))
            state.MemberCasts[predicate.Key]=truth==predicate.Present?predicate.Type:LuaType.Nil;
        if (subject?.SyntaxKind == CallExpr && exact == null && kind == null) RefineGuardCall(subject,state,truth);
        if (subject?.SyntaxKind != NameExpr || VisibleDeclaration(subject) is not { } symbol) return;
        if (exact is string typeLiteral && symbol.Kind==SymbolKind.Local && !_lastWrite.ContainsKey(symbol) &&
            Initializer(symbol) is {SyntaxKind:TypeCallExpr} typeSource && UnshadowedCall(typeSource) &&
            typeSource.FirstChild(CallArgList)?.FirstChild(NameExpr) is {} valueName && VisibleDeclaration(valueName) is {} valueSymbol &&
            !state.Rows.ContainsKey(symbol) && StableBetween(valueSymbol,typeSource.Start,cond.Parent?.SyntaxKind==ElseIfClauseStat ? cond.Parent.Parent.Start : cond.Start))
        {
            symbol=valueSymbol;kind=typeLiteral;exact=null;
        }
        if (kind==null && exact==null && state.Protected.Count>0 && symbol.Kind==SymbolKind.Local && !_lastWrite.ContainsKey(symbol) &&
            Initializer(symbol) is {SyntaxKind:BinaryExpr} comparison && comparison.FirstToken(TkEq)!=null &&
            Operands(comparison).ToArray() is [{SyntaxKind:NameExpr} statusName,var boolean] && LiteralKey(boolean) is bool expectedFlag &&
            VisibleDeclaration(statusName) is {} statusSymbol && StableBetween(statusSymbol,comparison.Start,cond.Start))
            foreach(var (result,link) in state.Protected)
                if(link.Status==statusSymbol) state[result]=truth==expectedFlag?link.Success:link.Failure;
        if (kind == null)
            foreach (var (result, link) in state.Protected)
                if (link.Status == symbol) state[result] = truth ? link.Success : link.Failure;
        var current = state.GetValueOrDefault(symbol,symbol.Type);
        if (kind != null && current is NamedType && ResolveAlias(current) is UnionType expanded) current=expanded;
        if (kind=="table" && truth && state.TableChoices.TryGetValue(symbol,out var guarded) && guarded is [var guardedId])
        {
            state.ClearChoices(symbol);
            state.Tables[symbol]=guardedId;
        }
        if (current is NullableType optional) current = LuaType.UnionOf(optional.Inner,LuaType.Nil);
        bool Matches(LuaType t) => kind switch
        {
            null => !t.Equals(LuaType.Nil) && !t.Equals(LuaType.False),
            "number" => t == LuaType.Integer || t == LuaType.Number || t is LiteralType { Value: long or int or double },
            "string" => t == LuaType.String || t is LiteralType { Value: string },
            "boolean" => t == LuaType.True || t == LuaType.False || t == LuaType.Boolean || t is LiteralType { Value: bool },
            "table" => t == LuaType.Table || t is GenericType or ArrayType or ObjectType ||
                t is NamedType nominal && !_enums.Any(e=>e.Name==nominal.Name) && _globals?.FindEnum(nominal.Name)==null &&
                !Hierarchy(nominal.Name).SelectMany(c=>c.BaseTypes).Contains(LuaType.Userdata),
            "userdata" => t.Equals(LuaType.Userdata) || t is NamedType native && Hierarchy(native.Name).SelectMany(c=>c.BaseTypes).Contains(LuaType.Userdata),
            "function" => t == LuaType.Function || t is FunctionType,
            _ => t.DisplayName == kind
        };
        bool Possible(LuaType t)
        {
            if (t is UnionType union) return union.Types.Any(Possible);
            if (t is NullableType maybe) return Possible(maybe.Inner) || Possible(LuaType.Nil);
            if (t.Equals(LuaType.Any) || t.Equals(LuaType.Unknown)) return true;
            if (exact != null) return t is LiteralType lit ? Equals(lit.Value,exact)==truth : !truth || TypeCheck.IsAssignable(t,new LiteralType(exact));
            if (kind == null) return TruthOf(t) is not bool known || known==truth;
            return Matches(t)==truth;
        }
        if (state.Rows.TryGetValue(symbol,out var binding))
        {
            if (binding.IsTypeName)
            {
                if (exact is not string typeName) return;
                kind=typeName;
                exact=null;
            }
            var rows = binding.Rows.Where(row=>Possible(FunctionType.SlotAt(row, binding.Slot))).ToArray();
            if (rows.Length > 0 && rows.Length < binding.Rows.Length)
                foreach (var (target,link) in state.Rows.Where(k=>ReferenceEquals(k.Value.Rows,binding.Rows)).ToArray())
                {
                    state.Rows[target]=link with { Rows=rows };
                    if (!link.IsTypeName) state[target]=LuaType.UnionOf(rows.Select(row=>FunctionType.SlotAt(row, link.Slot)).ToArray());
                }
            if (binding.IsTypeName) return;
            current=state.GetValueOrDefault(symbol,current);
        }
        if (exact != null)
        {
            // Reverse singleton comparisons refine correlated return rows, not ordinary nullable locals.
            if (parts.Length==2 && subject==parts[1] && exact is string && MayBeNil(current) && !state.Rows.ContainsKey(symbol)) return;
            if (truth && Possible(current)) state[symbol]=new LiteralType(exact);
            else if (current is UnionType variants && variants.Types.Where(Possible).ToArray() is { Length:>0 } kept)
                state[symbol]=LuaType.UnionOf(kept);
            return;
        }
        if (current == LuaType.Unknown || current == LuaType.Any)
        {
            if (truth && kind != null) state[symbol] = LuaType.Named(kind);
            return;
        }
        var choices = current is UnionType u ? u.Types : new[] {current};
        var selected = choices.Where(t => Matches(t) == truth || kind == null && t == LuaType.Boolean).ToArray();
        if (selected.Length > 0)
        {
            var refined=LuaType.UnionOf(selected);
            if (truth && kind==null && symbol.Syntax?.Parent is { SyntaxKind:LocalStat } declaration &&
                FindLeadingDocs(declaration).SelectMany(c=>c.ChildrenOfKind(DocTagClass)).LastOrDefault()?.FirstToken(TkName)?.Text is {} declaredName &&
                selected.OfType<NamedType>().FirstOrDefault(n=>n.Name==declaredName) is {} nominal) refined=nominal;
            state[symbol] = refined;
        }
        else if (!truth && kind != null && current is PrimitiveType && Matches(current)) state[symbol]=LuaType.Never;
        else if (truth && kind!=null && current is UnionType unresolved && unresolved.Types.Where(t=>!t.Equals(LuaType.Nil)).ToArray() is [NamedType pending] &&
                 !Hierarchy(pending.Name).Any() && FindTypeAlias(pending.Name)==null && _globals?.FindEnum(pending.Name)==null)
            state[symbol]=pending;
    }

    private static void WriteCandidates(State state,int[] decision,string[] path,object slotKey,LuaType value,SyntaxToken declaration,bool raw=false)
    {
        object[] keys = slotKey is KeyChoices options ? options.Keys.ToArray() : [slotKey];
        if (keys.Length == 0 || keys.Any(k => k is not (string or long or bool))) return;
        LuaType Update(LuaType branch,int depth)
        {
            if (branch is UnionType variants) return LuaType.UnionOf(variants.Types.Select(t => Update(t,depth)).ToArray());
            var obj = branch.Equals(LuaType.Table) ? new ObjectType([]) : branch as ObjectType;
            if (obj == null || (!raw && (obj.Metatable != null || obj.NewIndex != null))) return branch;
            if (depth == path.Length) return JoinTableFields(keys.Select(k => (LuaType)WriteField(obj,k,value,declaration)).ToArray());
            var part = path[depth];
            var child = obj.Fields.FirstOrDefault(f => f.Name == part);
            return child == null ? obj : WriteField(obj,part,Update(child.ValueType,depth+1));
        }
        // Only aliases of the same decision are definitely written.
        foreach (var (symbol,ids) in state.TableChoices)
        {
            if (!ids.Any(decision.Contains)) continue;
            foreach (var id in ids.Where(decision.Contains))
            {
                var shape = state.ChoiceShapes.GetValueOrDefault((symbol,id),Shape(state,id));
                var next = Update(shape,0);
                state.ChoiceShapes[(symbol,id)] = ReferenceEquals(ids,decision) ? next : JoinTableFields([shape,next]);
            }
            state[symbol] = LuaType.UnionOf(ids.Select(id => state.ChoiceShapes.GetValueOrDefault((symbol,id),Shape(state,id))).ToArray());
        }
        var destinations = new HashSet<(int Id,int Depth)>();
        foreach (var id in decision)
        {
            int destination = id, depth = 0;
            while (depth < path.Length && state.Children.TryGetValue((destination,path[depth]),out var childId))
            {
                destination = childId;
                depth++;
            }
            destinations.Add((destination,depth));
        }
        foreach (var (destination,depth) in destinations)
        {
            var original = Shape(state,destination);
            var next = Update(original,depth);
            SetShape(state,destination,destinations.Count == 1 ? next : JoinTableFields([original,next]));
        }
    }

    private void Transfer(SyntaxNode stmt, State state)
    {
            if(stmt.SyntaxKind==Comment) { CastComment(stmt,state); return; }
            RecordReads(stmt,state);
            if (stmt.SyntaxKind == ForRangeStat) BindIteration(stmt, state);
            if (stmt.SyntaxKind == FuncStat && (_collectExportMethods || FindLeadingDocs(stmt).Any(d=>d.FirstChild(DocTagReturnCast)!=null)) && stmt.FirstChild(IndexExpr) is { } index &&
                IndexKey(index) is { } methodName && TableIdentity(Operands(index).FirstOrDefault(), state) is int methodOwner &&
                stmt.FirstChild(ClosureExpr) is { } methodBody && InferFunction(stmt, methodBody) is FunctionType methodType)
                state.Methods[(methodOwner, methodName)] = new(Allocation(methodBody.Start), methodBody, methodType);
            if (stmt.SyntaxKind == CallExprStat && stmt.FirstChild(CallExpr) is { } direct)
                ApplyCallEffects(direct, state);
            else if (stmt.SyntaxKind is LocalStat or AssignStat)
            {
                foreach (var rhsCall in CollectAssignValues(stmt))
                {
                    if (rhsCall.SyntaxKind == CallExpr) ApplyCallEffects(rhsCall,state);
                    else EvaluateOperators(rhsCall,state);
                }
            }
            else if (stmt.SyntaxKind == ReturnStat && Operands(stmt).LastOrDefault() is { SyntaxKind: CallExpr } tail &&
                Operands(tail).FirstOrDefault() is { SyntaxKind: IndexExpr } unpackTarget && IndexKey(unpackTarget) is "unpack")
                ApplySequenceCall(tail, state);
            if (stmt.SyntaxKind == CallExprStat && stmt.FirstChild(SetmetatableCallExpr) is { } set &&
                set.FirstChild(CallArgList) is { } list && Operands(list).Count() == 2 &&
                set.FirstChild(NameExpr) is { } callee && VisibleDeclaration(callee) == null &&
                Operands(list).First() is { SyntaxKind: NameExpr } receiver && VisibleDeclaration(receiver) is { } target)
            {
                if (state.GetValueOrDefault(target, target.Type) is ObjectType { Metatable: ObjectType installed } &&
                    installed.Fields.Any(f => f.Name == "__metatable" && !f.ValueType.Equals(LuaType.Nil) &&
                        !f.ValueType.Equals(LuaType.Unknown) && !f.ValueType.Equals(LuaType.Any) && f.ValueType is not (NullableType or UnionType)))
                    return;
                if (state.Tables.TryGetValue(target, out var targetId)) LinkMeta(set, targetId, state);
                state.UpdateTable(target, InferMetatable(set, _root.InnermostAt(set.Start)));
            }
            else if (stmt.SyntaxKind == CallExprStat && stmt.FirstChild(CallExpr) is { } rawCall &&
                rawCall.FirstChild(NameExpr) is { } rawName && rawName.NameText() == "rawset" && VisibleDeclaration(rawName) == null &&
                rawCall.FirstChild(CallArgList) is { } rawArgs && Operands(rawArgs).ToArray() is [var receiverRaw,var indexRaw,var valueRaw] &&
                ExportRoot(receiverRaw,out var rawPath) is { } rawRoot && VisibleDeclaration(rawRoot) is { } rawBinding &&
                state.TableChoices.TryGetValue(rawBinding,out var rawDecision))
            {
                var token = indexRaw.ChildTokens().FirstOrDefault(t => t.TokenKind is TkString or TkLongString);
                WriteCandidates(state,rawDecision,rawPath.ToArray(),KnownKey(indexRaw),ExportValue(valueRaw),token,true);
            }
            else if (stmt.SyntaxKind == CallExprStat && stmt.FirstChild(CallExpr) is { } raw &&
                raw.FirstChild(NameExpr)?.NameText() == "rawset" && TryRawAccess(raw, _root.InnermostAt(raw.Start), out var owner, out var updated) && owner != null)
            {
                var argsRaw = Operands(raw.FirstChild(CallArgList)).ToArray();
                if (state.Tables.TryGetValue(owner, out var parent) && LiteralKey(argsRaw[1]) is { } keyRaw && updated is ObjectType shapeRaw)
                {
                    if (argsRaw[2].SyntaxKind is TableObjectExpr or TableArrayExpr or TableEmptyExpr || TableIdentity(argsRaw[2], state) != null)
                        updated = WriteField(shapeRaw, keyRaw, TableValue(argsRaw[2], state, state, parent, keyRaw));
                    else
                    {
                        state.Children.Remove((parent, keyRaw));
                        if (FunctionValue(argsRaw[2], state) is { } method) state.Methods[(parent,keyRaw)] = method;
                        else state.Methods.Remove((parent,keyRaw));
                    }
                }
                state.UpdateTable(owner, updated);
                if (state.Tables.TryGetValue(owner, out var metaId)) RefreshMeta(state,metaId,LiteralKey(argsRaw[1]));
            }
            else if (stmt.SyntaxKind == AssignStat)
            {
                var input = new State(state);
                var compound = stmt.ChildTokens().FirstOrDefault(t => t.TokenKind.IsCompoundAssignOp());
                var separator = compound ?? stmt.FirstToken(TkAssign);
                var rhs = compound == null ? CollectAssignValues(stmt) : Operands(stmt).Where(n => n.Start >= compound.End).ToList();
                var lhs = Operands(stmt).TakeWhile(n => n.Start < separator?.Start).ToArray();
                foreach(var write in lhs)
                {
                    InvalidateCastMembers(write,state);
                    if (write.SyntaxKind==NameExpr && VisibleDeclaration(write) is {Kind:SymbolKind.Global} global && global.Range.Start==write.Start &&
                        rhs.ElementAtOrDefault(Array.IndexOf(lhs,write)) is {SyntaxKind:TableObjectExpr} initializer)
                    {
                        foreach(var (key,pending) in input.MemberCasts)
                        {
                            if (key.root!=-1 && key.root!=write.Start || !key.path.StartsWith(global.Name+".",StringComparison.Ordinal)) continue;
                            var parts=key.path.Split('.');
                            if (parts.Length==3 && initializer.Descendants().Any(n=>n.FirstToken(TkName)?.Text==parts[1] && n.FirstChild(TableEmptyExpr)!=null))
                                state.MemberCasts[(write.Start,key.path)]=pending;
                        }
                    }
                }
                if (compound == null)
                for (int slot=0;slot<Math.Min(lhs.Length,rhs.Count);slot++)
                {
                    var site=lhs[slot];
                    if (site.SyntaxKind==NameExpr && VisibleDeclaration(site) is {Kind:SymbolKind.Local} bindingSite &&
                        BranchValue(site,input) is NamedType or GenericType && rhs[slot].SyntaxKind==TableObjectExpr)
                        foreach (var entry in rhs[slot].ChildrenOfKind(TableFieldAssign))
                            if (entry.FirstToken(TkName) is {} fieldName && entry.FirstChild(LiteralExpr) is {} fieldValue)
                                state.MemberCasts[(bindingSite.Range.Start,site.NameText()+"."+fieldName.Text)]=LiteralKey(fieldValue) is {} constantField ? new LiteralType(constantField) : InferLiteral(fieldValue);
                    if (TypeFromDocs(stmt)!=null || site.SyntaxKind!=IndexExpr || rhs[slot].SyntaxKind!=LiteralExpr || LiteralKey(rhs[slot]) is not {} literal || MemberIdentity(site) is not {} id) continue;
                    var ownerExpr=Operands(site).FirstOrDefault();
                    bool groupedOwner=ownerExpr?.SyntaxKind==ParenExpr;
                    while (ownerExpr?.SyntaxKind==ParenExpr) ownerExpr=Operands(ownerExpr).FirstOrDefault();
                    if (ownerExpr?.SyntaxKind==NameExpr && VisibleDeclaration(ownerExpr) is {Kind:SymbolKind.Local} local &&
                        Initializer(local)?.SyntaxKind==TableEmptyExpr && local.Type.Equals(LuaType.Table) &&
                        (groupedOwner || _emmyrc.LoadStandardLibrary && StdLib.IsLibrary(local.Name)))
                        state.MemberCasts[id]=new LiteralType(literal);
                    else if (ownerExpr?.SyntaxKind==IndexExpr && (id.root<0 || id.root>site.Start))
                        state.MemberCasts[id]=new LiteralType(literal);
                }
                if(compound==null)
                    for(int j=0;j<Math.Min(lhs.Length,rhs.Count);j++)
                        if(lhs[j].SyntaxKind==IndexExpr && MemberIdentity(lhs[j]) is {root:>=0} member &&
                            Operands(lhs[j]).FirstOrDefault() is {} targetNode && BranchValue(targetNode,input) is NamedType or UnionType &&
                            rhs[j].SyntaxKind==LiteralExpr && LiteralKey(rhs[j]) is {} literalValue)
                            state.MemberCasts[member]=InferLiteral(rhs[j]);
                var sources = lhs.Length > rhs.Count ? rhs.ToArray() : null;
                LuaType computed = null;
                Func<LuaType,LuaType> compoundResult = null;
                if (compound != null && lhs.Length == 1 && rhs.Count == 1)
                {
                    var op = compound.TokenKind switch
                    {
                        TkPlusAssign => TkPlus, TkMinusAssign => TkMinus, TkStarAssign => TkMul,
                        TkSlashAssign => TkDiv, TkPercentAssign => TkMod, TkCaretAssign => TkPow,
                        TkDoubleSlashAssign => TkIDiv, TkPipeAssign => TkBitOr, TkAmpAssign => TkBitAnd,
                        TkShiftLeftAssign => TkShl, TkShiftRightAssign or TkShrArithmeticAssign => TkShr,
                        TkConcatAssign => TkConcat, TkXorAssign => TkBitXor,
                        _ => throw new InvalidOperationException()
                    };
                    var scope = _root.InnermostAt(stmt.Start);
                    var leftType = InferExpr(lhs[0], scope);
                    if (lhs[0].SyntaxKind == IndexExpr && IndexKey(lhs[0]) is { } fixedKey &&
                        TableIdentity(Operands(lhs[0]).FirstOrDefault(),input) is int proxyId &&
                        input.Methods.TryGetValue((proxyId,MetaHook.Read),out var getter) && Shape(input,proxyId) is ObjectType proxy)
                        leftType = GetterResult(getter,input,proxyId,proxy,fixedKey,lhs[0].Start) ?? leftType;
                    var rightType = InferExpr(rhs[0], scope);
                    compoundResult = left => BinaryResult(left,op,rightType);
                    computed = compoundResult(leftType);
                    if (ApplyOperator(stmt,op,[lhs[0],rhs[0]],state))
                    {
                        computed = _sequenceResults[stmt.Range].Type;
                        compoundResult = _ => computed;
                    }
                }
                for (int i=0;i<lhs.Length;i++)
                {
                    if (lhs[i].SyntaxKind == IndexExpr && i < rhs.Count && Operands(lhs[i]).ToArray() is [var baseExpr,var subscript] &&
                        (ProxyChoiceWrite(baseExpr,subscript,rhs[i],state,input,compoundResult) ||
                         ChoiceWrite(baseExpr,subscript,rhs[i],state,input,compoundResult))) continue;
                    if (lhs[i].SyntaxKind == IndexExpr && IndexKey(lhs[i]) is { } key &&
                        Operands(lhs[i]).FirstOrDefault() is { } receiverNode &&
                        TableIdentity(receiverNode, input) is int table)
                    {
                        if (WriteDestination(state, table, key) is not int destination) continue;
                        table = destination;
                        var current = Shape(state, table);
                        if (current is not ObjectType && !current.Equals(LuaType.Table)) continue;
                        var obj = current as ObjectType ?? LocalExport(receiverNode,stmt.Start) as ObjectType ?? new ObjectType([]);
                        var fieldResult = computed;
                        var tail = rhs.LastOrDefault();
                        var extraSlot = i - rhs.Count + 1;
                        int? extraChild = null;
                        if (extraSlot > 0)
                        {
                            fieldResult = tail?.FirstToken(TkDots) != null ? LuaType.Unknown : LuaType.Nil;
                            if (tail?.SyntaxKind == CallExpr)
                            {
                                if (_unpacked.TryGetValue(tail.Range, out var expandedFields))
                                    (fieldResult, extraChild) = EvaluatedSlot(expandedFields, extraSlot);
                                else if (Operands(tail).FirstOrDefault() is { } targetExpr)
                                {
                                    var tailScope = _root.InnermostAt(tail.Start);
                                    if (CallTarget(InferExpr(targetExpr, tailScope), targetExpr) is { } targetFn)
                                        fieldResult = FunctionType.SlotAt(Instantiate(targetFn, tail, tailScope).Returns, extraSlot);
                                }
                            }
                        }
                        if (!(key is string name && obj.OwnKeys != null ? obj.OwnKeys.Contains(name) :
                            obj.Fields.Any(f => Equals(FieldKey(f), key))))
                        {
                            if (state.Methods.TryGetValue((table, MetaHook.Write), out var setter))
                            {
                                InvokeSetter(setter, table, key, rhs.ElementAtOrDefault(i), state, input, fieldResult, extraChild);
                                continue;
                            }
                            if (obj.NewIndex != null) continue;
                        }
                        if (extraSlot > 0)
                        {
                            state.Methods.Remove((table, key));
                            state.Children.Remove((table, key));
                            if (extraChild is int nestedId && !Reaches(state, nestedId, table)) state.Children[(table,key)] = nestedId;
                            if (tail?.SyntaxKind == CallExpr && _returnedFunctions.TryGetValue(tail.Range, out var targets) &&
                                targets.TryGetValue(extraSlot, out var method)) state.Methods[(table,key)] = method;
                            SetShape(state, table, WriteField(obj, key, fieldResult));
                            RefreshMeta(state, table, key);
                            continue;
                        }
                        if (computed != null)
                        {
                            state.Methods.Remove((table, key));
                            state.Children.Remove((table, key));
                            if (_sequenceResults.TryGetValue(stmt.Range,out var operation) && operation.Child is int child && !Reaches(state,child,table))
                                state.Children[(table,key)] = child;
                            if (FunctionValue(stmt,state) is { } returned) state.Methods[(table,key)] = returned;
                        }
                        var value = computed ?? TableValue(rhs[i], state, input, table, key);
                        var contract=AnnotationSlot(stmt,i,TypeFromDocs(stmt));
                        var rejected=contract!=null && !CheckContract(contract,value);
                        SetShape(state, table, WriteField(obj,key,rejected ? contract : value,constant: computed == null && !rejected ? LiteralKey(rhs[i]) : null));
                        RefreshMeta(state,table,key);
                        continue;
                    }
                    if (lhs[i].SyntaxKind == IndexExpr && i < rhs.Count &&
                        ExportRoot(Operands(lhs[i]).FirstOrDefault(),out var route) is { } alias && VisibleDeclaration(alias) is { } binding &&
                        input.TableChoices.TryGetValue(binding,out var decision))
                    {
                        var value = computed ?? ExportValue(rhs[i]);
                        var slotKey = IndexKey(lhs[i]) ?? KnownKey(Operands(lhs[i]).ElementAtOrDefault(1));
                        WriteCandidates(state,decision,route.ToArray(),slotKey,value,ExportKey(lhs[i]));
                        continue;
                    }
                    if (lhs[i].SyntaxKind != NameExpr || VisibleDeclaration(lhs[i]) is not { } symbol) continue;
                    state.Rows.Remove(symbol);
                    state.Protected.Remove(symbol);
                    foreach (var result in state.Protected.Where(p => p.Value.Status == symbol).Select(p => p.Key).ToArray())
                        state.Protected.Remove(result);
                    if (computed != null)
                    {
                        TrackTable(state, symbol, _sequenceResults.ContainsKey(stmt.Range) ? stmt : null, input);
                        state[symbol] = computed;
                        continue;
                    }
                    // Keep an annotated global's contract visible to subsequent reads in this file.
                    if (symbol.Kind==SymbolKind.Global && symbol.Range.Start==lhs[i].Start &&
                        AnnotationSlot(stmt,i,TypeFromDocs(stmt)) is NamedType or IntersectionType)
                    {
                        TrackTable(state,symbol,null,input);
                        state[symbol]=symbol.Type;
                        continue;
                    }
                    if (i == 0 && TypeFromDocs(stmt) is ModuleType moduleRef)
                    {
                        TrackTable(state, symbol, null, input);
                        state[symbol] = moduleRef;
                        continue;
                    }
                    TrackTable(state,symbol,rhs.ElementAtOrDefault(i),input);
                    if (i >= rhs.Count)
                    {
                        // Lua pads a short assignment with nil. Only the final bare call
                        // can supply additional values; evaluated results win over signatures.
                        if (!BindExpandedArgument(state, symbol, sources, i))
                            state[symbol] = rhs.LastOrDefault()?.FirstToken(TkDots) != null ? LuaType.Unknown : LuaType.Nil;
                        continue;
                    }
                    state[symbol] = rhs[i].SyntaxKind is TableObjectExpr or TableArrayExpr
                        ? InitializeTable(rhs[i], state, input) : InferExpr(rhs[i],_root.InnermostAt(rhs[i].Start));
                    if(rhs[i].SyntaxKind==LiteralExpr && symbol.Kind==SymbolKind.Local && symbol.Type.Equals(LuaType.Nil) && stmt.Parent?.Range==symbol.Syntax?.Parent?.Parent?.Range && LiteralKey(rhs[i]) is string assignedText)
                        state[symbol]=new LiteralType(assignedText);
                    if (rhs[i].SyntaxKind==LiteralExpr && LiteralKey(rhs[i]) is long numberValue && symbol.Kind==SymbolKind.Local &&
                        (symbol.Type.Equals(LuaType.Never) || symbol.Type is NullableType && !TypeCheck.IsAssignable(symbol.Type,LuaType.Integer)))
                        state[symbol]=new LiteralType(numberValue);
                    if (rhs[i].SyntaxKind==ClosureExpr && symbol.Type is UnionType && state[symbol].Equals(LuaType.Unknown))
                        state[symbol]=InferFunction(stmt,rhs[i]);
                    if (rhs[i].SyntaxKind==LiteralExpr && symbol.Type is UnionType declaredChoices &&
                        (input.GetValueOrDefault(symbol) is LiteralType || !TypeCheck.IsAssignable(declaredChoices,LuaType.String)) &&
                        LiteralKey(rhs[i]) is string literalText) state[symbol]=new LiteralType(literalText);
                    if (rhs[i].SyntaxKind == BinaryExpr && symbol.Kind == SymbolKind.Local &&
                        rhs[i].ChildTokens().Any(t=>t.TokenKind is TkPlus or TkMinus or TkMul or TkDiv or TkIDiv or TkMod or TkPow) &&
                        Operands(rhs[i]).Any(n=>n.SyntaxKind == IndexExpr && InferExpr(n,_root.InnermostAt(n.Start)).Equals(LuaType.Unknown)
                            && Operands(n).FirstOrDefault() is { SyntaxKind:NameExpr } owner && ResolveValueDeclaration(owner)==null))
                        state[symbol] = input.GetValueOrDefault(symbol,symbol.Type);
                    if (rhs[i].SyntaxKind == TableEmptyExpr && state[symbol].Equals(LuaType.Table))
                    {
                        var declared = symbol.Type is NullableType opt ? opt.Inner : symbol.Type;
                        if (declared is GenericType map && map.Base.Equals(LuaType.Table)) state[symbol] = map;
                        else if (declared is UnionType alternatives)
                        {
                            var maps = alternatives.Types.OfType<GenericType>().Where(t=>t.Base.Equals(LuaType.Table)).ToArray();
                            if (maps.Length > 0 && alternatives.Types.All(t=>t is GenericType || t.Equals(LuaType.False) || t.Equals(LuaType.Nil)))
                                state[symbol] = LuaType.UnionOf(maps);
                        }
                    }
                    if (state[symbol] is ObjectType assignedShape && symbol.Type is NamedType or GenericType &&
                        rhs[i].SyntaxKind is CallExpr or TableObjectExpr && (_classByName.ContainsKey(ClassMembers.Name(symbol.Type)) || _globals?.FindClass(ClassMembers.Name(symbol.Type))!=null))
                    {
                        var present=assignedShape.Fields.Select(f=>f.Name).ToHashSet(StringComparer.Ordinal);
                        var inherited=ClassMembers.Resolve(symbol.Type,n=>_globals?.FindClass(n)??_classByName.GetValueOrDefault(n),FindTypeAlias)
                            .Where(f=>present.Add(f.Name)).Select(f=>new ObjectField(f.Name,f.Type,f.Optional));
                        state[symbol]=assignedShape.WithExportFields(assignedShape.Fields.Concat(inherited).ToArray());
                    }
                    if (rhs[i].SyntaxKind is TableEmptyExpr or TableObjectExpr && symbol.Type is UnionType declaredUnion &&
                        input.TryGetValue(symbol,out var narrowed) && narrowed is NamedType && declaredUnion.Types.Contains(narrowed))
                    {
                        var members=ClassMembers.Resolve(narrowed,n=>_globals?.FindClass(n)??_classByName.GetValueOrDefault(n),FindTypeAlias).ToArray();
                        if(members.Any(f=>f.Type is LiteralType))
                        {
                            var conflict=state[symbol] is ObjectType assigned && assigned.Fields.Any(f=>
                                members.FirstOrDefault(m=>m.Name==f.Name)?.Type is LiteralType selector &&
                                (f.Constant ?? (f.ValueType as LiteralType)?.Value) is {} keyValue && !Equals(keyValue,selector.Value));
                            state[symbol]=conflict?declaredUnion:narrowed;
                        }
                    }
                }
                // Publish the declaration's evaluated slots, not a later conditional reassignment.
                if (_context == 0 && TypeFromDocs(stmt) == null)
                    foreach (var globalSite in lhs.Where(n=>n.SyntaxKind==NameExpr))
                        if (VisibleDeclaration(globalSite) is { Kind:SymbolKind.Global } declared && declared.Range.Start==globalSite.Start &&
                            state.TryGetValue(declared,out var resultType) && (!resultType.Equals(LuaType.Unknown) ||
                            rhs.ElementAtOrDefault(Array.IndexOf(lhs,globalSite)) is {SyntaxKind:NameExpr} protectedRead &&
                            VisibleDeclaration(protectedRead) is {} protectedSymbol && input.Protected.ContainsKey(protectedSymbol) ||
                            rhs.ElementAtOrDefault(Array.IndexOf(lhs,globalSite)) is {} origin && MemberIdentity(origin) is {} sourceKey &&
                            input.Casts.TryGetValue(sourceKey,out var explicitCast) && explicitCast.Equals(LuaType.Unknown)))
                        {
                            declared.DeclarationType=resultType;
                            declared.Type=GlobalResult(stmt,rhs.ElementAtOrDefault(Array.IndexOf(lhs,globalSite)),input,resultType);
                        }
            }
            else if (stmt.SyntaxKind == LocalStat && TypeFromDocs(stmt) == null)
            {
                var initializers = CollectAssignValues(stmt);
                var localNames = stmt.ChildrenOfKind(LocalName).ToArray();
                if (initializers is [var dots] && dots.FirstToken(TkDots)!=null && dots.GetText().Trim()=="...")
                {
                    var closure=stmt.Parent;
                    while (closure!=null && closure.SyntaxKind!=ClosureExpr) closure=closure.Parent;
                    if (closure?.Parent is { SyntaxKind:FuncStat } method)
                    {
                        var signature=InferFunction(method,closure) as FunctionType;
                        var candidates=signature?.Overloads.AsEnumerable() ?? [];
                        if (method.FirstChild(IndexExpr) is {} member && IndexKey(member) is string field && InferSelfType(method) is NamedType self &&
                            _classByName.TryGetValue(self.Name,out var cls))
                            candidates=candidates.Concat(cls.Fields.Where(f=>f.Name==field).Select(f=>f.Type).OfType<FunctionType>());
                        var rows=candidates.Where(f=>!f.Params.Any(IsRest)).Select(f=>f.Params.Skip(f.Params.FirstOrDefault()?.Name=="self" ? 1 : 0).ToArray()).ToArray();
                        for (int j=0;j<localNames.Length;j++)
                        {
                            var types=rows.Where(row=>row.Length>j).Select(row=>ResolveAlias(row[j].Type)).ToArray();
                            if (types.Length>0 && _root.InnermostAt(localNames[j].Start).Symbols.FirstOrDefault(s=>s.Range.Start==localNames[j].Start) is {} slot)
                                state[slot]=types.Any(t=>t.Equals(LuaType.Any) || t is UnionType u && u.Types.Contains(LuaType.Any)) ? LuaType.Any : LuaType.UnionOf(types);
                        }
                    }
                }
                // During declaration binding an inline closure's parameter scope does not exist yet.
                // Recompute all expanded slots once that scope and the caller's flow are available.
                if (initializers.Count > 0 && localNames.Length > initializers.Count &&
                    initializers[^1] is { SyntaxKind: CallExpr } lastCall && !_unpacked.ContainsKey(lastCall.Range) &&
                    lastCall.FirstChild(CallArgList)?.FirstChild(ClosureExpr) != null && Operands(lastCall).FirstOrDefault() is { } invokedTarget)
                {
                    var callScope = _root.InnermostAt(lastCall.Start);
                    if (CallTarget(InferExpr(invokedTarget,callScope),invokedTarget) is { TypeParameters.Count: > 0 } signature)
                    {
                        var expanded = Instantiate(signature,lastCall,callScope).Returns;
                        for (int n=initializers.Count;n<localNames.Length;n++)
                        {
                            var slot = callScope.Symbols.FirstOrDefault(s => s.Range.Start == localNames[n].Start);
                            if (slot == null) continue;
                            state[slot] = FunctionType.SlotAt(expanded, n - initializers.Count + 1);
                            if (_context == 0) slot.Type = state[slot];
                        }
                    }
                }
                foreach (var (name,value) in localNames.Zip(initializers))
                {
                    var local = _root.InnermostAt(name.Start).Symbols.FirstOrDefault(s => s.Range.Start == name.Start);
                    if (local != null)
                    {
                        TrackTable(state,local,value,state);
                        if(value.SyntaxKind==BinaryExpr && (value.FirstToken(TkEq)!=null || value.FirstToken(TkNe)!=null))
                        {
                            var sides=Operands(value).ToArray();
                            if(sides.Any(p=>p.SyntaxKind==LiteralExpr && p.FirstToken(TkNil)!=null) &&
                                sides.FirstOrDefault(p=>p.SyntaxKind==IndexExpr) is {} access && MemberIdentity(access) is {root:>=0} memberKey &&
                                BranchValue(access,state) is NullableType field)
                                state.Predicates[local]=(memberKey,field.Inner,value.FirstToken(TkNe)!=null);
                        }
                        var typeAlias = value.SyntaxKind == TypeCallExpr && UnshadowedCall(value);
                        var origin = typeAlias ? value.FirstChild(CallArgList)?.FirstChild(NameExpr) : value;
                        if (origin?.SyntaxKind == NameExpr && VisibleDeclaration(origin) is { } source &&
                            state.Rows.TryGetValue(source,out var link))
                            state.Rows[local] = typeAlias ? link with { IsTypeName=true } : link;
                        if (value.SyntaxKind is TableObjectExpr or TableArrayExpr && local.Type.Equals(LuaType.Table))
                        {
                            if (InitializeTable(value, state, state) is ObjectType shape) state[local] = shape;
                        }
                    }
                    LuaType inferred;
                    if (_inlineCasts.ContainsKey((value.Range,value.SyntaxKind)) || _castMemberReads.ContainsKey(value.Range))
                        inferred=InferExpr(value,_root.InnermostAt(value.Start));
                    else if (value.SyntaxKind is CallExpr or ParenExpr or UnaryExpr or BinaryExpr && _sequenceResults.TryGetValue(value.Range, out var sequence)) inferred = sequence.Type;
                    else if (value.SyntaxKind == NameExpr && _flowReads.TryGetValue(value.Start, out var read)) inferred = read;
                    else if (value.SyntaxKind == CallExpr && value.FirstChild(CallArgList)?.FirstChild(ClosureExpr) != null)
                        inferred = InferExpr(value, _root.InnermostAt(value.Start));
                    else if (value.SyntaxKind == BinaryExpr && IsAnd(value))
                        inferred = InferExpr(value, _root.InnermostAt(value.Start));
                    else if (value.SyntaxKind is IndexExpr or CallExpr or SetmetatableCallExpr &&
                        value.Descendants().Any(n => n.SyntaxKind == NameExpr && _flowReads.ContainsKey(n.Start)))
                        inferred = InferExpr(value, _root.InnermostAt(value.Start));
                    else continue;
                    var symbol = _root.InnermostAt(name.Start).Symbols.FirstOrDefault(s => s.Range.Start == name.Start);
                    if (symbol != null)
                    {
                        // Snapshot scalar reads and table aliases before later calls or rebindings.
                        if (value.SyntaxKind is NameExpr or IndexExpr || _context != 0) state[symbol] = inferred;
                        if (_context == 0) symbol.Type = inferred;
                    }
                }
            }
            else if (stmt.SyntaxKind == CallExprStat && stmt.FirstChild(AssertCallExpr) is { } assertion &&
                UnshadowedCall(assertion) && assertion.FirstChild(CallArgList) is { } args)
                Refine(Operands(args).FirstOrDefault(),state,true);
            if (stmt.SyntaxKind is LocalStat or AssignStat)
            {
                BindUnpacked(stmt, state);
                BindProtectedResults(stmt, state);
            }
    }

    internal HashSet<int> ReachableModuleReturns { get; private set; }

    private sealed class Point(SyntaxNode statement)
    {
        public SyntaxNode Statement = statement;
        public SyntaxNode Test;
        public List<(Point Target, bool Truth)> Edges = [];
        public State Input;
        public Action<State> Expand;
        public Action<State> Enter;
    }

    private readonly HashSet<int> _fallThrough = [];
    private bool? CompareConstants(SyntaxNode expr, SyntaxNode left, SyntaxNode right)
    {
        if (left.SyntaxKind != LiteralExpr || right.SyntaxKind != LiteralExpr ||
            LiteralKey(left) is not {} a || LiteralKey(right) is not {} b) return null;
        if (expr.FirstToken(TkEq)!=null) return Equals(a,b);
        if (expr.FirstToken(TkNe)!=null) return !Equals(a,b);
        if (a is not long x || b is not long y) return null;
        if (expr.FirstToken(TkLt)!=null) return x<y;
        if (expr.FirstToken(TkLe)!=null) return x<=y;
        if (expr.FirstToken(TkGt)!=null) return x>y;
        if (expr.FirstToken(TkGe)!=null) return x>=y;
        return null;
    }

    private bool? ConditionTruth(SyntaxNode expr, State state = null)
    {
        if (expr == null) return null;
        switch (expr.SyntaxKind)
        {
            case ParenExpr: return ConditionTruth(Operands(expr).FirstOrDefault(), state);
            case UnaryExpr when expr.FirstToken(TkNot)!=null: return !ConditionTruth(Operands(expr).FirstOrDefault(), state);
            case LiteralExpr: return TruthOf(InferLiteral(expr));
            case NameExpr when state != null && VisibleDeclaration(expr) is { } local:
                if (state.KnownConstants.TryGetValue(local, out var constant) && constant is bool flag) return flag;
                if (state.TryGetValue(local, out var current) && current is LiteralType) return TruthOf(current);
                break;
            case TableObjectExpr or TableEmptyExpr or TableArrayExpr or ClosureExpr: return true;
            case CallExpr when Operands(expr).FirstOrDefault() is { SyntaxKind:NameExpr } callee &&
                state != null && VisibleDeclaration(callee) is { } symbol:
                var target = state.GetValueOrDefault(symbol, symbol.Type);
                var candidates = target is UnionType union ? union.Types : new[] { target };
                bool? known = null;
                foreach (var candidate in candidates)
                {
                    if (candidate is not FunctionType { Overloads.Count: 0, UnionBranches.Count: 0 } fn ||
                        fn.Returns.FirstOrDefault() is not { } result || TruthOf(result) is not bool value ||
                        known.HasValue && known.Value != value) return null;
                    known = value;
                }
                return known;
            case BinaryExpr when Operands(expr).ToArray() is [var left,var right]:
                if (state!=null && left.SyntaxKind==NameExpr && (expr.FirstToken(TkEq)!=null || expr.FirstToken(TkNe)!=null) &&
                    LiteralKey(right) is string kind && VisibleDeclaration(left) is {} alias && !_lastWrite.ContainsKey(alias) &&
                    Initializer(alias) is { SyntaxKind:TypeCallExpr } origin && UnshadowedCall(origin) &&
                    origin.FirstChild(CallArgList)?.FirstChild(NameExpr) is {} argument && VisibleDeclaration(argument) is {} source &&
                    StableBetween(source,origin.Start,expr.Parent?.SyntaxKind==ElseIfClauseStat ? expr.Parent.Parent.Start : expr.Start) && state.TryGetValue(source,out var narrowed))
                {
                    var knownKind=narrowed switch { FunctionType=>"function", GenericType or ArrayType or ObjectType=>"table", _=>null };
                    if (knownKind!=null) return (knownKind==kind)==(expr.FirstToken(TkEq)!=null);
                }
                if (CompareConstants(expr,left,right) is bool comparison) return comparison;
                if (IsAnd(expr)) return ConditionTruth(left, state) & ConditionTruth(right, state);
                if (IsOr(expr)) return ConditionTruth(left, state) | ConditionTruth(right, state);
                break;
        }
        return null;
    }

    private (Point Start,Point Exit,List<Point> Points) BuildGraph(SyntaxNode block,bool invoked,bool expandLoops)
    {
        var exit = new Point(null);
        var points = new List<Point>();
        var expansionBudget = 256;
        Point Build(SyntaxNode body, Point next, Point stop, Point again, Dictionary<string,Point> outer)
        {
            if (body == null) return next;
            var labels = new Dictionary<string,Point>(outer);
            var statements=body.ChildNodes().Where(s=>s.SyntaxKind is not (EmptyStat or Comment));
            if(_castNodes.TryGetValue(body.Range,out var casts)) statements=statements.Concat(casts).OrderBy(s=>s.Start);
            var nodes=statements.Select(s=>new Point(s)).ToList();
            points.AddRange(nodes);
            foreach (var p in nodes)
                if (p.Statement.SyntaxKind == LabelStat && p.Statement.NameText() is { } label) labels[label] = p;
            foreach (var p in nodes.AsEnumerable().Reverse())
            {
                var s = p.Statement;
                var entry = p;
                Point BranchBody(SyntaxNode clause)
                {
                    if (clause == null) return next;
                    if (clause.FirstChild(Block) is {} inner) return Build(inner,next,stop,again,labels);
                    var head=next;
                    foreach (var comment in clause.ChildrenOfKind(Comment).Reverse())
                    {
                        if (!comment.ChildrenOfKind(DocTagCast).Any(tag=>Operands(tag).Any())) continue;
                        var cast = new Point(comment);
                        cast.Edges.Add((head,true));
                        points.Add(cast);
                        head=cast;
                    }
                    return head;
                }
                void Branch(Point test, Point yes, Point no)
                {
                    test.Test = Operands(test.Statement).FirstOrDefault();
                    var known = ConditionTruth(test.Test);
                    if (known != false) test.Edges.Add((yes,true));
                    if (known != true) test.Edges.Add((no,false));
                }
                switch (s.SyntaxKind)
                {
                    case ReturnStat:
                        if (invoked) p.Edges.Add((exit, true));
                        break;
                    case CallExprStat when UnshadowedCall(s.FirstChild(ErrorCallExpr)): break;
                    case CallExprStat when s.FirstChild(CallExpr) is {} invocation && Operands(invocation).FirstOrDefault() is { SyntaxKind:NameExpr } callee &&
                        VisibleDeclaration(callee)?.Type is FunctionType { Overloads.Count:0, UnionBranches.Count:0 } fn &&
                        fn.DeclaredReturns.FirstOrDefault()?.Equals(LuaType.Never)==true: break;
                    case BreakStat: p.Edges.Add((stop ?? next,true)); break;
                    case ContinueStat: p.Edges.Add((again ?? next,true)); break;
                    case GotoStat: p.Edges.Add((labels.GetValueOrDefault(s.NameText() ?? "",next),true)); break;
                    case DoStat: p.Edges.Add((Build(s.FirstChild(Block),next,stop,again,labels),true)); break;
                    case IfStat:
                        var alternative = BranchBody(s.FirstChild(ElseClauseStat));
                        foreach (var clause in s.ChildrenOfKind(ElseIfClauseStat).Reverse())
                        {
                            var test = new Point(clause);
                            Branch(test,BranchBody(clause),alternative);
                            alternative = test;
                        }
                        Branch(p,BranchBody(s),alternative);
                        break;
                    case WhileStat: Branch(p,Build(s.FirstChild(Block),p,next,p,labels),next); break;
                    case RepeatStat:
                        entry = Build(s.FirstChild(Block),p,next,p,labels);
                        Branch(p,next,entry);
                        points.Remove(p); // The condition may be skipped by break.
                        break;
                    case ForRangeStat when expandLoops && CanExpandIteration(s):
                        // Delay construction until the incoming table identities are available.
                        var after = next;
                        p.Expand = input =>
                        {
                            var bodyNode = s.FirstChild(Block);
                            var steps = IterationSteps(s, input, expansionBudget);
                            if (steps == null)
                            {
                                p.Edges.Add((Build(bodyNode, p, after, p, labels), true));
                                p.Edges.Add((after, false));
                                return;
                            }
                            expansionBudget -= steps.Count;
                            var tail = after;
                            foreach (var step in steps.AsEnumerable().Reverse())
                            {
                                var bind = new Point(null) { Enter = step };
                                bind.Edges.Add((Build(bodyNode, tail, after, tail, labels), true));
                                tail = bind;
                            }
                            p.Edges.Add((tail, true));
                        };
                        break;
                    case ForStat or ForRangeStat:
                        p.Edges.Add((Build(s.FirstChild(Block),p,next,p,labels),true));
                        p.Edges.Add((next,false));
                        break;
                    default: p.Edges.Add((next,true)); break;
                }
                next = entry;
            }
            return next;
        }
        return (Build(block,exit,null,null,new()),exit,points);
    }

    // Walk the same graph without executing flow transfers during callback inference.
    private (HashSet<int> Returns,bool FallsThrough) CallbackPaths(SyntaxNode body)
    {
        var (start,exit,_) = BuildGraph(body,false,false);
        var seen = new HashSet<Point>();
        var pending = new Stack<Point>();
        var returns = new HashSet<int>();
        pending.Push(start);
        while (pending.TryPop(out var point))
        {
            if (!seen.Add(point)) continue;
            if (point.Statement?.SyntaxKind == ReturnStat) returns.Add(point.Statement.Start);
            foreach (var (next,_) in point.Edges) pending.Push(next);
        }
        return (returns,seen.Contains(exit));
    }

    private State AnalyzeBlock(SyntaxNode block, State initial, bool invoked = false, Action<Point, State> onExit = null)
    {
        var (start,exit,points) = BuildGraph(block,invoked,true);
        var pending = new Queue<Point>();
        var optionalLoopExits=new Dictionary<Point,List<(SyntaxNode Loop,State Entry)>>();
        start.Input = initial;
        pending.Enqueue(start);
        while (pending.TryDequeue(out var p))
        {
            if (p == exit) continue;
            _flowPoint = p;
            var output = new State(p.Input);
            if (p.Enter != null) p.Enter(output);
            else if (p.Test != null) RecordReads(p.Test,output);
            else Transfer(p.Statement,output);
            if (!invoked && block.Parent?.SyntaxKind == Chunk && p.Statement?.SyntaxKind == ReturnStat)
            {
                _moduleExit = new State(output);
                if (_collectExportMethods) _moduleExits[p.Statement.Start] = _moduleExit;
                _exportChildren[p.Statement.Start] = new(output.Children);
            }
            p.Expand?.Invoke(output);
            p.Expand = null;
            // A callable can be rebound after declaration. Only prune its edges with the incoming flow state.
            var decision = ConditionTruth(p.Test, output);
            foreach (var (target,truth) in p.Edges)
            {
                if (decision.HasValue && decision.Value != truth) continue;
                if (_hookDepth > 0 && p.Test?.SyntaxKind == BinaryExpr &&
                    (p.Test.FirstToken(TkEq) != null || p.Test.FirstToken(TkNe) != null) &&
                    Operands(p.Test).ToArray() is [var left, var rightOperand] &&
                    LiteralKey(left) is { } a && LiteralKey(rightOperand) is { } b &&
                    (Equals(a,b) == (p.Test.FirstToken(TkEq) != null)) != truth) continue;
                var edge = new State(output);
                if (decision.HasValue && p.Test?.SyntaxKind==CallExpr && p.Edges.Any(e=>e.Item2!=truth && e.Item1.Statement?.SyntaxKind==Comment))
                    foreach (var skipped in p.Edges.Where(e=>e.Item2!=truth && e.Item1.Statement?.SyntaxKind==Comment))
                        foreach (var tag in skipped.Item1.Statement.ChildrenOfKind(DocTagCast))
                            if (Operands(tag).FirstOrDefault() is { SyntaxKind:NameExpr } castSite && VisibleDeclaration(castSite) is {} original &&
                                (edge.KnownConstants.GetValueOrDefault(original) ?? (!_lastWrite.ContainsKey(original) && Initializer(original) is {} init ? LiteralKey(init) : null)) is string literal &&
                                edge.GetValueOrDefault(original,original.Type).Equals(LuaType.String))
                                edge[original]=new LiteralType(literal);
                if (truth && p.Statement?.SyntaxKind == ForStat && Operands(p.Statement).ElementAtOrDefault(1) is { SyntaxKind:UnaryExpr } bound &&
                    bound.FirstToken(TkLen)!=null && Operands(bound).FirstOrDefault() is {SyntaxKind:NameExpr} sequence)
                    Refine(sequence,edge,true);
                Refine(p.Test,edge,truth);
                if (!truth && !decision.HasValue && p.Statement is {} loop && (loop.SyntaxKind==WhileStat ||
                    loop.SyntaxKind==ForStat && Operands(loop).Take(2).Any(n=>n.SyntaxKind!=LiteralExpr)))
                {
                    if(!optionalLoopExits.TryGetValue(target,out var exits)) optionalLoopExits[target]=exits=[];
                    if(!exits.Any(x=>x.Loop.Start==loop.Start))exits.Add((loop,new State(edge)));
                }
                if(optionalLoopExits.TryGetValue(target,out var loops))
                    foreach(var (ownerLoop,entryState) in loops)
                        if(p.Statement!=null && p.Statement.Start>=ownerLoop.Start && p.Statement.Start<ownerLoop.Range.End)
                            foreach(var item in edge.Keys.Where(k=>k.Kind==SymbolKind.Local && k.Range.Start<ownerLoop.Start && entryState.GetValueOrDefault(k,k.Type).Equals(LuaType.Nil)).ToArray())
                                edge[item]=LuaType.Nil;
                if (target == exit) onExit?.Invoke(p, edge);
                var old = target.Input;
                var merged = old == null ? edge : JoinPaths([old,edge]);
                if (old != null && old.Count == merged.Count && old.Tables.Count == merged.Tables.Count &&
                    old.Casts.Count==merged.Casts.Count && old.Casts.All(k=>k.Value.Equals(merged.Casts.GetValueOrDefault(k.Key))) &&
                    old.Predicates.Count==merged.Predicates.Count && old.Predicates.All(k=>k.Value.Equals(merged.Predicates.GetValueOrDefault(k.Key))) &&
                    old.MemberCasts.Count==merged.MemberCasts.Count && old.MemberCasts.All(k=>k.Value.Equals(merged.MemberCasts.GetValueOrDefault(k.Key))) &&
                    old.ChoiceShapes.Count == merged.ChoiceShapes.Count && old.ChoiceShapes.All(k => SameFlowType(merged.ChoiceShapes.GetValueOrDefault(k.Key),k.Value)) &&
                    old.TableChoices.Count == merged.TableChoices.Count && old.TableChoices.All(k => merged.TableChoices.TryGetValue(k.Key,out var ids) && k.Value.SequenceEqual(ids)) &&
                    old.Functions.Count == merged.Functions.Count && old.Functions.All(k => merged.Functions.GetValueOrDefault(k.Key)?.Id == k.Value.Id) &&
                    old.Links.Count == merged.Links.Count && old.Links.All(k => merged.Links.TryGetValue(k.Key, out var to) && to == k.Value) &&
                    old.Methods.Count == merged.Methods.Count && old.Methods.All(k => merged.Methods.GetValueOrDefault(k.Key)?.Id == k.Value.Id) &&
                    old.Children.Count == merged.Children.Count && old.Children.All(k => merged.Children.TryGetValue(k.Key, out var child) && child == k.Value) &&
                    old.Rows.Count == merged.Rows.Count && old.Rows.All(k=>SameRows(merged.Rows.GetValueOrDefault(k.Key),k.Value)) &&
                    old.Protected.Count == merged.Protected.Count && old.Protected.All(k => merged.Protected.GetValueOrDefault(k.Key) == k.Value) &&
                    old.KnownConstants.Count == merged.KnownConstants.Count && old.KnownConstants.All(k => Equals(merged.KnownConstants.GetValueOrDefault(k.Key), k.Value)) &&
                    old.Tables.All(k => merged.Tables.TryGetValue(k.Key, out var id) && id == k.Value) &&
                    old.All(k => SameFlowType(merged.GetValueOrDefault(k.Key), k.Value))) continue;
                target.Input = merged;
                pending.Enqueue(target);
            }
        }
        _flowPoint = null;
        if (invoked) return exit.Input;
        if (block.Parent?.SyntaxKind == Chunk)
            ReachableModuleReturns = points.Where(p => p.Input != null && p.Statement.SyntaxKind == ReturnStat)
                .Select(p => p.Statement.Start).ToHashSet();
        if (exit.Input != null) _fallThrough.Add(block.Start);
        var reached = points.Where(p => p.Input != null).Select(p => p.Statement.Range).ToHashSet();
        foreach (var point in points.Where(p => !reached.Contains(p.Statement.Range) && p.Statement.SyntaxKind is not (LabelStat or Comment)).DistinctBy(p => p.Statement.Range))
            ReportIssue("unreachable-code",point.Statement.Range,"Unreachable code.");
        return exit.Input;
    }
}
