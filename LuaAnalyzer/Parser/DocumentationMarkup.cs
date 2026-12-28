namespace LuaAnalyzer.Parser;

internal sealed class DocumentationMarkup
{
    private readonly List<SourceRange> _fences = [];
    private readonly CancellationToken _token;
    internal readonly List<(int Opening,string Language,List<SourceRange> Lines)> Examples = [];
    private static string ExampleLanguage(ReadOnlySpan<char> info)
    {
        info=info.Trim();
        if (info.StartsWith("{code-block}") || info.StartsWith("{code}")) info=info[(info.IndexOf('}')+1)..].TrimStart();
        int end=info.IndexOfAny(' ','\t');
        if (end>=0) info=info[..end];
        var name=info.ToString().ToLowerInvariant();
        return name switch
        {
            "lua" or "luajit" => "lua",
            "vim" or "vimscript" => "vim",
            "json" or "shell" or "sql" or "protobuf" => name,
            _ => null
        };
    }
    private readonly List<(int Type,SourceRange Range)> _continuations=[];

    private void CollectMultiline(string source,List<SourceRange> lines)
    {
        var text=new System.Text.StringBuilder();
        var starts=new List<int>();
        foreach (var line in lines)
        {
            if (text.Length>0) text.Append('\n');
            starts.Add(text.Length);
            text.Append(source,line.Start,line.Length);
        }
        foreach (var (type,span) in Scan(text.ToString(),0,true))
        {
            if (type is not (5 or 6)) continue;
            int first=starts.BinarySearch(span.Start), last=starts.BinarySearch(span.End-1);
            if (first<0) first=~first-1;
            if (last<0) last=~last-1;
            if (first==last) continue;
            int left=lines[first].Start+span.Start-starts[first];
            int right=lines[last].Start+span.End-starts[last];
            int a=left,b=right;
            while (a<lines[first].End && source[a]==source[left]) a++;
            while (b>lines[last].Start && source[b-1]==source[left]) b--;
            _plainDelimiters.Add(SourceRange.FromStartEnd(left,a));
            _plainDelimiters.Add(SourceRange.FromStartEnd(b,right));
            for (int i=first;i<=last;i++)
            {
                int from=lines[i].Start+Math.Max(0,span.Start-starts[i]);
                int to=lines[i].Start+Math.Min(lines[i].Length,span.End-starts[i]);
                if (to>from) _continuations.Add((type,SourceRange.FromStartEnd(from,to)));
            }
        }
    }
    private readonly List<SourceRange> _plainDelimiters = [];

    private static int ListPrefix(ReadOnlySpan<char> text)
    {
        if (text.Length < 2) return 0;
        int i=0;
        if (text[0] is '-' or '*' or '+') i=1;
        else
        {
            while (i<text.Length && i<9 && char.IsAsciiDigit(text[i])) i++;
            if (i==0 || i>=text.Length || text[i] is not ('.' or ')')) return 0;
            i++;
        }
        if (i>=text.Length || text[i] is not (' ' or '\t')) return 0;
        var padding=text[i..].Length-text[i..].TrimStart().Length;
        return i+(padding>4?1:padding);
    }

    private void Heading(ReadOnlySpan<char> content,int start)
    {
        int hashes=0;
        while (hashes<content.Length && content[hashes]=='#') hashes++;
        if (hashes is 0 or >6 || hashes==content.Length || !char.IsWhiteSpace(content[hashes])) return;
        int body=content.Length-content[hashes..].TrimStart().Length;
        _plainDelimiters.Add(new SourceRange(start,body));
        int tail=content.TrimEnd().Length;
        int last=tail;
        while (last>body && content[last-1]=='#') last--;
        if (last<tail && char.IsWhiteSpace(content[last-1]))
            _plainDelimiters.Add(SourceRange.FromStartEnd(start+Math.Max(body,content[..last].TrimEnd().Length),start+tail));
    }

