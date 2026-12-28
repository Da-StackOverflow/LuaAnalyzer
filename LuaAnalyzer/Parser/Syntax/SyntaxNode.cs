using System.Text;

namespace LuaAnalyzer.Parser;

public abstract class SyntaxElement
{
    public GreenElement Green { get; }
    public SyntaxNode Parent { get; }
    public int Start { get; }

    protected SyntaxElement(GreenElement green, SyntaxNode parent, int start)
    {
        Green = green;
        Parent = parent;
        Start = start;
    }

    public LuaKind Kind => Green.Kind;
    public int Width => Green.Width;
    public int End => Start + Width;
    public SourceRange Range => new(Start, Width);
    public bool IsToken => Green.IsToken;
    public bool IsNode => Green.IsNode;
}

public sealed class SyntaxToken : SyntaxElement
{
    public SyntaxToken(GreenToken green, SyntaxNode parent, int start)
        : base(green, parent, start)
    {
    }

    public LuaTokenKind TokenKind => Kind.ToToken();

    public string Text => ((GreenToken)Green).Text;

    public string GetText() => Text;

    public override string ToString() => $"{TokenKind} \"{Escape(Text)}\" {Range}";

    private static string Escape(string text) =>
        text.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");
}

public sealed class SyntaxNode : SyntaxElement
{
    private SyntaxElement[] _children;

    public SyntaxNode(GreenNode green, SyntaxNode parent, int start)
        : base(green, parent, start)
    {
    }

    public LuaSyntaxKind SyntaxKind => Kind.ToSyntax();

    public GreenNode GreenNode => (GreenNode)Green;

    public IReadOnlyList<SyntaxElement> Children
    {
        get
        {
            if (_children is not null)
            {
                return _children;
            }

            var greens = GreenNode.Children;
            var result = new SyntaxElement[greens.Count];
            var offset = Start;
            for (var i = 0; i < greens.Count; i++)
            {
                var g = greens[i];
                result[i] = g is GreenToken token
                    ? new SyntaxToken(token, this, offset)
                    : new SyntaxNode((GreenNode)g, this, offset);
                offset += g.Width;
            }

            _children = result;
            return result;
        }
    }

    public IEnumerable<SyntaxNode> ChildNodes()
    {
        foreach (var child in Children)
        {
            if (child is SyntaxNode node)
            {
                yield return node;
            }
        }
    }

    public IEnumerable<SyntaxToken> ChildTokens()
    {
        foreach (var child in Children)
        {
            if (child is SyntaxToken token)
            {
                yield return token;
            }
        }
    }

    public SyntaxNode TagDescription()
    {
        var next = Parent?.ChildNodes().FirstOrDefault(n => n.Start >= End && n.Start > Start);
        return next?.SyntaxKind == LuaSyntaxKind.DocDescription ? next : FirstChild(LuaSyntaxKind.DocDescription);
    }

    public SyntaxNode FirstChild(LuaSyntaxKind kind)
    {
        foreach (var child in ChildNodes())
        {
            if (child.SyntaxKind == kind)
            {
                return child;
            }
        }

        return null;
    }

    public IEnumerable<SyntaxNode> ChildrenOfKind(LuaSyntaxKind kind)
    {
        foreach (var child in ChildNodes())
        {
            if (child.SyntaxKind == kind)
            {
                yield return child;
            }
        }
    }

    public SyntaxToken FirstToken(LuaTokenKind kind)
    {
        foreach (var child in Children)
        {
            if (child is SyntaxToken token && token.TokenKind == kind)
            {
                return token;
            }
        }

        return null;
    }

    public SyntaxToken FirstDescendantToken(LuaTokenKind kind)
    {
        foreach (var child in Children)
        {
            if (child is SyntaxToken token && token.TokenKind == kind)
            {
                return token;
            }

            if (child is SyntaxNode node)
            {
                var found = node.FirstDescendantToken(kind);
                if (found is not null)
                {
                    return found;
                }
            }
        }

        return null;
    }

    // A type flag such as (partial) precedes the declaration name in a child node.
    public string NameText() => SyntaxKind is LuaSyntaxKind.DocTagClass or LuaSyntaxKind.DocTagInterface
        or LuaSyntaxKind.DocTagEnum or LuaSyntaxKind.DocTagAlias
        ? FirstToken(LuaTokenKind.TkName)?.Text
        : FirstDescendantToken(LuaTokenKind.TkName)?.Text;

    public IEnumerable<SyntaxNode> DescendantsAndSelf()
    {
        yield return this;
        foreach (var child in ChildNodes())
        {
            foreach (var d in child.DescendantsAndSelf())
            {
                yield return d;
            }
        }
    }

    public IEnumerable<SyntaxNode> Descendants()
    {
        var stack = new Stack<SyntaxNode>();
        stack.Push(this);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            var children = node.ChildNodes().ToList();
            for (var i = children.Count - 1; i >= 0; i--)
            {
                stack.Push(children[i]);
            }
        }
    }

    public string GetText()
    {
        var sb = new StringBuilder(Width);
        AppendText(sb);
        return sb.ToString();
    }

    private void AppendText(StringBuilder sb)
    {
        foreach (var child in Children)
        {
            if (child is SyntaxToken token)
            {
                sb.Append(token.Text);
            }
            else
            {
                ((SyntaxNode)child).AppendText(sb);
            }
        }
    }

    public override string ToString() => Dump(0);

    public string Dump(int indent)
    {
        var pad = new string(' ', indent * 2);
        var sb = new StringBuilder();
        sb.Append(pad).Append(SyntaxKind).Append(' ').Append(Range);
        foreach (var child in Children)
        {
            sb.AppendLine();
            if (child is SyntaxNode node)
            {
                sb.Append(node.Dump(indent + 1));
            }
            else
            {
                sb.Append(pad).Append("  ").Append(child);
            }
        }

        return sb.ToString();
    }

    public static SyntaxNode CreateRoot(GreenNode green) => new(green, null, 0);
}
