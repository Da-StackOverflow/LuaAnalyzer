namespace LuaAnalyzer.Parser;

public sealed class LuaSyntaxTree
{
    public GreenNode GreenRoot { get; }
    public int RemainingMarkDepth { get; internal init; }
    public IReadOnlyList<LuaParseError> Errors { get; }

    public LuaSyntaxTree(GreenNode greenRoot, IReadOnlyList<LuaParseError> errors)
    {
        GreenRoot = greenRoot;
        Errors = errors;
    }

    public SyntaxNode Root => SyntaxNode.CreateRoot(GreenRoot);

    public bool HasSyntaxErrors => Errors.Any(e => e.Kind == LuaParseErrorKind.SyntaxError);
}
