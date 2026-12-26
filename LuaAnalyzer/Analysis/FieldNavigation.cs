using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    internal static (string Name, SourceRange Range) MemberToken(SyntaxToken token)
    {
        if (token.TokenKind is not (LuaTokenKind.TkString or LuaTokenKind.TkLongString))
            return (token.Text,token.Range);
        var literal = FfiLiteral.Decode(token);
        int skip = token.TokenKind != LuaTokenKind.TkLongString ? 0 : literal.Text switch
        {
            ['\r','\n',..] or ['\n','\r',..] => 2,
            ['\r' or '\n',..] => 1,
            _ => 0
        };
        return (literal.Text[skip..],literal.Map(skip,literal.Text.Length-skip));
    }

    internal IEnumerable<(SyntaxToken Definition,SourceRange Site,LuaType Type,bool Conflict,bool VariableKey)> DeclaredFields(string name,string replacement=null,int? start=null)
    {
        var surface = _workspace?.Files.FirstOrDefault(f => ReferenceEquals(f.Model?.SyntaxTree.Root.Green, _tree.Root.Green))?.ExportType;
        var export = surface as ObjectType;
        if (surface is ObjectType or UnionType)
        {
            var pending = new Stack<ObjectType>();
            var seen = new HashSet<ObjectType>(ReferenceEqualityComparer.Instance);
            if (surface is UnionType union)
                foreach (var obj in union.Types.OfType<ObjectType>()) pending.Push(obj);
            else pending.Push(export);
            while (pending.TryPop(out var ownerType))
            {
                if (!seen.Add(ownerType)) continue;
                foreach (var child in ownerType.Fields.Select(f=>f.ValueType).OfType<ObjectType>()) pending.Push(child);
                foreach (var field in ownerType.Fields)
                {
                    if (field.Definition is not { } token || (name != null && field.Name != name) ||
                        (start.HasValue && !token.Range.ContainsInclusive(start.Value))) continue;
                    var root = token.Parent;
                    while (root.Parent != null) root = root.Parent;
                    if (!ReferenceEquals(root.Green, _tree.Root.Green)) continue;
                    var conflict = replacement != null && ownerType.Fields.Any(f => f.Name == replacement);
                    yield return (token,MemberToken(token).Range,field.ValueType,conflict,false);
                }
            }
        }
        foreach (var node in _tree.Root.DescendantsAndSelf())
        {
            if (start.HasValue && (node.Start > start.Value || node.End <= start.Value)) continue;
            if (node.SyntaxKind is DocTagField or DocObjectField)
            {
                var token=node.FirstToken(LuaTokenKind.TkName);
                if (token == null || token.Text != name || start.HasValue && token.Start != start.Value) continue;
                if (node.SyntaxKind==DocTagField)
                {
                    var cls=_classes.FirstOrDefault(c=>c.Fields.Any(f=>f.Definition?.Start==token.Start));
                    if (cls==null) continue;
                    var field=cls.Fields.First(f=>f.Definition?.Start==token.Start);
                    // A rename can hide an inherited member even without any receiver sites.
                    var conflict = replacement != null && replacement != name &&
                        ClassMembers.Resolve(new NamedType(cls.Name),
                            n => _globals?.FindClass(n) ?? _classByName.GetValueOrDefault(n),
                            FindTypeAlias).Any(f => f.Name == replacement);
                    yield return (token,token.Range,field.Type,conflict,false);
                }
                else yield return (token,token.Range,DocTypeBinder.Bind(node.ChildNodes().LastOrDefault()),
                    replacement!=null && node.Parent.ChildrenOfKind(DocObjectField).Any(f=>f.FirstToken(LuaTokenKind.TkName)?.Text==replacement),false);
                continue;
            }
            SyntaxNode receiver, index;
            SyntaxToken key = null;
            if (node.SyntaxKind == IndexExpr)
            {
                receiver = Operands(node).FirstOrDefault();
                index = Operands(node).Skip(1).FirstOrDefault();
                key = node.FirstToken(LuaTokenKind.TkName);
            }
            else if (node.SyntaxKind == CallExpr && Operands(node).FirstOrDefault() is { SyntaxKind:NameExpr } callee
                && callee.NameText() is "rawget" or "rawset" && VisibleDeclaration(callee) == null
                && node.FirstChild(CallArgList) is { } list)
            {
                var args = Operands(list).ToArray();
                if (args.Length != (callee.NameText() == "rawset" ? 3 : 2)) continue;
                receiver = args[0];
                index = args[1];
            }
            else continue;
            if (receiver == null) continue;
            string fieldName;
            SourceRange site;
            while (index?.SyntaxKind == ParenExpr) index = Operands(index).FirstOrDefault();
            bool variableKey = key == null && index?.SyntaxKind == NameExpr;
            bool ambiguousKey = false;
            if (variableKey)
            {
                // A cursor on the key still denotes the variable, not the member.
                if (start.HasValue || index.FirstToken(LuaTokenKind.TkName) is not { } variable) continue;
                var known = KnownKey(index);
                if (known is KeyChoices choices && choices.Keys.Contains(name))
                {
                    ambiguousKey = choices.Keys.Count > 1;
                    fieldName = name;
                }
                else if (known is string constant) fieldName = constant;
                else continue;
                site = variable.Range;
            }
            else if (key != null)
            {
                fieldName = key.Text;
                site = key.Range;
            }
            else
            {
                if (index?.SyntaxKind != LiteralExpr) continue;
                key = index.FirstToken(LuaTokenKind.TkString) ?? index.FirstToken(LuaTokenKind.TkLongString);
                if (key == null || key.Text.Length < 2 || key.Text[^1] != (key.Text[0] == '[' ? ']' : key.Text[0])) continue;
                (fieldName,site) = MemberToken(key);
                if (site.Length == key.Text.Length) continue;
            }
            if (name != null && name != fieldName) continue;
            if (start.HasValue && (start.Value < site.Start || start.Value >= site.End)) continue;
            var type = node.Parent?.SyntaxKind == FuncStat && ReceiverClassName(receiver) is { } ownerName
                ? LuaType.Named(ownerName)
                : ResolveAlias(InferExpr(receiver,_root.InnermostAt(node.Start)));
            if (type is NullableType nullable) type=nullable.Inner;
            if (type is ModuleType module) type = module.ExportType;
            if (surface is ObjectType or UnionType && ExportRoot(receiver,out var path) is { } root)
            {
                foreach (var ret in OwnReturns(_tree.Root))
                {
                    if (ReachableModuleReturns?.Contains(ret.Start) == false ||
                        Operands(ret).FirstOrDefault() is not { SyntaxKind:NameExpr } result) continue;
                    var route = new Stack<string>(path.Reverse());
                    if (!MatchesExportReceiver(receiver,root,result,route) &&
                        !(_exportChoices.TryGetValue(root.Start,out var choices) &&
                          ReferenceEquals(choices,_exportChoices.GetValueOrDefault(result.Start)))) continue;
                    LuaType nested = export ?? LocalExport(result,result.Start);
                    foreach (var part in route)
                    {
                        var branches = (nested as UnionType)?.Types ?? [nested];
                        var children = branches.OfType<ObjectType>().Select(obj => obj.Fields.FirstOrDefault(f => f.Name == part)?.ValueType)
                            .OfType<LuaType>().ToArray();
                        nested = children.Length == 0 ? null : LuaType.UnionOf(children);
                    }
                    type = nested ?? type;
                    break;
                }
            }
            if (type is UnionType or IntersectionType)
            {
                var parts = type is UnionType variants ? variants.Types : ((IntersectionType)type).Types;
                var fields = parts.Where(t => !t.Equals(LuaType.Nil))
                    .SelectMany(t => ClassMembers.Resolve(t is NullableType q ? q.Inner : t,
                        n => _globals?.FindClass(n) ?? _classByName.GetValueOrDefault(n),FindTypeAlias)).ToArray();
                var matches = fields.Where(f => f.Name == fieldName).ToArray();
                var origins = matches.Select(f => f.Definition).OfType<SyntaxToken>()
                    .DistinctBy(t => (t.Green,t.Start)).ToArray();
                var conflict = replacement != null && (ambiguousKey || origins.Length != 1 ||
                    matches.Any(f => f.Definition == null) || fields.Any(f => f.Name == replacement));
                var combined = ClassMembers.Combine(type,matches.Select(f => f.Type));
                foreach (var origin in origins) yield return (origin,site,combined,conflict,variableKey);
                continue;
            }
            if (type is not (ObjectType or GenericType or NamedType)) continue;
            var members=ClassMembers.Resolve(type,n=>_globals?.FindClass(n) ?? _classByName.GetValueOrDefault(n),FindTypeAlias).ToArray();
            var member=members.FirstOrDefault(f=>f.Name==fieldName);
            if (member?.Definition is { } definition)
                yield return (definition,site,member.Type,replacement!=null && (ambiguousKey || members.Any(f=>f.Name==replacement)),variableKey);
        }
    }

    private sealed record FieldSite(int Table, string Name, SourceRange Range, SyntaxNode Node, bool Write);
    private Point _flowPoint;
    private readonly Dictionary<(int Offset, Point Context), FieldSite> _fieldSites = [];

    private void RecordRawField(SyntaxNode call, State state)
    {
        if (call.FirstChild(NameExpr) is not { } callee || callee.NameText() is not ("rawget" or "rawset") ||
            VisibleDeclaration(callee) != null || call.FirstChild(CallArgList) is not { } list) return;
        var args = Operands(list).ToArray();
        var write = callee.NameText() == "rawset";
        if (args.Length != (write ? 3 : 2) || args[0].SyntaxKind != NameExpr ||
            VisibleDeclaration(args[0]) is not { } owner || args[1].SyntaxKind != LiteralExpr ||
            args[1].ChildTokens().FirstOrDefault(t => t.TokenKind is LuaTokenKind.TkString or LuaTokenKind.TkLongString) is not { } key) return;
        _fieldSites.Remove((key.Start, _flowPoint));
        if (state.Tables.TryGetValue(owner, out var id))
            RecordFieldSite(id, key, call, write);
    }

    private void RecordFieldSite(int id, SyntaxToken key, SyntaxNode node, bool write)
    {
        if (key.TokenKind is not (LuaTokenKind.TkName or LuaTokenKind.TkString or LuaTokenKind.TkLongString)) return;
        var (name,range) = MemberToken(key);
        _fieldSites[(key.Start, _flowPoint)] = new(id,name,range,node,write);
    }

    internal (SourceRange Definition, SourceRange[] Uses, LuaType Type)? FieldAt(int start)
    {
        if (CBindingAt(start) is { } c) return (c.Definition,c.Uses.OrderBy(r => r.Start).ToArray(),c.Type);
        var site = _fieldSites.Values.FirstOrDefault(f => f.Range.Start == start);
        if (site == null) return null;
        var related = _fieldSites.Values.Where(f => f.Name == site.Name).ToArray();
        var tables = related.Where(f => f.Range.Start == start).Select(f => f.Table).ToHashSet();
        var definition = related.Where(f => f.Write && tables.Contains(f.Table)).MinBy(f => f.Range.Start);
        // Shared loop sites must be renamed together, with only one edit per token.
        var uses = new HashSet<SourceRange>();
        bool changed;
        do
        {
            changed = false;
            foreach (var field in related)
            {
                if (tables.Contains(field.Table)) changed |= uses.Add(field.Range);
                if (uses.Contains(field.Range)) changed |= tables.Add(field.Table);
            }
        } while (changed);
        if (definition == null) return null;
        var expr = site.Node;
        if (expr.SyntaxKind == TableFieldAssign) expr = Operands(expr).LastOrDefault();
        else if (expr.SyntaxKind == CallExpr && site.Write) expr = Operands(expr.FirstChild(CallArgList)).ElementAtOrDefault(2);
        else if (IsFieldWrite(expr))
        {
            var slot = Operands(expr.Parent).TakeWhile(n => n.Start < expr.Start).Count();
            expr = CollectAssignValues(expr.Parent).ElementAtOrDefault(slot);
        }
        var type = expr == null ? LuaType.Unknown : InferExpr(expr, _root.InnermostAt(expr.Start));
        return (definition.Range,uses.OrderBy(r => r.Start).ToArray(),type);
    }
}
