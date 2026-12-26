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
        var start = frame.Start;
        var end = _elements.Count;
        bool Trivia(int index)
        {
            var kind = _elements[index].Kind;
            if (kind.ToToken() is LuaTokenKind.TkWhitespace or LuaTokenKind.TkEndOfLine) return true;
            if (frame.Kind is LuaSyntaxKind.Comment or LuaSyntaxKind.TypeMultiLineUnion) return false;
            return kind.ToToken() == LuaTokenKind.TkDocContinue ||
                kind.ToSyntax() is LuaSyntaxKind.Comment or LuaSyntaxKind.DocDescription;
        }
        if (frame.Kind is LuaSyntaxKind.Block or LuaSyntaxKind.Chunk)
        {
            var floor = _parents.TryPeek(out var parent) ? parent.Start : 0;
            while (start > floor && Trivia(start-1)) start--;
        }
        else
        {
            while (start < end && Trivia(start)) start++;
            while (end > start && Trivia(end-1)) end--;
        }
        var children = new GreenElement[end-start];
        _elements.CopyTo(start,children,0,children.Length);
        _elements.RemoveRange(start,children.Length);
        _elements.Insert(start,new GreenNode(frame.Kind,children));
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
