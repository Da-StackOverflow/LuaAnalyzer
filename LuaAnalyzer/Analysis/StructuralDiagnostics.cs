using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private readonly HashSet<(string Code, SourceRange Range)> _reportedIssues = [];

    private void ReportIssue(string code, SourceRange range, string message)
    {
        if (_emmyrc.IsDiagnosticEnabled(code) && _reportedIssues.Add((code, range)))
            _diagnostics.Add(new() { Code = code, Range = range, Message = message });
    }

    private bool FitsDiagnostic(LuaType target, LuaType actual, SyntaxNode site)
    {
        if (TypeCheck.IsAssignable(target, actual)) return true;
        var expanded = ResolveAlias(actual);
        if (target.Equals(expanded)) return true;
        target = ResolveAlias(target);
        actual = DiagnosticBound(expanded, site);
        if (target is NamedType {Name:"self"} && site.SyntaxKind==NameExpr && site.NameText()=="self" && VisibleDeclaration(site)?.Kind==SymbolKind.Param) return true;
        if (target is IntersectionType all && actual is NamedType or GenericType)
        {
            ClassSymbol Lookup(string name)=>_classByName.GetValueOrDefault(name) ?? _globals?.FindClass(name);
            var fields=ClassMembers.Resolve(actual,Lookup,FindTypeAlias).ToArray();
            return all.Types.All(part=>part is NamedType or GenericType && Lookup(ClassMembers.Name(part))!=null
                ? ClassMembers.Resolve(part,Lookup,FindTypeAlias).All(req=>fields.FirstOrDefault(f=>f.Name==req.Name) is {} supplied
                    ? TypeCheck.IsAssignable(req.Type,supplied.Type) : req.Optional) : TypeCheck.IsAssignable(part,actual));
        }
        if (site.SyntaxKind == BinaryExpr && site.ChildTokens().Any(t => t.TokenKind is TkOr or TkLogicalOr) &&
            Operands(site).ToArray() is [var first, var fallback])
        {
            var scope = _root.InnermostAt(site.Start);
            if (first.SyntaxKind==BinaryExpr && IsAnd(first) && Operands(first).ToArray() is [var guard,var yes] &&
                guard.FirstToken(TkEq)!=null && Operands(guard).ToArray() is [{SyntaxKind:TypeCallExpr} probe,var label] && LiteralKey(label) is "function" &&
                probe.FirstChild(CallArgList)?.FirstChild(NameExpr) is {} checkedValue && fallback.SyntaxKind==NameExpr &&
                VisibleDeclaration(checkedValue) is {} binding && binding==VisibleDeclaration(fallback) && ResolveAlias(binding.Type) is UnionType choicesForGuard &&
                choicesForGuard.Types.Where(t=>t is not FunctionType && !t.Equals(LuaType.Function)).All(t=>Fits(target,t)) &&
                InferExpr(yes,scope) is {} positive && !MayBeNil(positive) && !positive.Equals(LuaType.Boolean) && !positive.Equals(LuaType.False) && Fits(target,positive)) return true;
            var lhs = ResolveAlias(InferExpr(first, scope));
            if (lhs is NullableType maybe) lhs = maybe.Inner;
            var choices = lhs is UnionType u ? u.Types : new[] { lhs };
            if (choices.Where(t => t != LuaType.Nil && t != LuaType.False).All(t => Fits(target, t)))
                return CheckContainerLiteral(fallback, target, scope, "assign-type-mismatch") ||
                    FitsDiagnostic(target, InferExpr(fallback, scope), fallback);
        }
        if (target is NamedType enumType && site.SyntaxKind == IndexExpr && IndexKey(site) is string key &&
            Operands(site).FirstOrDefault() is { SyntaxKind: NameExpr } root && VisibleDeclaration(root)?.Syntax?.Parent is { } decl &&
            _enums.Any(e => e.Name == enumType.Name && (e.Fields.Any(f => f.Name == key) || e.ConstantNames.ContainsValue(key)) &&
                FindLeadingDocs(decl).Any(d => d.ChildrenOfKind(DocTagEnum).Any(tag => tag.Range.Equals(e.Range))))) return true;
        if (LiteralKey(site) is { } literal && TypeCheck.IsAssignable(target, new LiteralType(literal))) return true;
        if (target == LuaType.Integer && site.SyntaxKind == BinaryExpr && site.ChildTokens().Any(t => t.Text == "/") &&
            Operands(site).ToArray() is [var left, var right] && LiteralKey(left) is long a && LiteralKey(right) is long b &&
            b != 0 && !(a == long.MinValue && b == -1) && a % b == 0) return true;
        bool Fits(LuaType to, LuaType from)
        {
            if (TypeCheck.IsAssignable(to, from)) return true;
            if (to is NamedType && from is NamedType or GenericType && SatisfiesBound(to,from)) return true;
            if (_emmyrc.LoadStandardLibrary && to.Equals(LuaType.String) && from is NamedType {Name:"type" or "std.type"} builtin && FindTypeAlias(builtin.Name)==null) return true;
            if (to is GenericType dst && from is GenericType src && dst.Base.Equals(src.Base) && dst.Args.Count==src.Args.Count &&
                dst.Args.Zip(src.Args).All(pair=>TypeCheck.IsAssignable(ResolveAlias(pair.First),ResolveAlias(pair.Second)))) return true;
            if (to is GenericType g && g.Base.Equals(from) && g.Args.All(t=>t.Equals(LuaType.Any))) return true;
            if (from is NamedType or GenericType && Hierarchy(ClassMembers.Name(from)).SelectMany(c=>c.BaseTypes).Select(ResolveAlias)
                .Any(parent=>parent is PrimitiveType or FunctionType && (TypeCheck.IsAssignable(to,parent) || to is LiteralType lit && TypeCheck.IsAssignable(parent,lit)))) return true;
            if (to is NamedType en && (_enums.FirstOrDefault(e=>e.Name==en.Name) ?? _globals?.FindEnum(en.Name)) is {} targetEnum)
            {
                if (from is LiteralType value && targetEnum.Constants.Contains(value.Value)) return true;
                if (from.Equals(LuaType.Integer) && site.SyntaxKind==BinaryExpr && site.ChildTokens().Any(t=>t.Text is "&" or "|" or "~" or "<<" or ">>") && targetEnum.Constants.Any(v=>v is long or int)) return true;
            }
            if (from.Equals(LuaType.Table) && to is NamedType cls && Hierarchy(cls.Name).Any()) return true;
            if (to is GenericType genericTarget && !genericTarget.Base.Equals(LuaType.Table) &&
                AncestorInstances(from,genericTarget).Any(instance=>TypeCheck.IsAssignable(genericTarget,instance))) return true;
            // A known, different literal is never a widened base-typed value.
            if (_emmyrc.DocBaseConstMatchBaseType && to is LiteralType constant && from is PrimitiveType &&
                LiteralKey(site) == null && (constant.Value switch
                {
                    string => from.Equals(LuaType.String),
                    int or long => from.Equals(LuaType.Integer),
                    bool => from.Equals(LuaType.Boolean),
                    _ => false
                })) return true;
            if (from is UnionType union) return union.Types.All(t => Fits(to, t));
            if (to is UnionType options) return options.Types.Any(t => Fits(t, from));
            if (to is NullableType nullable) return Fits(nullable.Inner, from);
            if (from is NamedType e && _enums.FirstOrDefault(x => x.Name == e.Name) is { Constants.Count: > 0, HasDynamicValues: false } enumeration)
                return enumeration.Constants.All(value => Fits(to, new LiteralType(value)));
            if (to is NamedType name && Hierarchy(name.Name).SelectMany(c => c.BaseTypes)
                .Any(t => t is PrimitiveType && TypeCheck.IsAssignable(t, from))) return true;
            if (from == LuaType.Table && to is ArrayType or GenericType { Base: PrimitiveType { Kind: LuaPrimitiveKind.Table } }) return true;
            if (to is ArrayType array && from is GenericType map && map.Base == LuaType.Table && map.Args.Count == 2)
                return TypeCheck.IsAssignable(LuaType.Integer, map.Args[0]) && TypeCheck.IsAssignable(array.Element, map.Args[1]);
            if (from is ArrayType sourceArray && to is ObjectType shape && shape.Fields.Count > 0)
                return shape.Fields.All(f => (f.KeyType == LuaType.Integer || f.KeyType is LiteralType { Value: long or int }) &&
                    TypeCheck.IsAssignable(f.ValueType, sourceArray.Element));
            if (from is ObjectType obj)
            {
                if (to is ArrayType sequence) return obj.Fields.Any(f => f.KeyType == LuaType.Integer && TypeCheck.IsAssignable(sequence.Element, f.ValueType));
                if (to is NamedType nominal)
                {
                    var required = ClassMembers.Resolve(nominal, n => _globals?.FindClass(n) ?? _classByName.GetValueOrDefault(n), FindTypeAlias).ToArray();
                    if (required.Length > 0 && required.All(member =>
                    {
                        var field = obj.Fields.FirstOrDefault(f => f.Name == member.Name);
                        var contract = ResolveAlias(member.Type);
                        if (field == null) return member.Optional || MayBeNil(contract);
                        return (!field.Optional || member.Optional || MayBeNil(contract)) &&
                            (TypeCheck.IsAssignable(contract, field.ValueType) || field.Constant != null &&
                             TypeCheck.IsAssignable(contract, new LiteralType(field.Constant)));
                    })) return true;
                }
                if (to is NamedType record) return Hierarchy(record.Name).SelectMany(c => c.BaseTypes)
                    .OfType<GenericType>().Any(t => t.Base == LuaType.Table && t.Args.Count == 2 && obj.Fields.Any(f =>
                        f.KeyType != null && f.KeyType.Equals(t.Args[0]) && TypeCheck.IsAssignable(t.Args[1], f.ValueType)));
            }
            return false;
        }
        return Fits(target, actual);
    }

    private LuaType DiagnosticBound(LuaType type, SyntaxNode site)
    {
        if (type is not NamedType slot) return type;
        for (var parent = site.Parent; parent != null; parent = parent.Parent)
        {
            if (parent.SyntaxKind != ClosureExpr || parent.Parent == null) continue;
            var parameter = FindLeadingDocs(parent.Parent).SelectMany(d => d.ChildrenOfKind(DocTagGeneric))
                .SelectMany(t => t.Descendants()).FirstOrDefault(n => n.SyntaxKind == DocGenericParameter && n.NameText() == slot.Name);
            if (parameter == null) continue;
            var split = parameter.FirstToken(TkDocMatch)?.Start ?? int.MaxValue;
            return parameter.ChildNodes().FirstOrDefault(n => n.Start < split) is { } bound
                ? ResolveAlias(DocTypeBinder.Bind(bound)) : LuaType.Unknown;
        }
        return type;
    }

    private void CheckStructuralDiagnostics()
    {
        foreach (var cls in _classes)
        {
            var pending = new Stack<string>(cls.Bases);
            var seen = new HashSet<string>();
            while (pending.TryPop(out var name))
            {
                if (name == cls.Name)
                {
                    var tag = _tree.Root.DescendantsAndSelf().FirstOrDefault(n => n.SyntaxKind == DocTagClass && n.Range.Equals(cls.Range));
                    var span = tag?.FirstToken(TkName) is { } token && tag.FirstChild(DocTypeList) is { } parents
                        ? new SourceRange(token.Start, parents.End - token.Start) : cls.Range;
                    ReportIssue("circle-doc-class", span, $"Circular inheritance for '{name}'.");
                    break;
                }
                if (seen.Add(name) && (_globals?.FindClass(name) ?? _classByName.GetValueOrDefault(name)) is { } parent)
                    foreach (var ancestor in parent.Bases) pending.Push(ancestor);
            }
        }
        var imports = new Dictionary<SyntaxNode, HashSet<string>>();
        foreach (var node in _tree.Root.DescendantsAndSelf())
        {
            switch (node.SyntaxKind)
            {
                case TableFieldAssign when TypeFromDocs(node) is { } annotation && Operands(node).LastOrDefault() is { } initializer:
                    var fieldScope = _root.InnermostAt(initializer.Start);
                    if (!CheckContainerLiteral(initializer, annotation, fieldScope, "assign-type-mismatch") &&
                        !FitsDiagnostic(annotation, InferExpr(initializer, fieldScope), initializer))
                        ReportIssue("assign-type-mismatch", initializer.Range, $"Expected '{annotation.DisplayName}' for annotated field.");
                    break;
                case LocalStat or AssignStat:
                    CheckAssignmentShape(node);
                    break;
                case RequireCallExpr when node.Parent?.SyntaxKind is not (IndexExpr or SafeIndexExpr):
                    if (ShadowsRequire(node)) break;
                    var module = SemanticModel.ReadRequireModule(node);
                    if (module == null && node.FirstChild(CallArgList) is { } arguments)
                    {
                        var first = Operands(arguments).FirstOrDefault();
                        while (first?.SyntaxKind == ParenExpr) first = Operands(first).FirstOrDefault();
                        if (first?.SyntaxKind == NameExpr) module = KnownKey(first) as string;
                    }
                    if (module == null) break;
                    SyntaxNode nearest = null;
                    bool repeated = false;
                    for (var p = node.Parent; p != null; p = p.Parent)
                    {
                        if (p.SyntaxKind != Block) continue;
                        nearest ??= p;
                        if (imports.TryGetValue(p, out var names) && names.Contains(module)) repeated = true;
                    }
                    nearest ??= _tree.Root;
                    if (!imports.TryGetValue(nearest, out var local)) imports[nearest] = local = new(StringComparer.Ordinal);
                    if (repeated || !local.Add(module)) ReportIssue("duplicate-require", node.Range, $"Module '{module}' was already required.");
                    break;
                case TableArrayExpr or TableObjectExpr:
                    CheckTableKeys(node);
                    break;
                case CallExpr when _emmyrc.IsDiagnosticEnabled("call-non-callable"):
                    var target = node.ChildNodes().FirstOrDefault(c => IsExpr(c.SyntaxKind));
                    if (target == null) break;
                    var type = UnwrapModule(InferExpr(target, _root.InnermostAt(target.Start)));
                    if (CallabilityDiagnostic(target,type) is {} issue) ReportIssue(issue.Code,issue.Range,issue.Message);
                    break;
            }
        }
        foreach (var group in _classes.GroupBy(c => c.Name))
        foreach (var fields in group.SelectMany(c => c.Fields).GroupBy(f => f.Name)
                     .Where(g => g.Count() > 1 && !g.All(f => f.Type is FunctionType)))
        foreach (var field in fields)
            ReportIssue("duplicate-doc-field", field.Range, $"Duplicate field '{field.Name}' in '{group.Key}'.");
    }

    public SemanticDiagnostic CallabilityDiagnostic(SyntaxNode target,LuaType type=null)
    {
        if (type==null && target.SyntaxKind==NameExpr && VisibleDeclaration(target) is {} local && Initializer(local) is {} init &&
            StableBetween(local,init.End,target.Start)) type=InferExpr(init,_root.InnermostAt(init.Start));
        if (type==null || !HasNonCallable(type) || ClassCall(type,target)!=null) return null;
        return new SemanticDiagnostic {Code="call-non-callable",Range=target.Range,Message=$"Cannot call expression of type '{type.DisplayName}'."};
    }

    private bool HasNonCallable(LuaType type) => type switch
    {
        NamedType named => (_globals?.FindClass(named.Name) ?? _classByName.GetValueOrDefault(named.Name)) != null,
        ObjectType obj => obj.CallSignature == null && obj.Metatable == null,
        PrimitiveType { Kind: LuaPrimitiveKind.Table } => true,
        LiteralType => true,
        PrimitiveType { Kind: LuaPrimitiveKind.Integer or LuaPrimitiveKind.Number or LuaPrimitiveKind.String or LuaPrimitiveKind.Boolean or LuaPrimitiveKind.Nil or LuaPrimitiveKind.Thread } => true,
        UnionType union => union.Types.Any(t => t != LuaType.Nil && HasNonCallable(t)),
        NullableType optional => HasNonCallable(optional.Inner),
        _ => false
    };

    private void CheckAssignmentShape(SyntaxNode statement)
    {
        var equals = statement.FirstToken(TkAssign);
        if (equals == null) return;
        var values = CollectAssignValues(statement);
        if (values.Count == 0) return;
        var targets = statement.ChildNodes().Where(c => c.Start < equals.Start && c.SyntaxKind is LocalName or NameExpr or IndexExpr or SafeIndexExpr).ToArray();
        var last = values[^1];
        if (last.SyntaxKind is not (CallExpr or RequireCallExpr or AssertCallExpr or ErrorCallExpr or TypeCallExpr or SetmetatableCallExpr)
            && last.FirstToken(TkDots) == null)
            foreach (var target in targets.Skip(values.Count))
                ReportIssue("unbalanced-assignments", target.Range, "Not enough values; this variable receives nil.");
        if (!_emmyrc.IsDiagnosticEnabled("missing-fields") || AttributesOf(statement).Any(a=>a.Optimization==OptimizationCode.SkipTableFieldsCheck)) return;
        for (int i = 0; i < Math.Min(values.Count, targets.Length); ++i)
        {
            var expected = i == 0 ? TypeFromDocs(statement) : null;
            if (expected == null && targets[i].SyntaxKind == NameExpr && targets[i].NameText() is { } name)
                expected = _root.InnermostAt(statement.Start).Lookup(name)?.Type;
            CheckRequiredFields(values[i], expected);
        }
    }

    internal static SyntaxToken KeyToken(SyntaxNode field)
    {
        if (field.SyntaxKind != TableFieldAssign) return null;
        if (field.FirstToken(TkLeftBracket) == null) return field.FirstToken(TkName);
        var expr = field.ChildNodes().FirstOrDefault(c => IsExpr(c.SyntaxKind));
        return expr?.SyntaxKind == LiteralExpr ? expr.ChildTokens().FirstOrDefault(t => t.TokenKind is TkInt or TkString or TkLongString) : null;
    }

    private void CheckTableKeys(SyntaxNode table)
    {
        var fields = table.ChildNodes().Where(c => c.SyntaxKind is TableFieldAssign or TableFieldValue).ToList();
        if (fields.Count > 50 || !_emmyrc.IsDiagnosticEnabled("duplicate-index")) return;
        var keys = new Dictionary<(bool numeric, string key), List<SyntaxToken>>();
        int index = 0;
        foreach (var field in fields)
        {
            var token = KeyToken(field);
            if (token == null && field.SyntaxKind != TableFieldValue) continue;
            var key = token == null ? (++index).ToString() : SemanticModel.UnquoteLuaString(token.Text);
            var id = (token == null || token.TokenKind == TkInt, key);
            if (!keys.TryGetValue(id, out var entries)) keys[id] = entries = [];
            entries.Add(token);
        }
        foreach (var (id, entries) in keys.Where(k => k.Value.Count > 1))
        foreach (var token in entries)
            if (token != null) ReportIssue("duplicate-index", token.Range, $"Duplicate index '{id.key}'.");
    }

    private bool CheckContainerLiteral(SyntaxNode table, LuaType expected, Scope scope, string code)
    {
        if (table.SyntaxKind == ClosureExpr && expected is FunctionType contract)
        {
            if (!contract.Params.Any(IsRest) && table.FirstChild(ParamList) is { } parameters)
                foreach (var extra in parameters.ChildrenOfKind(ParamName).Skip(contract.Params.Count))
                    if (extra.FirstToken(TkDots) == null)
                        ReportIssue("redundant-parameter", extra.Range, "Callback declares more parameters than its contract.");
            if (contract.Returns.Count == 0 && table.FirstChild(Block) is { } body &&
                !FindLeadingDocs(table.Parent).Any(c => c.FirstChild(DocTagReturn) != null))
                foreach (var ret in OwnReturns(body))
                    foreach (var value in Operands(ret))
                        if (value.FirstToken(TkNil) == null && !(value.SyntaxKind==CallExpr && Operands(value).FirstOrDefault() is {} called &&
                            InferExpr(called,_root.InnermostAt(value.Start)) is FunctionType {Returns.Count:0}))
                            ReportIssue("redundant-return-value", value.Range, "Callback contract declares no return values.");
        }
        if (table.SyntaxKind is not (TableEmptyExpr or TableObjectExpr or TableArrayExpr)) return false;
        if (table.Parent is {} owner && AttributesOf(owner).Any(a=>a.Optimization==OptimizationCode.SkipTableFieldsCheck)) return true;
        expected = ResolveAlias(expected);
        if (expected is NullableType nullable) expected = nullable.Inner;
        if (expected is TupleType tuple && table.SyntaxKind==TableArrayExpr &&
            table.ChildrenOfKind(TableFieldValue).Select(f=>Operands(f).FirstOrDefault()).ToArray() is [ { SyntaxKind:CallExpr } call ] &&
            Operands(call).FirstOrDefault() is {} callee && CallTarget(InferExpr(callee,scope),callee) is {} signature &&
            Instantiate(signature,call,scope).Returns is { Count:>0 } slots)
        {
            for (int i=0;i<tuple.Elements.Count;i++)
            {
                var actualSlot=FunctionType.SlotAt(slots,i);
                if (!FitsDiagnostic(tuple.Elements[i],actualSlot,call))
                    ReportIssue(code,call.Range,$"Tuple element {i+1}: expected '{tuple.Elements[i]}', got '{actualSlot}'.");
            }
            return true;
        }
        if (expected is IntersectionType intersection)
        {
            bool checkedPart = false;
            var supplied=table.ChildrenOfKind(TableFieldAssign).Select(KeyToken).Where(t=>t!=null).Select(t=>SemanticModel.UnquoteLuaString(t.Text)).ToHashSet();
            foreach (var part in intersection.Types)
            {
                checkedPart |= CheckContainerLiteral(table, part, scope, code);
                if (part is NamedType or GenericType && ClassMembers.Resolve(part,n=>_classByName.GetValueOrDefault(n) ?? _globals?.FindClass(n),FindTypeAlias)
                    .Any(f=>!f.Optional && !MayBeNil(f.Type) && !supplied.Contains(f.Name)))
                    ReportIssue(code,table.Range,$"Table does not satisfy '{part}' in '{expected}'.");
            }
            return checkedPart;
        }
        if (expected is UnionType alternatives && table.ChildrenOfKind(TableFieldAssign).Any() &&
            alternatives.Types.Where(t => t is not ArrayType && t != LuaType.Nil).ToArray() is [var record])
            return CheckContainerLiteral(table, record, scope, code);
        LuaType key, element;
        if (expected is ArrayType array) (key, element) = (LuaType.Integer, array.Element);
        else if (expected is GenericType map && map.Base.Equals(LuaType.Table) && map.Args.Count == 2)
            (key, element) = (map.Args[0], map.Args[1]);
        else
        {
            ClassSymbol Lookup(string name) => _globals?.FindClass(name) ?? _classByName.GetValueOrDefault(name);
            IReadOnlyList<ObjectField> members;
            if (expected is ObjectType shape) members = shape.Fields;
            else if (expected is NamedType or GenericType && Lookup(ClassMembers.Name(expected)) != null)
                members = ClassMembers.Resolve(expected, Lookup, FindTypeAlias).Select(f => new ObjectField(f.Name, f.Type, f.Optional)).ToArray();
            else return false;

            var indexes = expected is ObjectType ? members.Where(m => m.KeyType != null).ToArray() :
                Hierarchy(ClassMembers.Name(expected)).SelectMany(c => c.Indexers).ToArray();
            var supplied = new HashSet<string>();
            bool computed = false;
            int position = 0;
            foreach (var field in table.ChildNodes().Where(n => n.SyntaxKind is TableFieldValue or TableFieldAssign))
            {
                var token = KeyToken(field);
                var numeric = field.SyntaxKind == TableFieldValue || token?.TokenKind == TkInt;
                if (!numeric && token == null) { computed = true; continue; }
                var name = numeric ? token?.Text ?? (++position).ToString() : SemanticModel.UnquoteLuaString(token.Text);
                if (!numeric) supplied.Add(name);
                var member = numeric ? null : members.FirstOrDefault(f => f.Name == name);
                member ??= indexes.FirstOrDefault(f => f.KeyType == (numeric ? LuaType.Integer : LuaType.String));
                if (member == null || Operands(field).LastOrDefault() is not { } value) continue;
                var target = ResolveAlias(member.ValueType);
                if (CheckContainerLiteral(value, target, scope, code)) continue;
                var actual = InferExpr(value, scope);
                if (member.Optional && actual.Equals(LuaType.Nil)) continue;
                if (target is NamedType enumName && LiteralKey(value) is { } constant &&
                    _enums.FirstOrDefault(e => e.Name == enumName.Name) is { HasDynamicValues: false, Constants.Count: > 0 } enumeration)
                {
                    if (!enumeration.Constants.Contains(constant))
                        ReportIssue("assign-type-mismatch", value.Range, $"Field '{name}' expects a member of '{enumName.Name}'.");
                    continue;
                }
                if (!FitsDiagnostic(target, actual, value))
                    ReportIssue(member.KeyType!=null && expected is ObjectType ? "assign-type-mismatch" : code, value.Range, $"Field '{name}' expects '{target.DisplayName}', got '{actual.DisplayName}'.");
            }
            if (!computed)
            {
                var missing = members.Where(f => f.Name != null && !f.Optional && !MayBeNil(ResolveAlias(f.ValueType)) && !supplied.Contains(f.Name))
                    .Select(f => f.Name).Order(StringComparer.Ordinal).ToArray();
                if (missing.Length > 0 && position > 0 && indexes.Any(f => f.KeyType == LuaType.Integer))
                    ReportIssue(code, table.Range, $"Sequence does not supply required fields: {string.Join(", ", missing)}.");
                if (missing.Length > 0) ReportIssue("missing-fields", table.Range, $"Missing fields for '{expected.DisplayName}': {string.Join(", ", missing)}.");
            }
            return true;
        }
        foreach (var field in table.ChildNodes().Where(n => n.SyntaxKind is TableFieldValue or TableFieldAssign))
        {
            var parts = Operands(field).ToArray();
            if (parts.Length == 0) continue;
            var value = parts[^1];
            var actualKey = field.SyntaxKind == TableFieldValue ? LuaType.Integer :
                parts.Length > 1 ? InferExpr(parts[0], scope) : LuaType.String;
            if (!TypeCheck.IsAssignable(key, actualKey))
                ReportIssue(code, KeyToken(field)?.Range ?? parts[0].Range, $"Expected key '{key.DisplayName}', got '{actualKey.DisplayName}'.");
            if (CheckContainerLiteral(value, element, scope, code)) continue;
            var actual = InferExpr(value, scope);
            // A nil array entry denotes an absent key; validate the present branch.
            if (expected is ArrayType && actual.Equals(LuaType.Nil)) continue;
            if (expected is ArrayType && actual is NullableType optionalElement) actual=optionalElement.Inner;
            if (!TypeCheck.IsAssignable(element, actual))
                ReportIssue(code, value.Range, $"Expected element '{element.DisplayName}', got '{actual.DisplayName}'.");
        }
        return true;
    }

    private void CheckRequiredFields(SyntaxNode table, LuaType expected)
    {
        if (table.SyntaxKind is not (TableEmptyExpr or TableObjectExpr or TableArrayExpr)) return;
        if (expected is NullableType nullable) expected = nullable.Inner;
        if (expected is not NamedType named) return;
        var fields = new Dictionary<string, FieldSymbol>();
        var visited = new HashSet<string>();
        void Collect(string name)
        {
            if (!visited.Add(name)) return;
            foreach (var cls in _classes.Where(c => c.Name == name))
            {
                foreach (var f in cls.Fields) fields.TryAdd(f.Name, f);
                foreach (var parent in cls.Bases) Collect(parent);
            }
        }
        Collect(named.Name);
        foreach (var field in table.ChildrenOfKind(TableFieldAssign))
        {
            var key = KeyToken(field);
            if (key == null) return; // A computed key may supply a required field.
            if (key.TokenKind == TkInt) continue;
            if (fields.Remove(SemanticModel.UnquoteLuaString(key.Text), out var member) &&
                field.ChildNodes().LastOrDefault(n => IsExpr(n.SyntaxKind)) is { } value)
                CheckRequiredFields(value, member.Type);
        }
        var absent = fields.Values.Where(f => !f.Optional && !MayBeNil(ResolveAlias(f.Type)))
            .Select(f => f.Name).Order(StringComparer.Ordinal).ToArray();
        if (absent.Length > 0) ReportIssue("missing-fields", table.Range, $"Missing fields for '{named.Name}': {string.Join(", ", absent)}.");
    }
}
