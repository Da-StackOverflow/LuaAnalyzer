using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private static bool IsFieldWrite(SyntaxNode expr) => expr.Parent?.SyntaxKind == AssignStat &&
        expr.Start < expr.Parent.FirstToken(TkAssign)?.Start;

    private void CheckTypeReferencesAndWrites()
    {
        if (_emmyrc.IsDiagnosticEnabled("type-not-found"))
        foreach (var comment in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == Comment))
        {
            var parameters = comment.ChildrenOfKind(DocTagGeneric).SelectMany(t => t.Descendants())
                .Where(n => n.SyntaxKind == DocGenericParameter).Select(n => n.NameText()).ToHashSet();
            var classParams = new HashSet<string>();
            foreach (var tag in comment.ChildNodes())
            {
                if (tag.SyntaxKind is DocTagClass or DocTagInterface or DocTagAlias or DocTagEnum)
                    classParams = tag.FirstChild(DocGenericDeclareList)?.ChildrenOfKind(DocGenericParameter)
                        .Select(p => p.NameText()).ToHashSet() ?? [];
                foreach (var node in tag.Descendants().Where(n => n.SyntaxKind == TypeName))
                {
                    if (node.FirstToken(TkName) is not { } token) continue;
                    var name = token.Text;
                    bool mapped = false;
                    for (var parent=node.Parent; parent!=null && parent!=tag; parent=parent.Parent)
                        if (parent.SyntaxKind==TypeMapped && parent.FirstChild(DocMappedKey)?.FirstChild(DocGenericParameter)?.NameText()==name)
                        { mapped=true; break; }
                    if (mapped) continue;
                    if (name is "Attribute" or "Merge" or "std.Select" or "std.Unpack" or "std.RawGet" || BuiltinAttributes.ContainsKey(name) || LuaType.Named(name) is not NamedType || name is "self" or "userdata" or "lightuserdata" or "io.file" or "keyof" or "typeof" or "infer" or "global" ||
                        parameters.Contains(name) || classParams.Contains(name) || _classByName.ContainsKey(name) ||
                        _aliasByName.ContainsKey(name) || _enums.Any(e => e.Name == name) || _globals?.FindClass(name) != null ||
                        _globals?.FindAlias(name) != null || _globals?.FindEnum(name) != null) continue;
                    ReportIssue("type-not-found", token.Range, $"Type `{name}` not found.");
                }
            }
        }
        if (_emmyrc.IsDiagnosticEnabled("undefined-field"))
        foreach(var index in _tree.Root.Descendants().Where(n=>n.SyntaxKind==IndexExpr && !IsFieldWrite(n)))
        {
            // A read in a condition must be checked even when nil and condition diagnostics are disabled.
            if (index.Parent?.SyntaxKind is IfStat or ElseIfClauseStat or WhileStat) InferExpr(index,_root.InnermostAt(index.Start));
            if (Operands(index).FirstOrDefault() is not {SyntaxKind:NameExpr} root || VisibleDeclaration(root)!=null ||
                _globals?.FindEnum(root.NameText()) is not {} enumeration || IndexKey(index) is not string name ||
                enumeration.TableMembers.ContainsKey(name) || enumeration.Fields.Any(f=>f.Name==name) || enumeration.ConstantNames.ContainsValue(name)) continue;
            ReportIssue("undefined-field",index.FirstToken(TkName)?.Range ?? Operands(index).Last().Range,$"Undefined field '{name}' on '{enumeration.Name}'.");
        }
        if (!_emmyrc.IsDiagnosticEnabled("inject-field") && !_emmyrc.IsDiagnosticEnabled("param-type-mismatch") &&
            !_emmyrc.IsDiagnosticEnabled("assign-type-mismatch")) return;
        foreach (var expr in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == IndexExpr && IsFieldWrite(n)))
        {
            var receiver = Operands(expr).FirstOrDefault();
            if (receiver == null) continue;
            var key = expr.FirstToken(TkName) ?? Operands(expr).Skip(1).FirstOrDefault()?.FirstToken(TkString);
            var scope = _root.InnermostAt(expr.Start);
            var receiverType = ResolveAlias(UnwrapModule(InferExpr(receiver, scope)));
            if (receiverType is NamedType or GenericType && IndexKey(expr) is string fieldName &&
                ClassMembers.Resolve(receiverType, n => _globals?.FindClass(n) ?? _classByName.GetValueOrDefault(n), FindTypeAlias)
                    .FirstOrDefault(f => f.Name == fieldName) is { } declared &&
                CollectAssignValues(expr.Parent).ElementAtOrDefault(Operands(expr.Parent).TakeWhile(n => n.Start < expr.Start).Count()) is { } assigned)
            {
                var actualField = InferExpr(assigned, scope);
                var contract=_castContracts.GetValueOrDefault(expr.Range,declared.Type);
                if (actualField is NullableType maybeField && assigned.SyntaxKind==IndexExpr) actualField=maybeField.Inner;
                if (!(declared.Optional && !_castContracts.ContainsKey(expr.Range) && actualField == LuaType.Nil) && !FitsDiagnostic(contract, actualField, assigned))
                    ReportIssue("assign-type-mismatch", assigned.Range, $"Field '{fieldName}' expects '{contract}', got '{actualField}'.");
            }
            if (receiverType is CRecord or CSequence)
            {
                LuaType destination = null;
                if (receiverType is CSequence sequence && IndexKey(expr) is not string)
                    destination = sequence.Element;
                else if ((receiverType is CSequence { Pointer: true } ptr ? ptr.Element : receiverType) is CRecord rec && FfiIndexKey(expr) is string member)
                {
                    if (!rec.Fields.TryGetValue(member, out destination))
                        ReportIssue("inject-field", key?.Range ?? expr.Range, $"No field '{member}' on '{rec.DisplayName}'.");
                }
                var position = Operands(expr.Parent).TakeWhile(n => n.Start < expr.Start).Count();
                if (destination != null && CollectAssignValues(expr.Parent).ElementAtOrDefault(position) is { } rhs)
                {
                    var source = InferExpr(rhs, scope);
                    if (!(destination is CSequence { Pointer: true } && source.Equals(LuaType.Nil)) && !TypeCheck.IsAssignable(destination, source))
                        ReportIssue("assign-type-mismatch", rhs.Range, $"Expected '{destination.DisplayName}', got '{source.DisplayName}'.");
                }
                continue;
            }
            if (receiverType is ObjectType { NewIndex: { } setter } obj)
            {
                if (key != null && obj.OwnKeys.Contains(SemanticModel.UnquoteLuaString(key.Text))) continue;
                var index = Operands(expr).Skip(1).FirstOrDefault();
                var keyType = index == null ? LuaType.String : InferExpr(index, scope);
                if (setter.Params.Count > 1 && !TypeCheck.IsAssignable(setter.Params[1].Type, keyType))
                    ReportIssue("param-type-mismatch", key?.Range ?? index?.Range ?? expr.Range,
                        $"__newindex key '{keyType}' is not assignable to '{setter.Params[1].Type}'.");
                var slot = Operands(expr.Parent).TakeWhile(n => n.Start < expr.Start).Count();
                if (setter.Params.Count > 2 && CollectAssignValues(expr.Parent).ElementAtOrDefault(slot) is { } value)
                {
                    var actual = InferExpr(value, scope);
                    if (!TypeCheck.IsAssignable(setter.Params[2].Type, actual))
                        ReportIssue("param-type-mismatch", value.Range,
                            $"__newindex value '{actual}' is not assignable to '{setter.Params[2].Type}'.");
                }
                continue;
            }
            if (key == null || !_emmyrc.IsDiagnosticEnabled("inject-field")) continue;
            var field = SemanticModel.UnquoteLuaString(key.Text);
            var declaration = receiver.SyntaxKind == NameExpr ? VisibleDeclaration(receiver)?.Syntax?.Parent : null;
            if (declaration != null && TypeFromDocs(declaration) == null && FindLeadingDocs(declaration).Any(c => c.FirstChild(DocTagClass) != null)) continue;
            var type = receiverType;
            if (type is NullableType nullable) type = nullable.Inner;
            if (type is ObjectType && (declaration == null || TypeFromDocs(declaration) == null)) continue;
            if (RejectsField(type, field)) ReportIssue("inject-field", key.Range, $"Cannot add field `{field}` to `{type}`.");
        }
    }

    private static bool IsBracketProbe(SyntaxNode expr)
    {
        if (!IsIndexer(expr)) return false;
        for (var parent = expr.Parent; parent != null; parent = parent.Parent)
        {
            if (parent.SyntaxKind is Block or ClosureExpr) break;
            if (parent.SyntaxKind is IfStat or ElseIfClauseStat or WhileStat or RepeatStat or ForStat or ForRangeStat) return true;
        }
        return false;
    }

    private void MissingRead(SyntaxNode expr, LuaType receiver, string key)
    {
        if (IsFieldWrite(expr) || IsBracketProbe(expr)) return;
        var range = expr.FirstToken(TkName)?.Range ?? Operands(expr).ElementAtOrDefault(1)?.Range;
        if (range.HasValue) ReportIssue("undefined-field", range.Value, $"undefined field '{key}' on '{receiver.DisplayName}'");
    }

    private bool IsBoundedArrayRead(SyntaxNode access, SyntaxNode index)
    {
        var bound = index;
        if (index?.SyntaxKind == NameExpr && VisibleDeclaration(index)?.Syntax is { SyntaxKind: ForStat } loop)
        {
            var limits = Operands(loop).ToArray();
            if (limits.Length is not (2 or 3)) return false;
            long step = 1;
            if (limits.Length == 3 && (!long.TryParse(limits[2].GetText().Replace(" ", ""), out step) || step == 0)) return false;
            bound = limits[step > 0 ? 1 : 0];
        }
        return bound?.SyntaxKind == UnaryExpr && bound.FirstToken(TkLen) != null &&
            MemberIdentity(Operands(bound).FirstOrDefault()) is { } source &&
            MemberIdentity(Operands(access).FirstOrDefault()) == source;
    }

    private LuaType TypedIndex(SyntaxNode expr, LuaType receiver, Scope scope)
    {
        var (key, value) = receiver switch
        {
            ArrayType array => (LuaType.Integer, array.Element),
            GenericType map when map.Base.Equals(LuaType.Table) && map.Args.Count == 2 => (map.Args[0], map.Args[1]),
            _ => (null, null)
        };
        if (key == null) return null;
        var site = Operands(expr).ElementAtOrDefault(1);
        var actual = site == null ? LuaType.String : InferExpr(site, scope);
        if (actual.Equals(LuaType.Unknown) || actual.Equals(LuaType.Any)) return LuaType.Unknown;
        actual = DiagnosticBound(actual, expr);
        // Optional parameters can be absent. Nilability is checked separately from the key domain.
        if (actual is NullableType optionalKey && site?.SyntaxKind==NameExpr && VisibleDeclaration(site)?.Kind==SymbolKind.Param &&
            TypeCheck.IsAssignable(key,optionalKey.Inner)) return value;
        if (receiver is ArrayType && TypeCheck.IsAssignable(LuaType.Number, actual))
        {
            if (receiver is ArrayType { ProvenLength: > 0 } bounded && LiteralKey(site) is long n && n > 0 && n <= bounded.ProvenLength) return value;
            if (!_emmyrc.StrictArrayIndex || MayBeNil(value) || value.Equals(LuaType.Any) ||
                value.Equals(LuaType.Unknown) || IsBoundedArrayRead(expr, site)) return value;
            return new NullableType(value);
        }
        if (TypeCheck.IsAssignable(key, actual) || actual is NamedType named && Hierarchy(named.Name)
            .SelectMany(c => c.BaseTypes).Any(t => TypeCheck.IsAssignable(key, t))) return value;
        MissingRead(expr, receiver, IndexKey(expr)?.ToString() ?? actual.DisplayName);
        return LuaType.Unknown;
    }

    private bool RejectsField(LuaType type, string field)
    {
        ClassSymbol Lookup(string name) => _globals?.FindClass(name) ?? _classByName.GetValueOrDefault(name);
        if (type is UnionType union) return union.Types.Where(t => !t.Equals(LuaType.Nil)).Any() &&
            union.Types.Where(t => !t.Equals(LuaType.Nil)).All(t => RejectsField(t, field));
        if (type is ObjectType obj) return !obj.Fields.Any(f => f.Name == field ||
            f.Name == null && (f.KeyType == null || TypeCheck.IsAssignable(f.KeyType, LuaType.String)));
        if (type is GenericType map && map.Base.Equals(LuaType.Table))
            return map.Args.Count == 2 && !TypeCheck.IsAssignable(map.Args[0], LuaType.String);
        if (type is not (NamedType or GenericType)) return false;
        var name = ClassMembers.Name(type);
        if (Lookup(name) == null || ClassMembers.Resolve(type, Lookup, FindTypeAlias).Any(f => f.Name == field)) return false;
        return !Hierarchy(name).SelectMany(c => c.BaseTypes).Any(t => ClassMembers.Name(t) == "table" && !RejectsField(t, field));
    }
}