    public DocumentationMarkup(string source, CancellationToken token, bool descriptionOnly = false)
    {
        _token = token;
        char fence = default;
        int width = 0, opening = 0, literalIndent = -1;
        int quoteDepth=0, fenceQuote=0, fenceIndent=0;
        List<SourceRange> example=null;
        bool options=false, yaml=false, firstOption=false;
        int optionIndent=-1;
        void BeginExample(int offset,ReadOnlySpan<char> info,bool rst=false)
        {
            options=rst || info.TrimStart().StartsWith("{");
            firstOption=!rst;
            yaml=false;
            optionIndent=-1;
            example=null;
            if (!descriptionOnly && ExampleLanguage(info) is string language) Examples.Add((offset,language,example=[]));
        }
        void ExampleLine(int end,ReadOnlySpan<char> line)
        {
            if (example==null) return;
            var body=line.TrimStart();
            int indent=line.Length-body.Length;
            if (options)
            {
                bool boundary=body.TrimEnd().SequenceEqual("---");
                if (yaml)
                {
                    if (boundary) yaml=options=false;
                    return;
                }
                if (firstOption && boundary) { yaml=true; return; }
                firstOption=false;
                if (body.IsEmpty)
                {
                    if (optionIndent>=0) options=false;
                    return;
                }
                if (optionIndent>=0 && indent>optionIndent) return;
                if (body.Length>2 && body[0]==':' && char.IsAsciiLetter(body[1]))
                {
                    int i=2;
                    while (i<body.Length && (char.IsAsciiLetterOrDigit(body[i]) || body[i] is '-' or '_')) i++;
                    if (i<body.Length && body[i]==':' && (i+1==body.Length || char.IsWhiteSpace(body[i+1])))
                    {
                        optionIndent=indent;
                        return;
                    }
                }
                options=false;
            }
            example.Add(new SourceRange(end-line.Length,line.TrimEnd('\r').Length));
        }
        var lists=new Stack<int>();
        var paragraph=new List<SourceRange>();
        void Flush()
        {
            if (paragraph.Count>1) CollectMultiline(source,paragraph);
            paragraph.Clear();
        }
        for (int pos = 0; pos < source.Length;)
        {
            token.ThrowIfCancellationRequested();
            var end = source.IndexOf('\n', pos);
            if (end < 0) end = source.Length;
            var line = source.AsSpan(pos,end-pos);
            var previousDepth=quoteDepth;
            var previousIndent=lists.Count==0?0:lists.Peek();
            bool newItem=false;
            if (width>0) Flush();
            if (!descriptionOnly) line = line.TrimStart();
            if (!descriptionOnly && !line.StartsWith("---"))
            {
                Flush();
                if (width > 0) _fences.Add(SourceRange.FromStartEnd(opening,pos));
                width = 0;
                literalIndent = -1;
                lists.Clear();
            }
            else
            {
                if (!descriptionOnly)
                {
                    line = line[3..];
                    if (line.StartsWith(" ")) line=line[1..];
                }
                int depth=0;
                while (depth<128 && (width==0 || depth<fenceQuote))
                {
                    var quoted=line.TrimStart();
                    if (line.Length-quoted.Length>3 || !quoted.StartsWith(">")) break;
                    line=quoted[1..];
                    if (line.StartsWith(" ")) line=line[1..];
                    depth++;
                }
                var content = line.TrimStart();
                var indent = line.Length-content.Length;
                if (width>0 && (depth!=fenceQuote || !content.IsEmpty && indent<fenceIndent))
                {
                    _fences.Add(SourceRange.FromStartEnd(opening,pos));
                    width=0;
                }
                if (quoteDepth!=depth) { lists.Clear(); literalIndent=-1; quoteDepth=depth; }
                if (width==0 && !content.IsEmpty)
                {
                    while (lists.Count>0 && lists.Peek()>indent) lists.Pop();
                    while (lists.Count<128 && indent-(lists.Count==0?0:lists.Peek())<4 && ListPrefix(content) is int prefix && prefix>0)
                    {
                        indent+=prefix;
                        newItem=true;
                        lists.Push(indent);
                        content=content[prefix..];
                        var trimmed=content.TrimStart();
                        indent+=content.Length-trimmed.Length;
                        content=trimmed;
                    }
                }
                int baseline=lists.Count==0?0:lists.Peek();
                if (width == 0 && literalIndent >= 0 && (content.IsEmpty || indent > literalIndent))
                {
                    ExampleLine(end,line);
                    Flush();
                    _fences.Add(SourceRange.FromStartEnd(pos,end));
                    pos=end+1;
                    continue;
                }
                literalIndent = width == 0 && (content.StartsWith(".. code-block::") || content.StartsWith(".. code::") ||
                    content.StartsWith(".. sourcecode::") || content.TrimEnd().EndsWith("::")) ? indent : -1;
                if (width==0)
                {
                    example=null;
                    if (literalIndent>=0 && content.StartsWith(".. ")) BeginExample(end-content.Length,content[(content.IndexOf("::")+2)..],rst:true);
                }
                else if (example!=null)
                {
                    int run=0;
                    while (run<content.Length && content[run]==fence) run++;
                    if (indent-baseline>=4 || run<width || !content[run..].Trim().IsEmpty)
                        ExampleLine(end,line);
                }
                if (width == 0 && (indent-baseline>=4 || line.StartsWith("\t") || line.StartsWith(" \t")))
                {
                    Flush();
                    _fences.Add(SourceRange.FromStartEnd(pos,end));
                    pos=end+1;
                    continue;
                }
                line = content;
                if (width==0)
                {
                    var markers=_plainDelimiters.Count;
                    Heading(content,end-content.Length);
                    if (newItem || previousDepth!=depth || previousIndent!=baseline) Flush();
                    if (content.TrimEnd().IsEmpty || markers!=_plainDelimiters.Count || content.StartsWith("@") ||
                        content.StartsWith("```") || content.StartsWith("~~~") || content.Contains("]: ",StringComparison.Ordinal)) Flush();
                    else paragraph.Add(new SourceRange(end-content.Length,content.TrimEnd().Length));
                }
                if (indent-baseline<4 && line.Length >= 3 && line[0] is '`' or '~' or ':')
                {
                    int n=1;
                    while (n < line.Length && line[n] == line[0]) n++;
                    var info=line[n..].TrimStart();
                    bool codeDirective=info.StartsWith("{code-block}") || info.StartsWith("{code}");
                    if (width == 0 && n >= 3 && (line[0]!=':' || codeDirective) && (line[0] != '`' || !line[n..].Contains('`')))
                    {
                        if (line[0]==':')
                        {
                            if (paragraph.Count>0 && paragraph[^1].Start==end-content.Length) paragraph.RemoveAt(paragraph.Count-1);
                            Flush();
                        }
                        BeginExample(end-content.Length,line[n..]);
                        (fence,width,opening,fenceQuote,fenceIndent)=(line[0],n,pos,depth,baseline);
                    }
                    else if (width > 0 && line[0] == fence && n >= width && line[n..].Trim().IsEmpty)
                    {
                        _fences.Add(SourceRange.FromStartEnd(opening,end));
                        width=0;
                    }
                }
            }
            pos=end+1;
        }
        Flush();
        if (width > 0) _fences.Add(SourceRange.FromStartEnd(opening,source.Length));
    }

