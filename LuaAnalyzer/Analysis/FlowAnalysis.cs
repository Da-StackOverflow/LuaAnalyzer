using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private sealed class State : Dictionary<Symbol,LuaType>
    {
        public readonly Dictionary<(int Table,string Hook),int> Links = [];
        public readonly Dictionary<Symbol,int> Tables = [];
        public readonly Dictionary<Symbol, ClosureTarget> Functions = [];
        public State() { }
        public readonly Dictionary<Symbol, object> KnownConstants = [];
        public readonly Dictionary<Symbol, ProtectedResult> Protected = [];
        public readonly Dictionary<(int Parent, object Key), ClosureTarget> Methods = [];
        public readonly Dictionary<(int Parent, object Key), int> Children = [];
        public State(State other) : base(other)
        {
            Links = new(other.Links);
            Tables = new(other.Tables);
            Functions = new(other.Functions);
            KnownConstants = new(other.KnownConstants);
            Protected = new(other.Protected);
            Methods = new(other.Methods);
            Children = new(other.Children);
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
        state.Tables.Remove(symbol);
        if (value?.SyntaxKind is TableEmptyExpr or TableObjectExpr or TableArrayExpr or SetmetatableCallExpr)
        {
            state.Tables[symbol] = Allocation(value.Start);
            if (value.SyntaxKind == SetmetatableCallExpr && value.FirstChild(CallArgList) is { } arguments &&
                value.FirstChild(NameExpr) is { } builtin && VisibleDeclaration(builtin) == null)
            {
                if (TableIdentity(Operands(arguments).FirstOrDefault(), input) is int existing)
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
        else if (value?.SyntaxKind == CallExpr && _sequenceResults.TryGetValue(value.Range, out var sequence))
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

    private Dictionary<int,LuaType> _flowReads = [];

    private void AnalyzeFlow()
    {
        foreach (var block in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == Block && n.Parent?.SyntaxKind is Chunk or ClosureExpr))
        {
            var initial = new State();
            if (block.Parent?.SyntaxKind == ClosureExpr)
                foreach (var parameter in _root.InnermostAt(block.Parent.Start).Symbols.Where(s => s.Kind == SymbolKind.Param))
                    if (_callbackTypes.TryGetValue(parameter, out var actual)) initial[parameter] = parameter.Type = actual;
            AnalyzeBlock(block, initial);
        }
    }

    internal LuaType TableAt(int offset) => _flowReads.GetValueOrDefault(offset) as ObjectType;

    private static LuaType JoinTableFields(LuaType[] types)
    {
        // Only merge known local shapes. Metatables and dynamic indexers have their own lookup rules.
        if (types.All(t => t.Equals(types[0]))) return types[0];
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
            fields.Add(ExactField(key, value, entries.Any(f => f == null || f.Optional)));
        }
        return new ObjectType(fields);
    }

    private static State JoinPaths(IEnumerable<State> paths)
    {
        var reachable = paths.Where(p => p != null).ToList();
        if (reachable.Count == 0) return null;
        var result = new State();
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
            var types = reachable.Select(p => p.GetValueOrDefault(symbol,symbol.Type)).ToArray();
            result[symbol] = result.Tables.ContainsKey(symbol) ? JoinTableFields(types) : LuaType.UnionOf(types);
        }
        return result;
    }

    private void RecordReads(SyntaxNode node, State state)
    {
        if (node == null || node.SyntaxKind is ClosureExpr or Block or ElseClauseStat or ElseIfClauseStat) return;
        if (node.SyntaxKind == CallExpr) RecordRawField(node, state);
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
            if (state.KnownConstants.TryGetValue(s, out var key)) _keyReads[node.Start] = key;
            else _keyReads.Remove(node.Start);
            if (state.Tables.TryGetValue(s, out var source) && state.Links.ContainsKey((source,"__index")))
                _flowReads[node.Start] = LivePrototype(state, source, state.GetValueOrDefault(s, s.Type));
            else if (state.TryGetValue(s, out var t)) _flowReads[node.Start] = t;
        }
        if (node.SyntaxKind == BinaryExpr && (node.FirstToken(TkAnd) != null || node.FirstToken(TkOr) != null))
        {
            var parts = Operands(node).ToArray();
            if (parts.Length == 2)
            {
                RecordReads(parts[0],state);
                var right = new State(state);
                Refine(parts[0],right,node.FirstToken(TkAnd) != null);
                RecordReads(parts[1],right);
                return;
            }
        }
        foreach (var child in node.ChildNodes()) RecordReads(child,state);
        if (node.SyntaxKind == IndexExpr && !IsFieldWrite(node)) ReadHook(node,state);
    }

    private void Refine(SyntaxNode cond, State state, bool truth)
    {
        if (cond == null) return;
        var parts = Operands(cond).ToArray();
        if (cond.SyntaxKind == ParenExpr || cond.FirstToken(TkNot) != null)
        {
            Refine(parts.FirstOrDefault(),state,cond.SyntaxKind == ParenExpr ? truth : !truth);
            return;
        }
        if (cond.SyntaxKind == BinaryExpr && cond.FirstToken(truth ? TkAnd : TkOr) != null)
        {
            foreach (var p in parts) Refine(p,state,truth);
            return;
        }
        var subject = cond;
        string kind = null;
        if (cond.SyntaxKind == BinaryExpr && (cond.FirstToken(TkEq) != null || cond.FirstToken(TkNe) != null))
        {
            var literal = parts.FirstOrDefault(p => p.SyntaxKind == LiteralExpr);
            subject = parts.FirstOrDefault(p => p != literal);
            if (literal == null || subject == null) return;
            if (cond.FirstToken(TkNe) != null) truth = !truth;
            if (subject.SyntaxKind == TypeCallExpr)
            {
                kind = SemanticModel.UnquoteLuaString(literal.GetText().Trim());
                subject = subject.FirstChild(CallArgList)?.FirstChild(NameExpr);
            }
            else if (LiteralKey(literal) is bool flag && subject.SyntaxKind == NameExpr &&
                VisibleDeclaration(subject) is { } guard && state.Protected.Values.Any(link => link.Status == guard))
                truth = truth == flag;
            else if (literal.FirstToken(TkNil) != null) kind = "nil";
            else return;
        }
        if (subject?.SyntaxKind != NameExpr || VisibleDeclaration(subject) is not { } symbol) return;
        if (kind == null)
            foreach (var (result, link) in state.Protected)
                if (link.Status == symbol) state[result] = truth ? link.Success : link.Failure;
        var current = state.GetValueOrDefault(symbol,symbol.Type);
        if (current is NullableType optional) current = LuaType.UnionOf(optional.Inner,LuaType.Nil);
        if (current == LuaType.Unknown || current == LuaType.Any)
        {
            if (truth && kind != null) state[symbol] = LuaType.Named(kind);
            return;
        }
        bool Matches(LuaType t) => kind switch
        {
            null => t != LuaType.Nil && t != LuaType.False,
            "number" => t == LuaType.Integer || t == LuaType.Number,
            "boolean" => t == LuaType.True || t == LuaType.False || t == LuaType.Boolean,
            "table" => t == LuaType.Table || t is NamedType or GenericType or ArrayType or ObjectType,
            "function" => t == LuaType.Function || t is FunctionType,
            _ => t.DisplayName == kind
        };
        var choices = current is UnionType u ? u.Types : new[] {current};
        var selected = choices.Where(t => Matches(t) == truth || kind == null && t == LuaType.Boolean).ToArray();
        if (selected.Length > 0) state[symbol] = LuaType.UnionOf(selected);
    }

    private void Transfer(SyntaxNode stmt, State state)
    {
            RecordReads(stmt,state);
            if (stmt.SyntaxKind == ForRangeStat) BindIteration(stmt, state);
            if (_collectExportMethods && stmt.SyntaxKind == FuncStat && stmt.FirstChild(IndexExpr) is { } index &&
                IndexKey(index) is { } methodName && TableIdentity(Operands(index).FirstOrDefault(), state) is int methodOwner &&
                stmt.FirstChild(ClosureExpr) is { } methodBody && InferFunction(stmt, methodBody) is FunctionType methodType)
                state.Methods[(methodOwner, methodName)] = new(Allocation(methodBody.Start), methodBody, methodType);
            if (stmt.SyntaxKind == CallExprStat && stmt.FirstChild(CallExpr) is { } direct)
                ApplyCallEffects(direct, state);
            else if (stmt.SyntaxKind is LocalStat or AssignStat)
                foreach (var rhsCall in CollectAssignValues(stmt).Where(n => n.SyntaxKind == CallExpr))
                    ApplyCallEffects(rhsCall, state);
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
                LuaType computed = null;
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
                    computed = BinaryResult(InferExpr(lhs[0], scope), op, InferExpr(rhs[0], scope));
                    if (rhs[0].SyntaxKind == CallExpr) ApplyCallEffects(rhs[0], state);
                }
                for (int i=0;i<lhs.Length;i++)
                {
                    if (lhs[i].SyntaxKind == IndexExpr && i < rhs.Count && Operands(lhs[i]).ToArray() is [var baseExpr,var subscript] &&
                        ChoiceWrite(baseExpr,subscript,rhs[i],state,input)) continue;
                    if (lhs[i].SyntaxKind == IndexExpr && i < rhs.Count && IndexKey(lhs[i]) is { } key &&
                        Operands(lhs[i]).FirstOrDefault() is { } receiverNode &&
                        TableIdentity(receiverNode, input) is int table)
                    {
                        if (WriteDestination(state, table, key) is not int destination) continue;
                        table = destination;
                        var current = Shape(state, table);
                        if (current is not ObjectType && !current.Equals(LuaType.Table)) continue;
                        var obj = current as ObjectType ?? LocalExport(receiverNode,stmt.Start) as ObjectType ?? new ObjectType([]);
                        if (!(key is string name && obj.OwnKeys != null ? obj.OwnKeys.Contains(name) :
                            obj.Fields.Any(f => Equals(FieldKey(f), key))))
                        {
                            if (state.Methods.TryGetValue((table, MetaHook.Write), out var setter))
                            {
                                InvokeSetter(setter, table, key, rhs[i], state, input);
                                continue;
                            }
                            if (obj.NewIndex != null) continue;
                        }
                        if (computed != null)
                        {
                            state.Methods.Remove((table, key));
                            state.Children.Remove((table, key));
                        }
                        var value = computed ?? TableValue(rhs[i], state, input, table, key);
                        SetShape(state, table, WriteField(obj,key,value));
                        RefreshMeta(state,table,key);
                        continue;
                    }
                    if (lhs[i].SyntaxKind != NameExpr || VisibleDeclaration(lhs[i]) is not { } symbol) continue;
                    state.Protected.Remove(symbol);
                    foreach (var result in state.Protected.Where(p => p.Value.Status == symbol).Select(p => p.Key).ToArray())
                        state.Protected.Remove(result);
                    if (computed != null)
                    {
                        TrackTable(state, symbol, null, input);
                        state[symbol] = computed;
                        continue;
                    }
                    TrackTable(state,symbol,rhs.ElementAtOrDefault(i),input);
                    state[symbol] = i >= rhs.Count ? LuaType.Unknown : rhs[i].SyntaxKind is TableObjectExpr or TableArrayExpr
                        ? InitializeTable(rhs[i], state, input) : InferExpr(rhs[i],_root.InnermostAt(rhs[i].Start));
                }
            }
            else if (stmt.SyntaxKind == LocalStat && TypeFromDocs(stmt) == null)
            {
                foreach (var (name,value) in stmt.ChildrenOfKind(LocalName).Zip(CollectAssignValues(stmt)))
                {
                    var local = _root.InnermostAt(name.Start).Symbols.FirstOrDefault(s => s.Range.Start == name.Start);
                    if (local != null)
                    {
                        TrackTable(state,local,value,state);
                        if (value.SyntaxKind is TableObjectExpr or TableArrayExpr && local.Type.Equals(LuaType.Table))
                        {
                            if (InitializeTable(value, state, state) is ObjectType shape) state[local] = shape;
                        }
                    }
                    LuaType inferred;
                    if (value.SyntaxKind == CallExpr && _sequenceResults.TryGetValue(value.Range, out var sequence)) inferred = sequence.Type;
                    else if (value.SyntaxKind == NameExpr && _flowReads.TryGetValue(value.Start, out var read)) inferred = read;
                    else if (value.SyntaxKind == CallExpr && value.FirstChild(CallArgList)?.FirstChild(ClosureExpr) != null)
                        inferred = InferExpr(value, _root.InnermostAt(value.Start));
                    else if (value.SyntaxKind is IndexExpr or CallExpr or SetmetatableCallExpr &&
                        value.Descendants().Any(n => n.SyntaxKind == NameExpr && _flowReads.ContainsKey(n.Start)))
                        inferred = InferExpr(value, _root.InnermostAt(value.Start));
                    else continue;
                    var symbol = _root.InnermostAt(name.Start).Symbols.FirstOrDefault(s => s.Range.Start == name.Start);
                    if (symbol != null)
                    {
                        // Snapshot scalar reads and table aliases before later calls or rebindings.
                        if (value.SyntaxKind is NameExpr or IndexExpr) state[symbol] = inferred;
                        if (_context == 0) symbol.Type = inferred;
                    }
                }
            }
            else if (stmt.SyntaxKind == CallExprStat && stmt.FirstChild(AssertCallExpr)?.FirstChild(CallArgList) is { } args)
                Refine(Operands(args).FirstOrDefault(),state,true);
            if (stmt.SyntaxKind is LocalStat or AssignStat)
            {
                BindUnpacked(stmt, state);
                BindProtectedResults(stmt, state);
            }
    }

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
    private State AnalyzeBlock(SyntaxNode block, State initial, bool invoked = false, Action<Point, State> onExit = null)
    {
        var exit = new Point(null);
        var points = new List<Point>();
        var expansionBudget = 256;
        Point Build(SyntaxNode body, Point next, Point stop, Point again, Dictionary<string,Point> outer)
        {
            if (body == null) return next;
            var labels = new Dictionary<string,Point>(outer);
            var nodes = body.ChildNodes().Where(s => s.SyntaxKind is not (Comment or EmptyStat)).Select(s => new Point(s)).ToList();
            points.AddRange(nodes);
            foreach (var p in nodes)
                if (p.Statement.SyntaxKind == LabelStat && p.Statement.NameText() is { } label) labels[label] = p;
            foreach (var p in nodes.AsEnumerable().Reverse())
            {
                var s = p.Statement;
                var entry = p;
                void Branch(Point test, Point yes, Point no)
                {
                    test.Test = Operands(test.Statement).FirstOrDefault();
                    var literal = test.Test?.GetText().Trim();
                    if (literal is not ("nil" or "false")) test.Edges.Add((yes,true));
                    if (literal != "true") test.Edges.Add((no,false));
                }
                switch (s.SyntaxKind)
                {
                    case ReturnStat:
                        if (invoked) p.Edges.Add((exit, true));
                        break;
                    case CallExprStat when s.FirstChild(ErrorCallExpr) != null: break;
                    case BreakStat: p.Edges.Add((stop ?? next,true)); break;
                    case ContinueStat: p.Edges.Add((again ?? next,true)); break;
                    case GotoStat: p.Edges.Add((labels.GetValueOrDefault(s.NameText() ?? "",next),true)); break;
                    case DoStat: p.Edges.Add((Build(s.FirstChild(Block),next,stop,again,labels),true)); break;
                    case IfStat:
                        var alternative = Build(s.FirstChild(ElseClauseStat)?.FirstChild(Block),next,stop,again,labels);
                        foreach (var clause in s.ChildrenOfKind(ElseIfClauseStat).Reverse())
                        {
                            var test = new Point(clause);
                            Branch(test,Build(clause.FirstChild(Block),next,stop,again,labels),alternative);
                            alternative = test;
                        }
                        Branch(p,Build(s.FirstChild(Block),next,stop,again,labels),alternative);
                        break;
                    case WhileStat: Branch(p,Build(s.FirstChild(Block),p,next,p,labels),next); break;
                    case RepeatStat:
                        entry = Build(s.FirstChild(Block),p,next,p,labels);
                        Branch(p,next,entry);
                        points.Remove(p); // The condition may be skipped by break.
                        break;
                    case ForRangeStat when CanExpandIteration(s):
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
        var start = Build(block,exit,null,null,new());
        var pending = new Queue<Point>();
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
                _moduleExit = new State(output);
            p.Expand?.Invoke(output);
            p.Expand = null;
            foreach (var (target,truth) in p.Edges)
            {
                if (_hookDepth > 0 && p.Test?.SyntaxKind == BinaryExpr &&
                    (p.Test.FirstToken(TkEq) != null || p.Test.FirstToken(TkNe) != null) &&
                    Operands(p.Test).ToArray() is [var left, var rightOperand] &&
                    LiteralKey(left) is { } a && LiteralKey(rightOperand) is { } b &&
                    (Equals(a,b) == (p.Test.FirstToken(TkEq) != null)) != truth) continue;
                var edge = new State(output);
                Refine(p.Test,edge,truth);
                if (target == exit) onExit?.Invoke(p, edge);
                var old = target.Input;
                var merged = old == null ? edge : JoinPaths([old,edge]);
                if (old != null && old.Count == merged.Count && old.Tables.Count == merged.Tables.Count &&
                    old.Functions.Count == merged.Functions.Count && old.Functions.All(k => merged.Functions.GetValueOrDefault(k.Key)?.Id == k.Value.Id) &&
                    old.Links.Count == merged.Links.Count && old.Links.All(k => merged.Links.TryGetValue(k.Key, out var to) && to == k.Value) &&
                    old.Methods.Count == merged.Methods.Count && old.Methods.All(k => merged.Methods.GetValueOrDefault(k.Key)?.Id == k.Value.Id) &&
                    old.Children.Count == merged.Children.Count && old.Children.All(k => merged.Children.TryGetValue(k.Key, out var child) && child == k.Value) &&
                    old.Protected.Count == merged.Protected.Count && old.Protected.All(k => merged.Protected.GetValueOrDefault(k.Key) == k.Value) &&
                    old.KnownConstants.Count == merged.KnownConstants.Count && old.KnownConstants.All(k => Equals(merged.KnownConstants.GetValueOrDefault(k.Key), k.Value)) &&
                    old.Tables.All(k => merged.Tables.TryGetValue(k.Key, out var id) && id == k.Value) &&
                    old.All(k => Equals(merged.GetValueOrDefault(k.Key), k.Value))) continue;
                target.Input = merged;
                pending.Enqueue(target);
            }
        }
        _flowPoint = null;
        if (invoked) return exit.Input;
        if (exit.Input != null) _fallThrough.Add(block.Start);
        var reached = points.Where(p => p.Input != null).Select(p => p.Statement.Range).ToHashSet();
        foreach (var point in points.Where(p => !reached.Contains(p.Statement.Range) && p.Statement.SyntaxKind != LabelStat).DistinctBy(p => p.Statement.Range))
            ReportIssue("unreachable-code",point.Statement.Range,"Unreachable code.");
        return exit.Input;
    }
}
