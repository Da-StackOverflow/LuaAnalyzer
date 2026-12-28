using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaTokenKind;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public static partial class LuaFormatter
{
    private static SyntaxNode InlineMultilineArgument(SyntaxNode args,string source)
    {
        if(args.FirstToken(TkLeftParen) is not { } open) return null;
        var candidates=args.ChildNodes().Where(n=>n.Start>=open.End &&
            (n.SyntaxKind is ClosureExpr or TableObjectExpr or TableArrayExpr) &&
            !source.AsSpan(open.End,n.Start-open.End).ContainsAny('\r','\n') &&
            source.AsSpan(n.Start,n.End-n.Start).ContainsAny('\r','\n'));
        return candidates.FirstOrDefault();
    }

    // Partition only direct list elements. Nested commas, local names and iterator variables
    // are never candidates. The first line pays the full statement prefix and the last pays 'do'.
    private static void PlanSequences(SyntaxNode root,List<LayoutGap> gaps,Dictionary<int,int> positions,
        int limit,int tab,Func<int,int> size,Action<int,int> line,Func<int,int,bool> editable,string source)
    {
        foreach(var n in root.DescendantsAndSelf())
        {
            bool call=n.SyntaxKind==CallArgList;
            bool loop=n.SyntaxKind is ForStat or ForRangeStat;
            if(!call && !loop && n.SyntaxKind is not (AssignStat or LocalStat or ReturnStat)) continue;
            var marker=n.FirstToken(n.SyntaxKind switch {ForRangeStat=>TkIn,ReturnStat=>TkReturn,CallArgList=>TkLeftParen,_=>TkAssign});
            if(marker==null || !positions.TryGetValue(n.Start,out int first)) continue;
            int end=loop ? n.FirstToken(TkDo)?.End ?? -1 : n.End;
            if(end<=marker.End || !editable(n.Start,end)) continue;
            var cuts=n.ChildTokens().Where(t=>t.TokenKind==TkComma && t.Start>marker.Start && t.Start<end && positions.ContainsKey(t.Start))
                .Select(t=>positions[t.Start]+1).Where(i=>i<gaps.Count && gaps[i].Token.Range.Start<end).ToArray();
            if(cuts.Length==0) continue;
            int stop=cuts[^1];
            while(stop<gaps.Count && gaps[stop].Token.Range.Start<end) stop++;
            if(cuts.Any(i=>gaps[i].Token.Kind is TkShortComment or TkLongComment)) continue;
            int firstEnd=gaps[cuts[0]-1].Token.Range.Start;
            if(firstEnd<marker.End) continue;
            bool block=source.AsSpan(marker.End,firstEnd-marker.End).ContainsAny('\r','\n');
            if(call)
            {
                // Refill from the closing line of the inline multiline argument.
                // Earlier commas belong to the header or to arguments already laid out.
                var anchor=InlineMultilineArgument(n,source);
                if(anchor==null || first+1>=stop || gaps[first+1].First) continue;
                cuts=cuts.Where(i=>gaps[i-1].Token.Range.Start>=anchor.End).ToArray();
                if(cuts.Length==0) continue;
                var tailTable=n.ChildNodes().FirstOrDefault(x=>x.Start>=anchor.End &&
                    (x.SyntaxKind is TableObjectExpr or TableArrayExpr) &&
                    source.AsSpan(x.Start,x.End-x.Start).ContainsAny('\r','\n'));
                if(anchor.SyntaxKind==ClosureExpr && tailTable!=null && positions.TryGetValue(tailTable.Start,out int tableStart))
                {
                    int extraIndent=gaps[tableStart].Depth==gaps[first].Depth ? 1 : 0;
                    line(tableStart,extraIndent);
                    if(extraIndent>0)
                        for(int i=tableStart+1;i<stop && gaps[i].Token.Range.Start<tailTable.End;i++)
                            if(gaps[i].First) line(i,extraIndent);
                    continue;
                }
            }
            int extra=call && gaps[cuts[0]].Depth>gaps[first].Depth ? 0 : 1;
            foreach(int cut in cuts) if(gaps[cut].First) line(cut,extra);
            if(block && !call) { foreach(int cut in cuts) line(cut,1); continue; }
            if(call)
            {
                first=cuts[0]-1;
                while(first>0 && !gaps[first].First) first--;
            }
            if(Enumerable.Range(first+1,stop-first-1).Any(i=>gaps[i].First || gaps[i].Token.Kind is TkLongComment or TkShortComment)) continue;
            int total=0;
            for(int i=first;i<stop;i++) total+=size(i);
            if(total<=limit) continue;
            if(call) line(cuts[0],extra);
            if(call)
            {
                int row=cuts[0];
                for(int j=1;j<cuts.Length;j++)
                {
                    int cut=cuts[j];
                    int next=j+1<cuts.Length ? cuts[j+1] : stop;
                    if(Enumerable.Range(row,next-row).Sum(size)<=limit) continue;
                    line(cut,extra);
                    row=cut;
                }
                continue;
            }
            var starts=new[]{first}.Concat(cuts).ToArray();
            var plan=BalancedCuts(starts,stop,limit,tab,gaps,size,extra);
            foreach(int cut in plan) line(cut,extra);
        }
    }

    // Lexicographic cost: avoid overflow, then minimize lines, then raggedness.
    // Cap the search window to keep large generated lists linear in their length.
    private static IEnumerable<int> BalancedCuts(int[] starts,int stop,int limit,int tab,List<LayoutGap> gaps,Func<int,int> size,int extra,bool preferPackedHead=false)
    {
        int count=starts.Length;
        var prefix=new long[count+1];
        var score=new (long excess,int lines,long spread,long slack)[count+1];
        var widest=new long[count+1];
        var narrowest=new long[count+1];
        narrowest[count]=long.MaxValue;
        var next=new int[count];
        for(int i=0;i<count;i++)
        {
            prefix[i+1]=prefix[i];
            int end=i+1<count ? starts[i+1] : stop;
            for(int j=starts[i];j<end;j++) prefix[i+1]+=size(j);
        }
        for(int i=count-1;i>=0;i--)
        {
            var leading=gaps[starts[i]].Space;
            int leadingWidth=leading.Count(c=>c is not ('\r' or '\n'))+leading.Count(c=>c=='\t')*(tab-1);
            int adjust=i==0 ? 0 : Math.Min(256,gaps[starts[i]].Depth+extra)*tab-leadingWidth;
            score[i]=(long.MaxValue,int.MaxValue,long.MaxValue,long.MaxValue);
            for(int j=i+1;j<=Math.Min(count,i+128);j++)
            {
                long length=prefix[j]-prefix[i]+adjust;
                if(length>limit && j>i+1) break;
                // Compare packed candidates by the width range of their rendered lines.
                long max=Math.Max(length,widest[j]), min=Math.Min(length,narrowest[j]);
                var cost=(score[j].excess+Math.Max(0,length-limit),score[j].lines+1,max-min,Math.Max(0,limit-max));
                // Keep the first candidate on ties, as in the upstream sequence scorer.
                bool packedHead=preferPackedHead && i==0 && j>next[i] && length<=limit &&
                    cost.Item1==score[i].excess && cost.Item2==score[i].lines;
                bool shortHead=preferPackedHead && i==0 && j<next[i] &&
                    cost.Item1==score[i].excess && cost.Item2==score[i].lines;
                if(packedHead || !shortHead && cost.CompareTo(score[i])<0)
                {
                    score[i]=cost; next[i]=j;
                    widest[i]=max; narrowest[i]=min;
                }
            }
        }
        for(int i=next[0];i<count;i=next[i]) yield return starts[i];
    }
}
