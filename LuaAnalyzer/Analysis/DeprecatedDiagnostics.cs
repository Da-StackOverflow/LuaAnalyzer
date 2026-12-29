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
        }
        if (expr?.SyntaxKind != NameExpr) return null;
        parts.Push(expr.NameText());
        return (VisibleDeclaration(expr)?.Range.Start ?? -1, string.Join(".", parts));
    }

    internal readonly Dictionary<int,string> DeprecatedSites = new();
    internal readonly Dictionary<string,string> DeprecatedTypes = new(StringComparer.Ordinal);

    private void CheckDeprecated()
    {
        var declarations = DeprecatedSites;
        var members = new Dictionary<(int, string), (int start, string message)>();
        var types = DeprecatedTypes;
        foreach (var comment in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == Comment))
        {
            var tag = comment.FirstChild(DocTagDeprecated);
            if (tag == null) continue;
            var message = tag.TagDescription()?.GetText().Trim();
            if (string.IsNullOrWhiteSpace(message)) message = "deprecated";
            foreach (var type in comment.ChildNodes().Where(n => n.SyntaxKind is DocTagClass or DocTagInterface or DocTagAlias or DocTagEnum))
                if (type.NameText() is { } name) types[name] = message;
            var owner = FindDocOwner(comment);
            if (owner == null) continue;
            foreach (var target in owner.ChildNodes().TakeWhile(n => n.Start < (owner.FirstToken(TkAssign)?.Start ?? int.MaxValue)))
            {
                if (target.SyntaxKind is LocalName or NameExpr) declarations[target.Start] = message;
                if (target.SyntaxKind == IndexExpr && MemberIdentity(target) is { } id) members[id] = (target.Start, message);
            }
        }
        foreach (var node in _tree.Root.DescendantsAndSelf())
        {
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
