using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private static SyntaxNode Initializer(Symbol symbol)
    {
        if (symbol?.Syntax?.Parent is not { SyntaxKind: LocalStat } stmt) return null;
        var index = stmt.ChildrenOfKind(LocalName).TakeWhile(n => n.Start != symbol.Range.Start).Count();
        return CollectAssignValues(stmt).ElementAtOrDefault(index);
    }

    private static SyntaxToken ExportKey(SyntaxNode index) => index.FirstToken(TkName) ??
        Operands(index).Skip(1).FirstOrDefault()?.ChildTokens().FirstOrDefault(t => t.TokenKind is TkString or TkLongString);

    private static SyntaxNode ExportRoot(SyntaxNode receiver, out Stack<string> path)
    {
        path = new();
        while (receiver?.SyntaxKind == IndexExpr)
        {
            if (ExportKey(receiver) is not { } key) return null;
            path.Push(MemberToken(key).Name);
            receiver = Operands(receiver).FirstOrDefault();
        }
        return receiver?.SyntaxKind == NameExpr ? receiver : null;
    }

    private static void WriteExport(Dictionary<string,ObjectField> fields, Stack<string> path, string field, SyntaxToken key, LuaType value)
    {
        // Only follow existing tables; a write through an unknown parent does not create it.
        var parents = new Stack<(ObjectField Field,ObjectType Table)>();
        ObjectType current = null;
        foreach (var part in path)
        {
            var parent = current == null ? fields.GetValueOrDefault(part) : current.Fields.FirstOrDefault(f => f.Name == part);
            if (parent?.ValueType is not ObjectType table) return;
            parents.Push((parent,table));
            current = table;
        }
        var previous = current == null ? fields.GetValueOrDefault(field) : current.Fields.FirstOrDefault(f => f.Name == field);
        var updated = new ObjectField(field,value) { Definition = previous?.Definition ?? key };
        while (parents.TryPop(out var item))
        {
            var children = item.Table.Fields.ToList();
            var i = children.FindIndex(f => f.Name == updated.Name);
            if (i < 0) children.Add(updated); else children[i] = updated;
            var p = item.Field;
            updated = new ObjectField(p.Name,item.Table.WithExportFields(children),p.Optional,p.KeyType,p.ReadOnly) { Definition = p.Definition };
        }
        fields[updated.Name] = updated;
    }

    private LuaType ExportValue(SyntaxNode value)
    {
        if (value.SyntaxKind is not (TableObjectExpr or TableEmptyExpr))
            return InferExpr(value, _root.InnermostAt(value.Start));
        var fields = new Dictionary<string,ObjectField>();
        foreach (var entry in value.ChildrenOfKind(TableFieldAssign))
        {
            var key = KeyToken(entry);
            if (key == null) return LuaType.Table;
            if (key.TokenKind == TkInt || Operands(entry).LastOrDefault() is not { } child) continue;
            var name = MemberToken(key).Name;
            fields[name] = new ObjectField(name,ExportValue(child)) { Definition = key };
        }
        return new ObjectType(fields.Values.ToArray());
    }

    private readonly Dictionary<int,int> _exportReads = new();
    private readonly Dictionary<int,int[]> _exportChoices = new();

    private readonly Dictionary<int,Dictionary<(int Parent,object Key),int>> _exportChildren = new();

    private readonly Dictionary<SourceRange,int> _exportIndexReads = new();

    private bool MatchesExportReceiver(SyntaxNode receiver,SyntaxNode root,SyntaxNode result,Stack<string> path)
    {
        if (!ExportPath(root,result,path)) return false;
        if (receiver.SyntaxKind != IndexExpr || !_exportIndexReads.TryGetValue(receiver.Range,out var actual) ||
            result.Parent?.SyntaxKind != ReturnStat || !_exportChildren.TryGetValue(result.Parent.Start,out var edges) ||
            !_exportReads.TryGetValue(result.Start,out var current)) return true;
        foreach (var part in path)
            if (!edges.TryGetValue((current,part),out current)) return true;
        return current == actual;
    }

    private bool ExportPath(SyntaxNode receiver,SyntaxNode result,Stack<string> path)
    {
        if (SameExportTable(receiver,result)) return true;
        if (result.Parent?.SyntaxKind != ReturnStat || !_exportChildren.TryGetValue(result.Parent.Start,out var edges) ||
            !_exportReads.TryGetValue(result.Start,out var root) || !_exportReads.TryGetValue(receiver.Start,out var child)) return false;
        var queue = new Queue<int>();
        var seen = new HashSet<int> { root };
        var parents = new Dictionary<int,(int Parent,string Key)>();
        queue.Enqueue(root);
        while (queue.TryDequeue(out var current))
        {
            foreach (var (edge,id) in edges)
            {
                if (edge.Parent != current || edge.Key is not string key || !seen.Add(id)) continue;
                parents[id] = (current,key);
                if (id != child) { queue.Enqueue(id); continue; }
                while (child != root)
                {
                    var step = parents[child];
                    path.Push(step.Key);
                    child = step.Parent;
                }
                return true;
            }
        }
        return false;
    }

    private bool SameExportTable(SyntaxNode a, SyntaxNode b)
    {
        if (_exportReads.TryGetValue(a.Start,out var first) && _exportReads.TryGetValue(b.Start,out var second))
            return first == second;
        return VisibleDeclaration(a) is { } symbol && VisibleDeclaration(b) == symbol;
    }

    internal LuaType LocalExport(SyntaxNode expr, int before = int.MaxValue)
    {
        if (_exportChoices.TryGetValue(expr.Start,out var alternatives))
        {
            var candidates = alternatives.Select(id => ExportAllocation(expr,before,id)).ToArray();
            if (candidates.All(t => t != null)) return LuaType.UnionOf(candidates);
            return null;
        }
        return ExportAllocation(expr,before,_exportReads.GetValueOrDefault(expr.Start,-1));
    }

    private LuaType ExportAllocation(SyntaxNode expr,int before,int allocation)
    {
        // Context-local and imported allocations are identities, not offsets in this tree.
        if (allocation < 0 && _exportChoices.ContainsKey(expr.Start))
            return _choiceSnapshots.GetValueOrDefault((expr.Start,allocation));
        var symbol = VisibleDeclaration(expr);
        var table = Initializer(symbol);
        if (allocation >= 0 && table?.Start != allocation)
            table = _tree.Root.Descendants().FirstOrDefault(n => n.Start == allocation && n.SyntaxKind is TableObjectExpr or TableEmptyExpr);
        if (table?.SyntaxKind is not (TableObjectExpr or TableEmptyExpr)) return null;
        var stmt = table.Parent;
        var cls = FindLeadingDocs(stmt).SelectMany(c => c.ChildrenOfKind(DocTagClass)).FirstOrDefault();
        if (cls?.NameText() is { } name) return LuaType.Named(name);
        if (TypeFromDocs(stmt) is { } tagged) return tagged;
        var indexesSelf = false;
        var fields = new Dictionary<string, ObjectField>();
        foreach (var entry in table.ChildrenOfKind(TableFieldAssign))
        {
            var key = KeyToken(entry);
            if (key == null) return LuaType.Table;
            if (key.TokenKind == TkInt) continue;
            var field = MemberToken(key).Name;
            var value = Operands(entry).LastOrDefault();
            if (value != null) fields[field] = new(field, ExportValue(value))
                { Definition = key };
        }
        foreach (var index in _tree.Root.DescendantsAndSelf().Where(n => n.Start < before && n.SyntaxKind == IndexExpr && (IsFieldWrite(n) || n.Parent?.SyntaxKind == FuncStat)))
        {
            if (ExportRoot(Operands(index).FirstOrDefault(),out var path) is not { } receiver) continue;
            if (_exportChoices.ContainsKey(expr.Start))
            {
                if (_exportReads.GetValueOrDefault(receiver.Start,-1) != allocation &&
                    !(ReferenceEquals(_exportChoices.GetValueOrDefault(receiver.Start),_exportChoices[expr.Start]) &&
                      index.Parent?.Parent?.Start == expr.Parent?.Parent?.Start)) continue;
            }
            else if (!ExportPath(receiver,expr,path)) continue;
            if (ExportKey(index) is not { } key)
            {
                // A bounded variable key is already reflected in the candidate's flow snapshot.
                if (_choiceSnapshots.ContainsKey((expr.Start,allocation)) &&
                    Operands(index).ElementAtOrDefault(1) is { SyntaxKind: NameExpr } variable &&
                    KnownKey(variable) is string or KeyChoices) continue;
                if (path.Count == 0) return LuaType.Table;
                continue;
            }
            var field = MemberToken(key).Name;
            var owner = index.Parent;
            var i = Operands(owner).TakeWhile(n => n.Start < index.Start).Count();
            var value = CollectAssignValues(owner).ElementAtOrDefault(i);
            var type = owner.SyntaxKind == FuncStat ? InferFunction(owner, owner.FirstChild(ClosureExpr)) :
                value == null ? LuaType.Unknown : ExportValue(value);
            if (path.Count == 0 && field == "__index") indexesSelf = owner.SyntaxKind == AssignStat && value?.SyntaxKind == NameExpr && VisibleDeclaration(value) == symbol;
            WriteExport(fields,path,field,key,type);
        }
        // Source order identifies declarations, but only the flow state at this return
        // knows which scalar writes survived branch joins and later overwrites.
        var surface = new ObjectType(fields.Values.ToArray()) { IndexesSelf = indexesSelf };
        if (expr.Parent?.SyntaxKind != ReturnStat) return surface;
        var liveType = _flowReads.GetValueOrDefault(expr.Start);
        if (_exportChoices.ContainsKey(expr.Start))
            liveType = _choiceSnapshots.GetValueOrDefault((expr.Start,allocation));
        if (liveType is not ObjectType snapshot) return surface;
        surface = ApplyExportSnapshot(surface,snapshot,_exportChoices.ContainsKey(expr.Start));
        if (!_exportReads.TryGetValue(expr.Start,out var root) || !_exportChildren.TryGetValue(expr.Parent.Start,out var edges))
            return surface;

        // Paths are not identities: every edge to one allocation must expose the same declarations.
        var shared = edges.Values.GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        if (shared.Count == 0) return surface;
        // A descendant can have a single incoming edge yet be reachable by every alias of its parent.
        var children = edges.ToLookup(e => e.Key.Parent,e => e.Value);
        var pending = new Queue<int>(shared);
        while (pending.TryDequeue(out var parent))
            foreach (var descendant in children[parent])
                if (shared.Add(descendant)) pending.Enqueue(descendant);
        var cache = new Dictionary<int,ObjectType>();
        ObjectType Visit(int id,ObjectType shape,ObjectType live)
        {
            if (cache.TryGetValue(id,out var cached)) return cached;
            cache[id] = shape;
            var members = (shared.Contains(id) ? live : shape).Fields.Select(field =>
            {
                if (field.Name == null) return field;
                var original = shape.Fields.FirstOrDefault(f => f.Name == field.Name) ?? field;
                var current = live.Fields.FirstOrDefault(f => f.Name == field.Name) ?? field;
                var value = field.ValueType;
                if (edges.TryGetValue((id,field.Name),out var child) && current.ValueType is ObjectType nested)
                    value = Visit(child,original.ValueType as ObjectType ?? nested,nested);
                var token = original.Definition;
                if (shared.Contains(id))
                {
                    var site = _fieldSites.Values.Where(s => s.Table == id && s.Write && s.Name == field.Name && s.Node.Start < before)
                        .MinBy(s => s.Range.Start);
                    if (site != null) token = site.Node.SyntaxKind switch
                    {
                        TableFieldAssign => KeyToken(site.Node),
                        CallExpr => Operands(site.Node.FirstChild(CallArgList)).ElementAtOrDefault(1)?.ChildTokens()
                            .FirstOrDefault(t => t.TokenKind is TkString or TkLongString),
                        _ => ExportKey(site.Node)
                    } ?? token;
                }
                return new ObjectField(field.Name,value,field.Optional,field.KeyType,field.ReadOnly) { Definition=token };
            }).ToArray();
            return cache[id] = shape.WithExportFields(members);
        }
        return Visit(root,surface,snapshot);
    }

    private static ObjectType ApplyExportSnapshot(ObjectType surface,ObjectType snapshot,bool candidate)
    {
        var liveKeys = snapshot.Fields.Select(FieldKey).ToHashSet();
        var fields = surface.Fields.Where(f => !candidate || f.Name == null || liveKeys.Contains(f.Name) ||
            f.ValueType is FunctionType).Select(declared =>
        {
            if (declared.Name == null || snapshot.Fields.FirstOrDefault(f => f.Name == declared.Name) is not { } live)
                return declared;
            LuaType value;
            if (declared.ValueType is ObjectType child && live.ValueType is ObjectType state)
                value = ApplyExportSnapshot(child,state,candidate);
            else if (declared.ValueType is PrimitiveType or LiteralType or UnionType &&
                     live.ValueType is PrimitiveType or LiteralType or UnionType or NullableType && !live.ValueType.Equals(LuaType.Unknown))
                value = live.ValueType;
            else return declared;
            return new ObjectField(declared.Name,value,live.Optional,declared.KeyType,declared.ReadOnly)
                { Definition = declared.Definition };
        }).ToArray();
        if (candidate)
        {
            var known = fields.Select(FieldKey).ToHashSet();
            fields = fields.Concat(snapshot.Fields.Where(f => !known.Contains(FieldKey(f)))).ToArray();
        }
        return surface.WithExportFields(fields);
    }

    private void CheckExportFields()
    {
        if (!_emmyrc.IsDiagnosticEnabled("inject-field") && !_emmyrc.IsDiagnosticEnabled("undefined-field")) return;
        var locals = new Dictionary<Symbol, ObjectType>();
        foreach (var ret in OwnReturns(_tree.Root))
            if (Operands(ret).FirstOrDefault() is { SyntaxKind: NameExpr } result && LocalExport(result) is ObjectType obj)
                locals[VisibleDeclaration(result)] = obj;
        foreach (var index in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == IndexExpr))
        {
            if (ExportKey(index) is not { } key || Operands(index).FirstOrDefault() is not { } receiver) continue;
            var symbol = receiver.SyntaxKind == NameExpr ? VisibleDeclaration(receiver) : null;
            var imported = receiver.SyntaxKind == RequireCallExpr ? receiver : Initializer(symbol);
            var write = IsFieldWrite(index) || index.Parent?.SyntaxKind == FuncStat;
            var field = MemberToken(key).Name;
            ObjectType surface;
            if (imported?.SyntaxKind == RequireCallExpr && !ShadowsRequire(imported) && SemanticModel.ReadRequireModule(imported) is { } module &&
                _workspace?.FindModule(module)?.ExportType is ObjectType export)
            {
                surface = export;
                if (write && (_emmyrc.ReadOnlyImportedTables || RejectsField(surface,field))) ReportIssue("inject-field", key.Range, $"Cannot write field `{field}` on imported module `{module}`.");
            }
            else if (symbol == null || !locals.TryGetValue(symbol, out surface)) continue;
            if (!write && RejectsField(surface, field)) ReportIssue("undefined-field", key.Range, $"Undefined export field `{field}`.");
        }
    }
}
