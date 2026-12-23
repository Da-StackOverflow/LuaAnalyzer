namespace LuaAnalyzer.Parser;

public abstract class GreenElement
{
    public LuaKind Kind { get; }
    public int Width { get; }

    protected GreenElement(LuaKind kind, int width)
    {
        Kind = kind;
        Width = width;
    }

    public bool IsToken => Kind.IsToken;
    public bool IsNode => Kind.IsSyntax;
}

public sealed class GreenToken : GreenElement
{
    public string Text { get; }

    public GreenToken(LuaTokenKind kind, string text)
        : base(kind, text.Length)
    {
        Text = text;
    }
}

public sealed class GreenNode : GreenElement
{
    public IReadOnlyList<GreenElement> Children { get; }

    public GreenNode(LuaSyntaxKind kind, IReadOnlyList<GreenElement> children)
        : base(kind, SumWidth(children))
    {
        Children = children;
    }

    private static int SumWidth(IReadOnlyList<GreenElement> children)
    {
        var w = 0;
        for (var i = 0; i < children.Count; i++)
        {
            w += children[i].Width;
        }

        return w;
    }
}

public sealed class GreenNodeBuilder
{
    private readonly struct Frame
    {
        public readonly LuaSyntaxKind Kind;
        public readonly int Start;

        public Frame(LuaSyntaxKind kind, int start)
        {
            Kind = kind;
            Start = start;
        }
    }

    private readonly List<GreenElement> _elements = [];
    private readonly Stack<Frame> _parents = new();
    private readonly string _text;

    public GreenNodeBuilder(string text)
    {
        _text = text;
    }

    public void StartNode(LuaSyntaxKind kind)
    {
        _parents.Push(new Frame(kind, _elements.Count));
    }

    public void Token(LuaTokenKind kind, SourceRange range)
    {
        var text = _text.Substring(range.Start, range.Length);
        _elements.Add(new GreenToken(kind, text));
    }

    public void FinishNode()
    {
        var frame = _parents.Pop();
        var count = _elements.Count - frame.Start;
        var children = new GreenElement[count];
        for (var i = 0; i < count; i++)
        {
            children[i] = _elements[frame.Start + i];
        }

        _elements.RemoveRange(frame.Start, count);
        _elements.Add(new GreenNode(frame.Kind, children));
    }

    public GreenNode Finish()
    {
        if (_elements.Count != 1 || _elements[0] is not GreenNode root)
        {
            throw new InvalidOperationException("Green tree is not finished.");
        }

        return root;
    }
}
