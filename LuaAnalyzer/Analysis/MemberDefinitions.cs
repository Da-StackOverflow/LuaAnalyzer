using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private readonly HashSet<string> _exportedMethods = [];
    internal readonly List<(string Class,string Member,SourceRange Range)> MethodSites = [];
    internal string ReceiverClassName(SyntaxNode receiver)
    {
        if (receiver.SyntaxKind != NameExpr || VisibleDeclaration(receiver)?.Syntax?.Parent is not { } stmt) return null;
        return FindLeadingDocs(stmt).SelectMany(c => c.ChildrenOfKind(DocTagClass)).LastOrDefault()?.FirstToken(TkName)?.Text;
    }

    private void CheckMemberDefinitions()
    {
        var classes = new Dictionary<(int, string), string>();
        var inferredFields=new Dictionary<(string Class,string Key),LuaType>();
        var definitions = new Dictionary<(string Class, string Key), List<SourceRange>>();
        var imports = new Dictionary<(int, string), SemanticBuilder>();
        (int, string) Identity(SyntaxNode n) => (VisibleDeclaration(n)?.Range.Start ?? -1, n.NameText());
        void Define(string cls, string key, SourceRange range, SourceRange? selection = null)
        {
            MethodSites.Add((cls,key,selection ?? range));
            if (!definitions.TryGetValue((cls, key), out var sites)) definitions[(cls, key)] = sites = [];
            sites.Add(range);
        }
        SemanticBuilder Imported(SyntaxNode call) => _workspace != null && SemanticModel.ReadRequireModule(call) is { } path
            ? _workspace.FindModule(path)?.Model.Builder : null;

        foreach (var stmt in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind is LocalStat or AssignStat or FuncStat or GlobalStat))
        {
            var split = stmt.FirstToken(TkAssign)?.Start ?? int.MaxValue;
            var targets = stmt.ChildNodes().Where(n => n.Start < split && n.SyntaxKind is LocalName or NameExpr or IndexExpr).ToArray();
            var values = Operands(stmt).Where(n => n.Start > split).ToArray();
            for (int i = 0; i < targets.Length; i++)
            {
                var target = targets[i];
                var value = values.ElementAtOrDefault(i);
                if (target.SyntaxKind != IndexExpr)
                {
                    var id = target.SyntaxKind == LocalName ? (target.Start, target.NameText()) : Identity(target);
                    // A write in a nested closure does not rebind the enclosing declaration at definition time.
                    if (target.SyntaxKind == NameExpr && VisibleDeclaration(target)?.Syntax?.Parent is { } declaration &&
                        declaration.Parent?.Start != stmt.Parent?.Start) continue;
                    imports.Remove(id);
                    classes.Remove(id);
                    if (value?.SyntaxKind == RequireCallExpr && Imported(value) is { } module) imports[id] = module;
                    var cls = FindLeadingDocs(stmt).SelectMany(c => c.ChildrenOfKind(DocTagClass)).LastOrDefault()?.FirstToken(TkName)?.Text;
                    if (i != 0 || cls == null) continue;
                    classes[id] = cls;
                    if (value?.SyntaxKind != TableObjectExpr) continue;
                    foreach(var entry in value.ChildrenOfKind(TableFieldAssign))
                        if (KeyToken(entry) is {} label && Operands(entry).LastOrDefault() is {SyntaxKind:LiteralExpr} literal && literal.FirstToken(TkNil)==null)
                            inferredFields.TryAdd((cls,SemanticModel.UnquoteLuaString(label.Text)),InferLiteral(literal));
                    foreach (var field in value.ChildrenOfKind(TableFieldAssign))
                        if (Operands(field).LastOrDefault()?.SyntaxKind == ClosureExpr && KeyToken(field) is { } key && key.TokenKind != TkInt)
                            Define(cls, SemanticModel.UnquoteLuaString(key.Text), key.Range);
                    continue;
                }
                var receiver = Operands(target).FirstOrDefault();
                var token = target.FirstToken(TkName) ?? target.FirstChild(LiteralExpr)?.ChildTokens().FirstOrDefault(t => t.TokenKind is TkString or TkLongString);
                if (token == null || receiver == null) continue;
                var member = SemanticModel.UnquoteLuaString(token.Text);
                if (value!=null && receiver.SyntaxKind==NameExpr && _emmyrc.IsDiagnosticEnabled("assign-type-mismatch"))
                {
                    var className=classes.GetValueOrDefault(Identity(receiver)) ?? (VisibleDeclaration(receiver)?.Type is {} boundType ? ClassMembers.Name(boundType) : null);
                    if (receiver.NameText()=="self")
                    {
                        var method=stmt.Parent;
                        while(method!=null && method.SyntaxKind!=FuncStat) method=method.Parent;
                        if (method?.FirstChild(IndexExpr)?.FirstChild(NameExpr) is {} instance) className=ReceiverClassName(instance) ?? className;
                    }
                    if (className!=null && _classByName.TryGetValue(className,out var record) && !record.Fields.Any(f=>f.Name==member))
                    {
                        var actual=InferExpr(value,_root.InnermostAt(value.Start));
                        if (inferredFields.TryGetValue((className,member),out var prior))
                        {
                            if (!actual.Equals(LuaType.Nil) && !FitsDiagnostic(prior,actual,value))
                                ReportIssue("assign-type-mismatch",value.Range,$"Field '{member}' expects '{prior}', got '{actual}'.");
                        }
                        else if(TypeFromDocs(stmt) is {} declared) inferredFields[(className,member)]=declared;
                        else if(value.SyntaxKind==LiteralExpr && !actual.Equals(LuaType.Nil)) inferredFields[(className,member)]=InferLiteral(value);
                    }
                }
                SemanticBuilder imported = null;
                if (receiver.SyntaxKind == RequireCallExpr) imported = Imported(receiver);
                if (receiver.SyntaxKind == NameExpr)
                {
                    var id = Identity(receiver);
                    imports.TryGetValue(id, out imported);
                    if (classes.TryGetValue(id, out var cls) && (stmt.SyntaxKind == FuncStat || value?.SyntaxKind == ClosureExpr))
                        Define(cls, member, target.Range, token.Range);
                }
                if (imported?._exportedMethods.Contains(member) == true)
                    ReportIssue("duplicate-set-field", target.Range, $"Duplicate field `{member}`.");
            }
        }
        foreach (var (key, sites) in definitions)
            if (sites.Count > 1)
                foreach (var site in sites) ReportIssue("duplicate-set-field", site, $"Duplicate field `{key.Key}`.");
        foreach (var ret in OwnReturns(_tree.Root))
            if (Operands(ret).FirstOrDefault() is { SyntaxKind: NameExpr } result && classes.TryGetValue(Identity(result), out var name))
                foreach (var key in definitions.Keys.Where(k => k.Class == name)) _exportedMethods.Add(key.Key);
    }
}
