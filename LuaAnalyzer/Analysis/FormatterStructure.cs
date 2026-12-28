using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaTokenKind;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public static partial class LuaFormatter
{
    public enum Separator { Always, Never, Multiline }
    public enum CallStyle { Preserve, Always, Omit }
    public enum LambdaStyle { Preserve, Always, Never }
    private static bool NeedsStructure(Layout l) => l.TrailingComma != null || l.TableSeparator != null ||
        l.CallParens != CallStyle.Preserve || l.SimpleLambda != LambdaStyle.Preserve || !l.PreserveSemicolon || l.AlignAssignments || l.AlignFields;

    private static IReadOnlyList<Change> StructuralEdits(string source,ParserConfig config,int width,bool spaces,int limit,Layout layout)
    {
        var plain=layout with {TrailingComma=null,TableSeparator=null,CallParens=default,SimpleLambda=default,
            PreserveSemicolon=true,AlignAssignments=false,AlignFields=false};
        string Normalize(string s)=>Format(s,config,width,spaces,null,limit,plain);
        var original=LuaParser.Parse(source,config);
        if(original.HasSyntaxErrors) return Edits(source,config,width,spaces,null,limit,plain);
        var text=Normalize(source);
        var newline=layout.Newline ?? (source.Contains("\r\n") ? "\r\n" : source.Contains('\n') ? "\n" : source.Contains('\r') ? "\r" : Environment.NewLine);
        // Each stage sees actual positions after the preceding layout pass.
        for(int stage=0;stage<3;stage++)
        {
            var tree=LuaParser.Parse(text,config);
            if(tree.HasSyntaxErrors) return [];
            var tokens=new LuaLexer(text,config.LexerConfig).Tokenize().Where(t=>t.Kind is not (TkEof or TkEndOfLine or TkWhitespace)).ToArray();
            var index=tokens.Select((t,i)=>(t.Range.Start,i)).ToDictionary(p=>p.Start,p=>p.i);
            var edits=new List<Change>();
            var removed=new HashSet<int>();
            var additions=new Dictionary<int,List<(LuaTokenKind,string)>>();
            int Start(int i)=>tokens[i].Range.Start;
            int End(int i)=>tokens[i].Range.End;
            bool Comment(int i)=>tokens[i].Kind is TkLongComment or TkShortComment;
            void Remove(int i){removed.Add(i); edits.Add(new(tokens[i].Range,""));}
            void Insert(int i,LuaTokenKind kind,string value)
            {
                if(!additions.TryGetValue(i,out var list)) additions[i]=list=new();
                list.Add((kind,value));
                edits.Add(new(new SourceRange(kind==TkLeftParen ? Start(i) : End(i-1),0),value));
            }
            void Gap(int i,string value)=>edits.Add(new(new SourceRange(End(i-1),Start(i)-End(i-1)),value));
            var anchors=new List<(int Pos,int Parent,bool Field)>();
            foreach(var n in tree.Root.DescendantsAndSelf())
            {
                if(stage==0 && !layout.PreserveSemicolon && n.Parent?.SyntaxKind==Block && n.SyntaxKind!=EmptyStat && n.FirstToken(TkSemicolon) is { } semi && index.TryGetValue(semi.Start,out int si))
                {
                    int next=si+1;
                    while(next<tokens.Length && Comment(next)) next++;
                    if(next==tokens.Length || tokens[next].Kind!=TkLeftParen && text.AsSpan(End(si),Start(next)-End(si)).ContainsAny('\r','\n')) Remove(si);
                }
                if(stage==0 && n.SyntaxKind==CallArgList && layout.CallParens!=CallStyle.Preserve && n.ChildNodes().ToArray() is [var arg] &&
                    arg.SyntaxKind is LiteralExpr or TableObjectExpr or TableArrayExpr && index.TryGetValue(arg.Start,out int a) && tokens[a].Kind is TkString or TkLongString or TkLeftBrace)
                {
                    int b=a;
                    while(b+1<tokens.Length && Start(b+1)<arg.End) b++;
                    if(n.FirstToken(TkLeftParen)==null && layout.CallParens==CallStyle.Always)
                    { Insert(a,TkLeftParen,"("); Insert(b+1,TkRightParen,")"); }
                    else if(layout.CallParens==CallStyle.Omit && a>0 && b+1<tokens.Length && n.FirstToken(TkLeftParen)?.Start==Start(a-1) && n.FirstToken(TkRightParen)?.Start==Start(b+1))
                    { Remove(a-1); Remove(b+1); }
                }
                if(stage==0 && layout.SimpleLambda!=LambdaStyle.Preserve && n.SyntaxKind==ClosureExpr && n.FirstToken(TkFunction)!=null &&
                    n.ChildrenOfKind(Block).FirstOrDefault()?.ChildNodes().ToArray() is [var stat] && stat.SyntaxKind is ReturnStat or CallExprStat or AssignStat or LocalStat &&
                    n.ChildrenOfKind(ParamList).FirstOrDefault()?.FirstToken(TkRightParen) is { } close && n.FirstToken(TkEnd) is { } end)
                {
                    int x=index[close.Start]+1,y=index[end.Start];
                    if(x>=y || Enumerable.Range(x,y-x).Any(Comment) || text.AsSpan(Start(x),End(y-1)-Start(x)).ContainsAny('\n','\r')) continue;
                    bool single=layout.SimpleLambda==LambdaStyle.Always;
                    int line=text.LastIndexOfAny(['\r','\n'],close.Start)+1;
                    if(single && limit>0 && End(x-1)-line+End(y-1)-Start(x)+5>limit) continue;
                    Gap(x,single ? " " : newline); Gap(y,single ? " " : newline);
                }
                if(stage==1 && (layout.TableSeparator ?? layout.TrailingComma) is { } mode && n.SyntaxKind is TableObjectExpr or TableArrayExpr &&
                    n.FirstToken(TkLeftBrace) is { } open && n.FirstToken(TkRightBrace) is { } right)
                {
                    int i=index[right.Start]-1;
                    while(i>=0 && Comment(i)) i--;
                    if(i<0 || Start(i)<=open.Start) continue;
                    bool wanted=mode==Separator.Always || mode==Separator.Multiline && text.AsSpan(open.Start,right.Start-open.Start).ContainsAny('\n','\r');
                    if(tokens[i].Kind is TkComma or TkSemicolon) { if(!wanted) Remove(i); }
                    else if(wanted) Insert(i+1,TkComma,",");
                }
                if(stage==2 && (layout.AlignFields && n.SyntaxKind==TableFieldAssign || layout.AlignAssignments && n.SyntaxKind is LocalStat or AssignStat) && n.FirstToken(TkAssign) is { } eq)
                    anchors.Add((eq.Start,n.Parent.Start,n.SyntaxKind==TableFieldAssign));
            }
            if(stage==2) Align(text,anchors,limit,edits,layout.AcrossComments);
            if(edits.Count==0) continue;
            var candidate=Apply(text,edits.OrderBy(e=>e.Range.Start).ThenBy(e=>e.Range.Length).ToArray());
            var expected=new List<(LuaTokenKind,string)>();
            for(int i=0;i<=tokens.Length;i++)
            {
                if(additions.TryGetValue(i,out var list)) expected.AddRange(list);
                if(i<tokens.Length && !removed.Contains(i)) expected.Add((tokens[i].Kind,text[Start(i)..End(i)]));
            }
            var actual=new LuaLexer(candidate,config.LexerConfig).Tokenize().Where(t=>t.Kind is not (TkEof or TkEndOfLine or TkWhitespace)).Select(t=>(t.Kind,candidate[t.Range.Start..t.Range.End]));
            if(!expected.SequenceEqual(actual)) continue;
            var parsed=LuaParser.Parse(candidate,config);
            if(parsed.HasSyntaxErrors || !Shape(tree.Root).SequenceEqual(Shape(parsed.Root))) continue;
            text=stage==2 ? candidate : Normalize(candidate);
        }
        if(text==source) return [];
        var final=LuaParser.Parse(text,config);
        if(final.HasSyntaxErrors || !Shape(original.Root).SequenceEqual(Shape(final.Root))) return [];
        return [new(new SourceRange(0,source.Length),text)];
    }
    private static IEnumerable<(LuaSyntaxKind,int)> Shape(SyntaxNode root)=>root.DescendantsAndSelf().Select(n=>(n.SyntaxKind,n.ChildNodes().Count()));

    private static void Align(string text,List<(int Pos,int Parent,bool Field)> anchors,int limit,List<Change> changes,bool across)
    {
        bool Connected(int from,int to)
        {
            if(from==to) return true;
            if(!across || from>to) return false;
            int last=to-(text[to-1]=='\n' && to-from>1 && text[to-2]=='\r' ? 2 : 1);
            foreach(var line in text.AsSpan(from,last-from).EnumerateLines())
                if(!line.TrimStart().StartsWith("--")) return false;
            return true;
        }
        var rows=anchors.Select(a=>{
            int start=text.LastIndexOfAny(['\r','\n'],a.Pos)+1;
            int end=text.IndexOfAny(['\r','\n'],a.Pos);
            if(end<0) end=text.Length;
            int next=end;
            if(next<text.Length && text[next]=='\r') next++;
            if(next<text.Length && text[next]=='\n') next++;
            return (a.Pos,a.Parent,a.Field,start,next,col:a.Pos-start,len:end-start);
        }).OrderBy(r=>r.Pos).ToArray();
        for(int i=0;i<rows.Length;)
        {
            int j=i+1;
            while(j<rows.Length && rows[j].Parent==rows[i].Parent && rows[j].Field==rows[i].Field && Connected(rows[j-1].next,rows[j].start)) j++;
            var group=rows[i..j];
            int column=group.Max(r=>r.col);
            if(limit<=0 || group.All(r=>r.len+column-r.col<=limit))
                foreach(var row in group.Where(r=>r.col<column)) changes.Add(new(new SourceRange(row.Pos,0),new string(' ',column-row.col)));
            i=j;
        }
    }
}
