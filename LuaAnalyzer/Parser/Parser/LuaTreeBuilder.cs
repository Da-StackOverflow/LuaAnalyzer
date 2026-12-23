namespace LuaAnalyzer.Parser;

public sealed class LuaTreeBuilder
{
    private readonly MarkEvent[] _events;
    private readonly GreenNodeBuilder _builder;

    public LuaTreeBuilder(string text, List<MarkEvent> events)
    {
        _events = events.ToArray();
        _builder = new(text);
    }

    public GreenNode Build()
    {
        _builder.StartNode(LuaSyntaxKind.Chunk);
        var parents = new List<LuaSyntaxKind>();

        for (var i = 0; i < _events.Length; i++)
        {
            var ev = _events[i];
            _events[i] = MarkEvent.None();

            switch (ev.EventKind)
            {
                case MarkEventKind.Trivia:
                    break;
                case MarkEventKind.NodeStart when ev.SyntaxKind == LuaSyntaxKind.None:
                    break;
                case MarkEventKind.NodeStart:
                {
                    parents.Add(ev.SyntaxKind);
                    var parentPosition = ev.Parent;
                    while (parentPosition > 0)
                    {
                        var parentEvent = _events[parentPosition];
                        _events[parentPosition] = MarkEvent.None();
                        if (parentEvent.EventKind != MarkEventKind.NodeStart)
                        {
                            throw new InvalidOperationException("expected NodeStart parent");
                        }

                        parents.Add(parentEvent.SyntaxKind);
                        parentPosition = parentEvent.Parent;
                    }

                    for (var p = parents.Count - 1; p >= 0; p--)
                    {
                        _builder.StartNode(parents[p]);
                    }

                    parents.Clear();
                    break;
                }
                case MarkEventKind.NodeEnd:
                    _builder.FinishNode();
                    break;
                case MarkEventKind.EatToken:
                    _builder.Token(ev.TokenKind, ev.Range);
                    break;
            }
        }

        _builder.FinishNode();
        return _builder.Finish();
    }
}
