using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private void ReportIssue(string code, SourceRange range, string message)
    {
        if (_emmyrc.IsDiagnosticEnabled(code) && !_diagnostics.Any(d => d.Code == code && d.Range.Equals(range)))
            _diagnostics.Add(new() { Code = code, Range = range, Message = message });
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
                    ReportIssue("circle-doc-class", cls.Range, $"Circular inheritance for '{name}'.");
                    break;
                }
                if (seen.Add(name) && _classByName.TryGetValue(name, out var parent))
                    foreach (var ancestor in parent.Bases) pending.Push(ancestor);
            }
        }
        var imports = new Dictionary<SyntaxNode, HashSet<string>>();
        foreach (var node in _tree.Root.DescendantsAndSelf())
        {
            switch (node.SyntaxKind)
            {
                case LocalStat or AssignStat:
                    CheckAssignmentShape(node);
                    break;
                case RequireCallExpr when node.Parent?.SyntaxKind is not (IndexExpr or SafeIndexExpr):
                    var first = node.FirstChild(CallArgList)?.ChildNodes().FirstOrDefault(c => IsExpr(c.SyntaxKind));
                    if (first != null && first.SyntaxKind != LiteralExpr) break;
                    var module = SemanticModel.ReadRequireModule(node);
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
                    if (type is not ObjectType { CallSignature: not null } && HasNonCallable(type) && ClassCall(type,target) == null) ReportIssue("call-non-callable", target.Range, $"Cannot call expression of type '{type.DisplayName}'.");
                    break;
            }
        }
        foreach (var group in _classes.GroupBy(c => c.Name))
        foreach (var fields in group.SelectMany(c => c.Fields).GroupBy(f => f.Name)
                     .Where(g => g.Count() > 1 && !g.All(f => f.Type is FunctionType)))
        foreach (var field in fields)
            ReportIssue("duplicate-doc-field", field.Range, $"Duplicate field '{field.Name}' in '{group.Key}'.");
    }

    private static bool HasNonCallable(LuaType type) => type switch
    {
        LiteralType => true,
        PrimitiveType { Kind: LuaPrimitiveKind.Integer or LuaPrimitiveKind.Number or LuaPrimitiveKind.String or LuaPrimitiveKind.Boolean or LuaPrimitiveKind.Nil or LuaPrimitiveKind.Thread } => true,
        UnionType union => union.Types.Any(HasNonCallable),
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
        if (!_emmyrc.IsDiagnosticEnabled("missing-fields")) return;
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
        if (table.SyntaxKind is not (TableEmptyExpr or TableObjectExpr or TableArrayExpr)) return false;
        expected = ResolveAlias(expected);
        if (expected is NullableType nullable) expected = nullable.Inner;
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

            var supplied = new HashSet<string>();
            bool computed = false;
            foreach (var field in table.ChildrenOfKind(TableFieldAssign))
            {
                var token = KeyToken(field);
                if (token == null) { computed = true; continue; }
                if (token.TokenKind == TkInt) continue;
                var name = SemanticModel.UnquoteLuaString(token.Text);
                supplied.Add(name);
                var member = members.FirstOrDefault(f => f.Name == name);
                if (member == null || Operands(field).LastOrDefault() is not { } value) continue;
                var target = ResolveAlias(member.ValueType);
                if (CheckContainerLiteral(value, target, scope, code)) continue;
                var actual = InferExpr(value, scope);
                if (member.Optional && actual.Equals(LuaType.Nil)) continue;
                if (!TypeCheck.IsAssignable(target, actual))
                    ReportIssue(code, value.Range, $"Field '{name}' expects '{target.DisplayName}', got '{actual.DisplayName}'.");
            }
            if (!computed)
            {
                var missing = members.Where(f => f.Name != null && !f.Optional && !MayBeNil(f.ValueType) && !supplied.Contains(f.Name))
                    .Select(f => f.Name).Order(StringComparer.Ordinal).ToArray();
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
        var absent = fields.Values.Where(f => !f.Optional && f.Type is not NullableType && !LuaType.Nil.Equals(f.Type)
            && !(f.Type is UnionType u && u.Types.Contains(LuaType.Nil))).Select(f => f.Name).Order(StringComparer.Ordinal).ToArray();
        if (absent.Length > 0) ReportIssue("missing-fields", table.Range, $"Missing fields for '{named.Name}': {string.Join(", ", absent)}.");
    }
}
