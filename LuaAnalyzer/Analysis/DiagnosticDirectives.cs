using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private readonly List<(int Start, int End, HashSet<string> Codes)> _suppressions = [];

    private Emmyrc ReadDiagnosticDirectives(Emmyrc config)
    {
        var enabled = new HashSet<string>(StringComparer.Ordinal);
        var disabled = new HashSet<string>(StringComparer.Ordinal);
        LineIndex lines = null;
        var root = _tree.Root;
        bool metaFile = false;
        foreach (var tag in root.DescendantsAndSelf())
        {
            if (tag.SyntaxKind == DocTagMeta) metaFile = true;
            if (tag.SyntaxKind != DocTagDiagnostic) continue;
            var action = tag.FirstToken(TkName)?.Text;
            var codes = tag.FirstChild(DocDiagnosticCodeList)?.ChildTokens().Where(t => t.TokenKind == TkName)
                .Select(t => t.Text).ToHashSet(StringComparer.Ordinal);
            // An incomplete list must not accidentally silence every rule.
            if (tag.FirstToken(TkColon) != null && (codes == null || codes.Count == 0)) continue;
            if (action == "enable")
            {
                if (codes != null) enabled.UnionWith(codes);
                continue;
            }
            var comment = tag.Parent;
            if (comment?.SyntaxKind != Comment) continue;
            if (action == "disable")
            {
                // Leading body comments can be trailing trivia of the parameter list.
                // Never follow a declaration owner past the enclosing lexical block.
                var block = comment.Parent;
                if (block?.SyntaxKind == ParamList && block.FirstToken(TkRightParen)?.End <= comment.Start
                    && block.Parent?.SyntaxKind == ClosureExpr)
                    block = block.Parent.FirstChild(Block);
                else if (NextNonTriviaNode(block, comment)?.SyntaxKind == Block)
                    block = NextNonTriviaNode(block, comment);
                while (block != null && block.SyntaxKind != Block) block = block.Parent;
                if (block == null) continue;
                if (block.Parent?.SyntaxKind == Chunk && codes != null) disabled.UnionWith(codes);
                else _suppressions.Add((block.Start, block.End, codes));
                continue;
            }
            if (action is not ("disable-line" or "disable-next-line")) continue;
            lines ??= LineIndex.Parse(root.GetText());
            if (lines.GetLine(comment.End) is not { } line) continue;
            var next = action == "disable-next-line";
            if (next && ++line >= lines.LineCount) continue;
            var start = next ? comment.Start : lines.GetLineOffset(line) ?? 0;
            var end = lines.GetLineOffset(line + 1) ?? root.End + 1;
            _suppressions.Add((start, end, codes));
        }
        return config.ForDiagnosticFile(enabled, disabled, metaFile);
    }

    private bool IsSuppressed(SemanticDiagnostic diagnostic) => _suppressions.Any(s =>
        diagnostic.Range.Start < s.End && (diagnostic.Range.End > s.Start || diagnostic.Range.Start == s.Start) &&
        (s.Codes == null || s.Codes.Contains(diagnostic.Code)));
}
