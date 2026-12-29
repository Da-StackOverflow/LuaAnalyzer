using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private bool CanExpandIteration(SyntaxNode loop)
    {
        if (Operands(loop).FirstOrDefault() is not { SyntaxKind: CallExpr } call ||
            Operands(call).FirstOrDefault() is not { SyntaxKind: NameExpr } fn || fn.NameText() is not ("ipairs" or "pairs") ||
            VisibleDeclaration(fn) != null || loop.FirstChild(Block) is not { } body) return false;
        var nodes = body.Descendants().ToArray();
        return nodes.Any(n => n.SyntaxKind == AssignStat || n.SyntaxKind == CallExpr && n.FirstChild(NameExpr)?.NameText() == "rawset") &&
            !nodes.Any(n => n.SyntaxKind is GotoStat or LabelStat or TableObjectExpr or TableArrayExpr or TableEmptyExpr);
    }

    private List<Action<State>> IterationSteps(SyntaxNode loop, State input, int budget)
    {
        var call = Operands(loop).First();
        var ordered = call.FirstChild(NameExpr)?.NameText() == "ipairs";
        if (call.FirstChild(CallArgList) is not { } args || Operands(args).FirstOrDefault() is not { } source ||
            TableIdentity(source, input) is not int parent || Shape(input, parent) is not ObjectType obj || obj.Metatable != null) return null;
        if(!ordered && LiteralPairs(source)!=null && !loop.FirstChild(Block).Descendants().Any(n=>n.SyntaxKind is IndexExpr or CallExpr)) return null;
        var variables = _root.InnermostAt(loop.Start).Symbols.Where(s => s.Syntax?.Range.Equals(loop.Range) == true)
            .OrderBy(s => s.Range.Start).ToArray();
        if (variables.Length < 2) return null;
        var fields = obj.Fields.Where(f => !f.ValueType.Equals(LuaType.Nil)).ToArray();
        if (fields.Any(f => f.Optional || FieldKey(f) == null)) return null;
        if (ordered)
        {
            fields = fields.Where(f => FieldKey(f) is long n && n > 0).OrderBy(f => (long)FieldKey(f))
                .TakeWhile((f, i) => (long)FieldKey(f) == i + 1).ToArray();
        }
        // pairs has no specified order. Never assume which element receives an early write.
        else if (fields.Length > 1 && loop.FirstChild(Block).Descendants().Any(n => n.SyntaxKind is BreakStat or ReturnStat)) return null;
        if (fields.Length == 0 || fields.Length > budget) return null;
        var steps = new List<Action<State>>();
        foreach (var field in fields)
        {
            var key = FieldKey(field);
            if (key == null) return null;
            steps.Add(state =>
            {
                var index = variables[0];
                var element = variables[1];
                state.Tables.Remove(element);
                state.ClearChoices(element);
                state.KnownConstants.Remove(element);
                state.KnownConstants[index] = key;
                state[index] = ExactKeyType(key);
                state[element] = field.ValueType;
                if (state.Children.TryGetValue((parent, key), out var child))
                {
                    state[element] = Shape(state, child);
                    state.Tables[element] = child;
                }
            });
        }
        return steps;
    }
}
