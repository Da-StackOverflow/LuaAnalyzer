using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private void CheckLocalDeclarations()
    {
        var used = new HashSet<Symbol>();
        foreach (var use in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == NameExpr))
        {
            var decl = VisibleDeclaration(use);
            if (decl == null || decl.Kind == SymbolKind.Global) continue;
            used.Add(decl);
            var parent = use.Parent;
            if (parent?.SyntaxKind != FuncStat && !(parent?.SyntaxKind == AssignStat && use.Start < parent.ChildTokens().FirstOrDefault(t => t.TokenKind.IsAssignOp())?.Start)) continue;
            var range = use.FirstToken(TkName)?.Range ?? use.Range;
            if (decl.Syntax?.SyntaxKind is ForStat or ForRangeStat)
                ReportIssue("iter-variable-reassign", range, "Should not reassign to iter variable.");
            else if (decl.Syntax?.FirstChild(LuaSyntaxKind.Attribute)?.NameText() == "const")
                ReportIssue("local-const-reassign", range, "Cannot reassign to a constant variable.");
        }
        Visit(_root, new());

        void Visit(Scope scope, Dictionary<string, Symbol> inherited)
        {
            var locals = new Dictionary<string, Symbol>(inherited);
            var symbols = scope.Symbols.Where(s => s.Kind is SymbolKind.Local or SymbolKind.Param && s.Name != "..." && !s.Name.StartsWith('_')).OrderBy(s => s.Range.Start).ToArray();
            int index = 0;
            foreach (var child in scope.Children.OrderBy(s => s.Range.Start))
            {
                while (index < symbols.Length && symbols[index].Range.Start < child.Range.Start) Declare(symbols[index++]);
                Visit(child, locals);
            }
            while (index < symbols.Length) Declare(symbols[index++]);

            void Declare(Symbol s)
            {
                bool self = s.Syntax?.SyntaxKind == ClosureExpr && s.Name == "self";
                var range = self ? s.Syntax.Parent?.FirstChild(IndexExpr)?.FirstToken(TkColon)?.Range ?? s.Range : s.Range;
                if (!used.Contains(s)) ReportIssue("unused", range, self ? "Implicit self is never used; use '.' instead of ':'." : $"{s.Name} is never used; prefix it with an underscore: _{s.Name}.");
                if (!self && locals.TryGetValue(s.Name, out var old))
                {
                    var closure = s.Syntax?.Parent?.Parent;
                    bool ownParameter = s.Kind == SymbolKind.Param && old.Kind == SymbolKind.Local && closure?.SyntaxKind == ClosureExpr
                        && old.Syntax?.Parent?.Start == closure.Parent?.Start;
                    if (!ownParameter) ReportIssue("redefined-local", range, $"Redefined local variable '{s.Name}'.");
                }
                locals[s.Name] = s;
            }
        }
    }
}
