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
            PreserveSemicolon=true,AlignAssignments=false,AlignFields=false,
            ExpandLambdaCalls=layout.ExpandLambdaCalls || layout.SimpleLambda==LambdaStyle.Never && (layout.RequireFieldSignal || layout.ReflowMultiline)};
        string Normalize(string s)=>Format(s,config,width,spaces,null,limit,plain);
        IEnumerable<(LuaSyntaxKind,int)> Structure(SyntaxNode root) => layout.RequireFieldSignal || layout.ReflowMultiline
            ? root.DescendantsAndSelf().Where(n=>n.SyntaxKind!=EmptyStat).Select(n=>(n.SyntaxKind,n.ChildNodes().Count(c=>c.SyntaxKind!=EmptyStat))) : Shape(root);
        var original=LuaParser.Parse(source,config);
        if(original.HasSyntaxErrors) return Edits(source,config,width,spaces,null,limit,plain);
        // Match table ordinals, since whitespace and optional parentheses change offsets.
        var fieldSignals=original.Root.DescendantsAndSelf().Where(n=>n.SyntaxKind is TableObjectExpr or TableArrayExpr)
            .Select(t=>t.ChildrenOfKind(TableFieldAssign).Any(f=>f.FirstToken(TkAssign) is { } eq && eq.Start>0 &&
                (source[eq.Start-1]=='\t' || eq.Start>1 && source[eq.Start-1]==' ' && source[eq.Start-2]==' '))).ToArray();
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
            var additions=new Dictionary<int,List<(LuaTokenKind,string)>>();
            var removed=new HashSet<int>();
            if(stage==0 && (layout.RequireFieldSignal || layout.ReflowMultiline))
            {
                foreach(var list in tree.Root.DescendantsAndSelf().Where(n=>n.SyntaxKind is ParamList or CallArgList))
                {
                    if(list.FirstToken(TkLeftParen) is not { } left || list.FirstToken(TkRightParen) is not { } right ||
                        !index.TryGetValue(left.Start,out int openIndex) || !index.TryGetValue(right.Start,out int closeIndex)) continue;
                    bool moved=false;
                    foreach(var comma in list.ChildTokens().Where(t=>t.TokenKind==TkComma))
                    {
                        if(!index.TryGetValue(comma.Start,out int ci) || ci<=openIndex+2 || ci+1>=closeIndex ||
                            tokens[ci-1].Kind!=TkShortComment || Comment(ci-2) || Comment(ci+1) ||
                            text.AsSpan(End(ci-2),Start(ci-1)-End(ci-2)).ContainsAny('\r','\n') ||
                            text.AsSpan(End(ci-1),Start(ci)-End(ci-1)).Trim().Length!=0) continue;
                        // Keep the comment on its argument, moving only the separator across it.
                        Insert(ci-1,TkComma,","); Remove(ci);
                        moved=true;
                    }
                    if(!moved) continue;
                    if(!text.AsSpan(End(openIndex),Start(openIndex+1)-End(openIndex)).ContainsAny('\r','\n')) Gap(openIndex+1,newline);
                    if(!text.AsSpan(End(closeIndex-1),Start(closeIndex)-End(closeIndex-1)).ContainsAny('\r','\n')) Gap(closeIndex,newline);
                }
            }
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
                if(stage==0 && (layout.RequireFieldSignal || layout.ReflowMultiline) && n.SyntaxKind==EmptyStat &&
                    n.FirstToken(TkSemicolon) is { } empty && index.TryGetValue(empty.Start,out int e) && e+1<tokens.Length &&
                    tokens[e+1].Kind is TkEnd or TkElse or TkElseIf or TkUntil) Remove(e);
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
                if(stage==1 && (n.SyntaxKind is TableObjectExpr or TableArrayExpr) &&
                    (layout.TableSeparator ?? layout.TrailingComma) is { } mode &&
                    n.FirstToken(TkLeftBrace) is { } open && n.FirstToken(TkRightBrace) is { } right)
                {
                    int i=index[right.Start]-1;
                    while(i>=0 && Comment(i)) i--;
                    if(i<0 || Start(i)<=open.Start) continue;
                    // Preserve an explicit terminal separator on an expanded value
                    // followed by another value in a statement list.
                    if((layout.RequireFieldSignal || layout.ReflowMultiline) && layout.TableSeparator==null && n.Parent is { } statement &&
                        statement.SyntaxKind is AssignStat or LocalStat or ReturnStat &&
                        statement.ChildTokens().Any(t=>t.TokenKind==TkComma && t.Start>=n.End) &&
                        text.AsSpan(open.End,right.Start-open.End).ContainsAny('\r','\n')) continue;
                    bool wanted=mode==Separator.Always || mode==Separator.Multiline && text.AsSpan(open.Start,right.Start-open.Start).ContainsAny('\n','\r');
                    if(tokens[i].Kind is TkComma or TkSemicolon)
                    {
                        if(!wanted) Remove(i);
                        else
                        {
                            // A trailing separator on its own line after a field's
                            // short comment belongs before that comment.
                            int field=i-1;
                            while(field>=0 && Comment(field)) field--;
                            if(field>=0 && Start(field)>open.Start && field+1<i &&
                                tokens[field+1].Kind==TkShortComment &&
                                !text.AsSpan(End(field),Start(field+1)-End(field)).ContainsAny('\r','\n'))
                            {
                                Insert(field+1,tokens[i].Kind,text[Start(i)..End(i)]);
                                Remove(i);
                                int after=End(i);
                                while(after<text.Length && text[after] is ' ' or '\t') after++;
                                if(after<text.Length && text[after] is '\r' or '\n')
                                {
                                    int next=after+1;
                                    if(text[after]=='\r' && next<text.Length && text[next]=='\n') next++;
                                    edits.Add(new(new SourceRange(End(i),next-End(i)),""));
                                }
                            }
                        }
                    }
                    else if(wanted) Insert(i+1,TkComma,",");
                }
                if(stage==2 && (layout.AlignFields && n.SyntaxKind==TableFieldAssign || layout.AlignAssignments && n.SyntaxKind is LocalStat or AssignStat) && n.FirstToken(TkAssign) is { } eq)
                    anchors.Add((eq.Start,n.Parent.Start,n.SyntaxKind==TableFieldAssign));
            }
            if(stage==2)
            {
                if((layout.RequireFieldSignal || layout.ReflowMultiline) && layout.AlignFields)
                {
                    var aligned=tree.Root.DescendantsAndSelf().Where(n=>n.SyntaxKind is TableObjectExpr or TableArrayExpr)
                        .Where((n,i)=>i<fieldSignals.Length && fieldSignals[i]).Select(n=>n.Start).ToHashSet();
                    anchors.RemoveAll(a=>a.Field && !aligned.Contains(a.Parent));
                }
                Align(text,anchors,limit,edits,layout.AcrossComments);
            }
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
            if(parsed.HasSyntaxErrors || !Structure(tree.Root).SequenceEqual(Structure(parsed.Root))) continue;
            text=stage==2 ? candidate : Normalize(candidate);
        }
        if(text==source) return [];
        var final=LuaParser.Parse(text,config);
        if(final.HasSyntaxErrors || !Structure(original.Root).SequenceEqual(Structure(final.Root))) return [];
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
