using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private Symbol ResolveValueDeclaration(SyntaxNode use)
    {
        if (VisibleDeclaration(use) is { } visible) return visible;
        // Forward global declarations and named types are file-wide, locals are not.
        var name = use.NameText();
        return _root.Symbols.LastOrDefault(s => s.Name == name && s.Kind is
            SymbolKind.Global or SymbolKind.Class or SymbolKind.Interface or SymbolKind.Alias or SymbolKind.Enum);
    }

    private Symbol VisibleDeclaration(SyntaxNode use)
    {
        var name = use.NameText();
        for (var scope = _root.InnermostAt(use.Start); scope != null; scope = scope.Parent)
        foreach (var symbol in scope.Symbols.AsEnumerable().Reverse())
        {
            if (symbol.Name != name || symbol.Kind is not (SymbolKind.Local or SymbolKind.Global or SymbolKind.Param)) continue;
            if (symbol.Range.Start > use.Start) continue;
            if (symbol.Syntax is { SyntaxKind: ForRangeStat or ForStat } loop && use.Start < (loop.FirstChild(Block)?.Start ?? loop.End)) continue;
            if (symbol.Syntax?.Parent is { SyntaxKind: LocalStat } stmt && use.Start < stmt.End) continue;
            return symbol;
        }
        return null;
    }

    internal string MethodPath(SyntaxNode expr) => MemberIdentity(expr)?.path;

    private (int root, string path)? MemberIdentity(SyntaxNode expr)
    {
        var parts = new Stack<string>();
        while (expr?.SyntaxKind is IndexExpr or SafeIndexExpr)
        {
            var key = expr.FirstToken(TkName);
            if (key == null) return null;
            parts.Push(key.Text);
            expr = Operands(expr).FirstOrDefault();
            while (expr?.SyntaxKind == ParenExpr) expr = Operands(expr).FirstOrDefault();
        }
        if (expr?.SyntaxKind != NameExpr) return null;
        parts.Push(expr.NameText());
        return (VisibleDeclaration(expr)?.Range.Start ?? -1, string.Join(".", parts));
    }

    internal readonly Dictionary<int,string> DeprecatedSites = new();
    internal readonly Dictionary<string,string> DeprecatedTypes = new(StringComparer.Ordinal);

    private readonly Dictionary<(string,string),string> _deprecatedFields=[];
    private readonly Dictionary<string,string> _typeDescriptions=[];
    public string TypeDescription(string name)=>_typeDescriptions.GetValueOrDefault(name);
    public string DeprecatedType(string name)=>DeprecatedTypes.GetValueOrDefault(name);
    public string DeprecatedField(string name,string field)=>_deprecatedFields.GetValueOrDefault((name,field));
    public string DeprecatedDeclaration(Symbol value)=>DeprecatedSites.GetValueOrDefault(value.Range.Start);

    private void CheckDeprecated()
    {
        var declarations = DeprecatedSites;
        var members = new Dictionary<(int, string), (int start, string message)>();
        var types = DeprecatedTypes;
        foreach (var comment in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == Comment))
        {
            var tags=comment.ChildNodes().ToArray();
            static bool IsType(SyntaxNode t)=>t.SyntaxKind is DocTagClass or DocTagInterface or DocTagAlias or DocTagEnum;
            if (comment.FirstChild(DocDescription) is {} description)
                foreach(var type in tags.Where(IsType)) if(type.NameText() is {} id) _typeDescriptions[id]=string.Join("\n",description.GetText().ReplaceLineEndings("\n").Split('\n').Select(line=>line.TrimStart() is {} s && s.StartsWith("---",StringComparison.Ordinal) ? s[3..].TrimStart() : line)).Trim();
            string message=null;
            foreach(var tag in tags.Where(t=>t.SyntaxKind==DocTagDeprecated))
            {
                var text=tag.TagDescription()?.GetText().Split('\r','\n')[0].Trim();
                if(string.IsNullOrWhiteSpace(text)) text="deprecated";
                var next=tags.FirstOrDefault(t=>t.Start>tag.Start && (IsType(t)||t.SyntaxKind==DocTagField));
                var previous=tags.LastOrDefault(t=>t.Start<tag.Start && IsType(t));
                if(next?.SyntaxKind==DocTagField && previous?.NameText() is {} cls && next.NameText() is {} memberName)
                {
                    _deprecatedFields[(cls,memberName)]=text;
                    continue;
                }
                if((next??previous)?.NameText() is {} name) types[name]=text;
                message=text;
            }
            if(message==null) continue;
            var owner = FindDocOwner(comment);
            if (owner == null) continue;
            foreach (var target in owner.ChildNodes().TakeWhile(n => n.Start < (owner.FirstToken(TkAssign)?.Start ?? int.MaxValue)))
            {
                if (target.SyntaxKind is LocalName or NameExpr) declarations[target.Start] = message;
                if (target.SyntaxKind == IndexExpr && MemberIdentity(target) is { } id) members[id] = (target.Start, message);
            }
        }
        if (!_emmyrc.IsDiagnosticEnabled("deprecated")) return;
        foreach (var node in _tree.Root.DescendantsAndSelf())
        {
            if (_deprecatedFields.Count!=0 && node.SyntaxKind==IndexExpr && !IsFieldWrite(node) && IndexKey(node) is string memberName &&
                Operands(node).FirstOrDefault() is {} receiver && InferExpr(receiver,_root.InnermostAt(node.Start)) is {} receiverType &&
                DeprecatedField(ClassMembers.Name(receiverType),memberName) is {} reasonText)
                ReportIssue("deprecated",node.FirstToken(TkName)?.Range ?? node.Range,reasonText);
            if (node.SyntaxKind==NameExpr && VisibleDeclaration(node)==null && _globals?.FindValue(node.NameText()) is {FilePath:{} path} imported &&
                path!=_analysisPath && _workspace?.FindFile(path)?.Model?.Builder.DeprecatedSites.TryGetValue(imported.Range.Start,out var external)==true)
                ReportIssue("deprecated",node.Range,external);
            if (node.SyntaxKind == NameExpr && VisibleDeclaration(node) is { } decl && decl.Range.Start != node.Start
                && declarations.TryGetValue(decl.Range.Start, out var reason))
                ReportIssue("deprecated", node.FirstToken(TkName)?.Range ?? node.Range, reason);
            if (node.SyntaxKind is IndexExpr or SafeIndexExpr && MemberIdentity(node) is { } key
                && members.TryGetValue(key, out var member) && node.Start > member.start && node.FirstToken(TkName) is { } field)
                ReportIssue("deprecated", field.Range, member.message);
            if (node.SyntaxKind == IndexExpr && node.FirstToken(TkName) is { } legacy &&
                legacy.Text is "foreach" or "foreachi" or "getn" or "setcstacklimit" && !IsFieldWrite(node) &&
                MemberIdentity(node) is { root: -1 } builtin &&
                builtin.path is "table.foreach" or "table.foreachi" or "table.getn" or "debug.setcstacklimit" &&
                StdLib.FindMember(builtin.path.Split('.')[0],legacy.Text,_emmyrc.RuntimeVersion) != null)
                ReportIssue("deprecated",legacy.Range,$"'{builtin.path}' is deprecated.");
            if (node.SyntaxKind == TypeName && node.FirstToken(TkName) is { } token && types.TryGetValue(token.Text, out var text))
                ReportIssue("deprecated", token.Range, text);
        }
    }
}