    public IEnumerable<(int Type, SourceRange Range)> Emphasis(string text, int start) =>
        Scan(text,start).Where(m => m.Type is 5 or 6).Concat(_continuations.Where(m => m.Range.Start>=start && m.Range.Start<start+text.Length));

    private readonly Dictionary<int,int> _definitions = new();
    private readonly Dictionary<string,string> _targets = new(StringComparer.OrdinalIgnoreCase);
    private static string NormalizeLabel(string label) => string.Join(' ',label.Split((char[])null,StringSplitOptions.RemoveEmptyEntries));

    public void IndexReferences(string source,IEnumerable<SyntaxNode> descriptions)
    {
        IndexReferenceRanges(source,descriptions.Select(n => n.Range),false);
    }

    private void IndexReferenceRanges(string source,IEnumerable<SourceRange> descriptions,bool plain)
    {
        var fence = 0;
        foreach (var node in descriptions)
        {
            for (int pos=node.Start;pos<node.End;)
            {
                _token.ThrowIfCancellationRequested();
                var end=source.IndexOf('\n',pos,node.End-pos);
                if (end<0) end=node.End;
                var start=pos;
                pos=end+1;
                while (start<end && char.IsWhiteSpace(source[start])) start++;
                if (start+3<=end && source.AsSpan(start,3).SequenceEqual("---")) start+=3;
                while (start<end && char.IsWhiteSpace(source[start])) start++;
                if (start>=end || source[start]!='[') continue;
                var before=source.AsSpan(source.LastIndexOf('\n',start)+1,start-source.LastIndexOf('\n',start)-1).Trim();
                if (plain ? !before.IsEmpty : !before.SequenceEqual("---")) continue;
                while (fence<_fences.Count && _fences[fence].End<=start) fence++;
                if (fence<_fences.Count && _fences[fence].Start<=start) continue;
                var line=source[start..end].TrimEnd();
                int close=line.IndexOf("]:",StringComparison.Ordinal);
                if (close<2 || close>1000 || line.AsSpan(1,close-1).IndexOfAny('[',']')>=0) continue;
                var label=NormalizeLabel(line[1..close]);
                var rest=line[(close+2)..].TrimStart();
                if (label.Length==0 || rest.Length==0) continue;
                bool angle=rest[0]=='<';
                int stop=angle ? rest.IndexOf('>') : rest.AsSpan().IndexOfAny(' ','\t');
                if (angle && stop<2) continue;
                if (stop<0) stop=rest.Length;
                var destination=rest[(angle?1:0)..stop];
                var title=rest[(angle?stop+1:stop)..];
                if (title.Length!=0)
                {
                    if (!char.IsWhiteSpace(title[0])) continue;
                    title=title.Trim();
                    if (title.Length<2 || title[0] is not ('\'' or '"' or '(') || title[^1]!=(title[0]=='('?')':title[0])) continue;
                }
                _definitions[start]=end;
                _targets.TryAdd(label,destination);
            }
        }
    }

