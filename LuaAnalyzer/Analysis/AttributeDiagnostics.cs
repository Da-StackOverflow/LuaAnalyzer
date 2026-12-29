using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private static LuaType Choices(params string[] names) => LuaType.UnionOf(names.Select(s => (LuaType)new LiteralType(s)).ToArray());
    private static readonly Dictionary<string, FunctionParam[]> BuiltinAttributes = new()
    {
        ["deprecated"] = [new("message", LuaType.String, true)],
        ["index_alias"] = [new("name", LuaType.String)],
        ["lsp_optimization"] = [new("code", Choices("skip_table_fields_check", "check_table_field", "delayed_definition"))],
        ["constructor"] = [new("name", LuaType.String), new("root_class", LuaType.String, true), new("strip_self", LuaType.Boolean, true), new("return_mode", Choices("self", "doc", "default"), true)],
        ["field_accessor"] = [new("convention", Choices("camelCase", "PascalCase", "snake_case"), true), new("getter", LuaType.String, true), new("setter", LuaType.String, true)]
    };

    private static bool InFunction(SyntaxNode node)
    {
        for (var p = node?.Parent; p != null; p = p.Parent)
            if (p.SyntaxKind == ClosureExpr) return true;
        return false;
    }

    private void CheckAttributesAndGlobals()
    {
        if (_emmyrc.IsDiagnosticEnabled("global-in-non-module"))
        foreach (var s in _root.Symbols.Where(s => s.Kind == SymbolKind.Global && s.Syntax?.Parent?.SyntaxKind == AssignStat && InFunction(s.Syntax)))
        {
            if (_workspace?.Files.Any(f => f.Model.SyntaxTree != _tree && f.Model.RootScope.Symbols.Any(other =>
                other.Kind == SymbolKind.Global && other.Name == s.Name && !InFunction(other.Syntax))) == true) continue;
            ReportIssue("global-in-non-module", s.Range, "Global variable should only be defined in module scope.");
        }
        foreach (var use in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == DocAttributeUse))
        {
            if (use.FirstChild(TypeName)?.NameText() is not { } name) continue;
            var signatures = new List<IReadOnlyList<FunctionParam>>();
            if (Hierarchy(name).FirstOrDefault() is { } cls)
            {
                if (!Hierarchy(name).Any(c => c.Bases.Contains("Attribute"))) continue;
                signatures.AddRange(cls.Operators.Where(o => o.Name == "call").Select(o => o.Operand).OfType<FunctionType>().Select(f => f.Params));
                if (signatures.Count == 0) signatures.Add([]);
            }
            else if (BuiltinAttributes.TryGetValue(name, out var builtin)) signatures.Add(builtin);
            else continue;
            var args = use.FirstChild(DocAttributeCallArgList)?.ChildrenOfKind(LiteralExpr).ToArray() ?? [];
            var actual = args.Select(a => InferExpr(a, _root)).ToArray();
            static bool Rest(FunctionParam p) => p.Vararg || p.Type is VariadicType;
            static bool Required(FunctionParam p) => !Rest(p) && !p.Optional && !MayBeNil(p.Type);
            bool Accepts(IReadOnlyList<FunctionParam> ps) => !ps.Skip(args.Length).Any(Required) &&
                (args.Length <= ps.Count || ps.Count > 0 && Rest(ps[^1]));
            bool Matches(FunctionParam p, int i)
            {
                var expected = ResolveAlias(p.Type is VariadicType v ? v.Inner : p.Type);
                if (p.Optional && actual[i].Equals(LuaType.Nil)) return true;
                bool Match(LuaType t) => t switch
                {
                    LiteralType lit => Equals(lit.Value, Constant(args[i].ChildTokens().FirstOrDefault())),
                    UnionType u => u.Types.Any(Match),
                    _ => TypeCheck.IsAssignable(t, actual[i])
                };
                return Match(expected);
            }
            var candidates = signatures.Where(Accepts).ToArray();
            var chosen = candidates.FirstOrDefault(ps => Enumerable.Range(0, args.Length).All(i => Matches(ps[Math.Min(i, ps.Count - 1)], i)))
                ?? candidates.FirstOrDefault() ?? signatures[0];
            var message = $"Expected {chosen.Count} parameters but found {args.Length}.";
            if (chosen.Skip(args.Length).Any(Required))
                ReportIssue("attribute-missing-parameter", args.LastOrDefault()?.Range ?? use.Range, message);
            for (int i = 0; i < args.Length; i++)
            {
                if (i >= chosen.Count && (chosen.Count == 0 || !Rest(chosen[^1])))
                {
                    ReportIssue("attribute-redundant-parameter", args[i].Range, message);
                    continue;
                }
                var p = chosen[Math.Min(i, chosen.Count - 1)];
                if (!Matches(p, i)) ReportIssue("attribute-param-type-mismatch", args[i].Range, $"Expected `{p.Type}` but found `{actual[i]}`.");
            }
        }
    }
}