    public IEnumerable<(string Name, SourceRange Range)> Links(string text,int start)
    {
        foreach (var item in Scan(text,start))
        {
            if (item.Type is not (0 or 1)) continue;
            var name=text.Substring(item.Range.Start-start,item.Range.Length);
            if (item.Type==0) yield return (name,item.Range);
            else if (_targets.TryGetValue(NormalizeLabel(name),out var destination)) yield return (destination,item.Range);
        }
    }

    internal IEnumerable<(int Type, SourceRange Range)> PlaintextMarks(string text)
    {
        IndexReferenceRanges(text,[new SourceRange(0,text.Length)],true);
        foreach (var (start,end) in _definitions)
        {
            int line = text.LastIndexOf('\n',start)+1;
            yield return (2,SourceRange.FromStartEnd(line,Math.Min(end+1,text.Length)));
        }
        foreach (var mark in Scan(text,0))
            if (mark.Type is 2 or 5 or 6) yield return mark;
        foreach (var range in _plainDelimiters) yield return (2,range);
    }

    private IEnumerable<(int Type, SourceRange Range)> Scan(string text, int start,bool paragraph=false)
    {
        var stack = new List<(char Marker,int Width,int Start)>();
        var fence = 0;
        var brackets = new Stack<int>();
        for (int i=0;i<text.Length;)
        {
            _token.ThrowIfCancellationRequested();
            while (fence < _fences.Count && _fences[fence].End <= start+i) fence++;
            if (!paragraph && fence < _fences.Count && _fences[fence].Start <= start+i)
            {
                stack.Clear(); i=_fences[fence].End-start; continue;
            }
            char ch=text[i];
            if(ch=='{' && text.AsSpan(i).StartsWith("{@link ",StringComparison.Ordinal))
            {
                int close=text.IndexOf('}',i+7,Math.Min(2048,text.Length-i-7));
                if(close>i+7 && text.AsSpan(i+7,close-i-7).IndexOfAny('\r','\n','{')<0)
                {
                    int begin=i+7;
                    while(begin<close && char.IsWhiteSpace(text[begin])) begin++;
                    int end=begin;
                    while(end<close && text[end]!='|' && !char.IsWhiteSpace(text[end])) end++;
                    if(end>begin)
                    {
                        int label=end;
                        while(label<close && (text[label]=='|' || char.IsWhiteSpace(text[label]))) label++;
                        yield return (0,SourceRange.FromStartEnd(start+begin,start+end));
                        yield return (2,SourceRange.FromStartEnd(start+i,start+begin));
                        yield return (2,new SourceRange(start+close,1));
                        if(label<close) _plainDelimiters.Add(SourceRange.FromStartEnd(start+begin,start+label));
                        i=close+1;continue;
                    }
                }
            }
            if (ch=='\\' && i+1<text.Length && Punctuation(text[i+1])) { i+=2; continue; }
            if (ch is '\r' or '\n') { if (!paragraph) stack.Clear(); brackets.Clear(); }
            if (ch=='<' && (text.AsSpan(i+1).StartsWith("https://",StringComparison.OrdinalIgnoreCase) ||
                text.AsSpan(i+1).StartsWith("http://",StringComparison.OrdinalIgnoreCase)))
            {
                int end=i+1;
                while (end<text.Length && text[end] is not ('<' or '>') && !char.IsWhiteSpace(text[end]) && !char.IsControl(text[end])) end++;
                if (end<text.Length && text[end]=='>')
                {
                    yield return (0,SourceRange.FromStartEnd(start+i+1,start+end));
                    yield return (2,new SourceRange(start+i,1));
                    yield return (2,new SourceRange(start+end,1));
                    i=end+1;
                    continue;
                }
            }
            if (ch=='[')
            {
                if (_definitions.TryGetValue(start+i,out var definition)) { i=definition-start; continue; }
                brackets.Push(i);
            }
            if (ch==']' && brackets.TryPop(out var opening))
            {
                if (_targets.Count>0 && (i+1==text.Length || text[i+1]!='('))
                {
                    int begin=opening+1,finish=i,after=i+1;
                    if (after<text.Length && text[after]=='[')
                    {
                        int close=text.IndexOf(']',after+1,Math.Min(1000,text.Length-after-1));
                        if (close<0 || text.AsSpan(after+1,close-after-1).IndexOfAny('\n','\r','[')>=0) { i++; continue; }
                        if (close>after+1) { begin=after+1; finish=close; }
                        after=close+1;
                    }
                    if (finish>begin && finish-begin<=999 && _targets.ContainsKey(NormalizeLabel(text[begin..finish])))
                    {
                        yield return (1,SourceRange.FromStartEnd(start+begin,start+finish));
                        yield return (2,new SourceRange(start+opening,1));
                        yield return (2,SourceRange.FromStartEnd(start+i,start+after));
                    }
                    i=after;
                    continue;
                }
                if (i+1<text.Length && text[i+1]=='(' && DestinationEnd(text,i+2) is int end)
                {
                    int from=i+2;
                    while (from<end-1 && char.IsWhiteSpace(text[from])) from++;
                    bool angle=from<end-1 && text[from]=='<';
                    if (angle) from++;
                    int to=from;
                    while (to<end-1 && (angle ? text[to]!='>' : !char.IsWhiteSpace(text[to]))) to++;
                    if (to>from && (!angle || text[to]=='>'))
                    {
                        yield return (0,SourceRange.FromStartEnd(start+from,start+to));
                        yield return (2,SourceRange.FromStartEnd(start+opening,start+opening+1));
                        yield return (2,SourceRange.FromStartEnd(start+i,start+end));
                    }
                    i=end;
                    continue;
                }
            }
            if (ch is not ('*' or '_' or '`')) { i++; continue; }
            int pos=i++;
            while (i<text.Length && text[i]==ch) i++;
            int count=i-pos;
            if (ch=='`')
            {
                for (int j=i;j<text.Length && text[j] is not ('\r' or '\n');)
                {
                    if (text[j++]!='`') continue;
                    var first=j-1;
                    while (j<text.Length && text[j]=='`') j++;
                    if (j-first==count) { i=j; break; }
                }
                continue;
            }
            if (count>3) continue;
            var left=pos==0?' ':text[pos-1]; var right=i==text.Length?' ':text[i];
            var lp=Punctuation(left); var rp=Punctuation(right);
            var lw=char.IsWhiteSpace(left); var rw=char.IsWhiteSpace(right);
            bool opens=!rw && (!rp || lw || lp), closes=!lw && (!lp || rw || rp);
            bool canOpen=opens && (ch=='*' || !closes || lp);
            bool canClose=closes && (ch=='*' || !opens || rp);
            int remaining=count;
            while (canClose && remaining>0 && stack.Count>0)
            {
                var top=stack[^1];
                if (top.Marker!=ch || top.Width>remaining && top.Width!=3) break;
                stack.RemoveAt(stack.Count-1);
                var range=SourceRange.FromStartEnd(start+top.Start,start+i);
                if (top.Width is 1 or 3) yield return (5,range);
                if (top.Width is 2 or 3) yield return (6,range);
                if (top.Width>remaining) stack.Add((ch,top.Width-remaining,i));
                remaining-=top.Width;
            }
            if (canOpen && remaining>0 && stack.Count<128) stack.Add((ch,remaining,i-remaining));
        }
    }
    private int? DestinationEnd(string text, int start)
    {
        int depth=1;
        char close=default;
        for (int j=start;j<text.Length;j++)
        {
            if ((j & 255)==0) _token.ThrowIfCancellationRequested();
            var c=text[j];
            if (c is '\n' or '\r') break;
            if (c=='\\' && j+1<text.Length && Punctuation(text[j+1])) { j++; continue; }
            if (close!=default) { if(c==close) close=default; continue; }
            if (c=='<' && j==start) close='>';
            else if (c is '\'' or '"' && j>start && char.IsWhiteSpace(text[j-1])) close=c;
            else if (c=='(' && ++depth>128) return null;
            else if (c==')' && --depth==0) return j+1;
        }
        return null;
    }

    private static bool Punctuation(char c) => char.IsPunctuation(c) || char.IsSymbol(c);
}
