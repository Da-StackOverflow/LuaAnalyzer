using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaTokenKind;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public static partial class LuaFormatter
{
    public readonly record struct SequenceInfo(bool PreserveMultiline,int PrefixWidth);
    public static SequenceInfo SequenceLayout(string source,SyntaxNode node,Layout layout)
    {
        int start=node.Start;
        while(start>0 && source[start-1] is not ('\r' or '\n'))start--;
        bool prefer=node.SyntaxKind switch {CallArgList=>layout.PreferCallArgsLayoutFromSource,TableObjectExpr or TableArrayExpr=>layout.PreferTableLayoutFromSource,_=>false};
        return new(prefer && source.AsSpan(node.Start,node.End-node.Start).ContainsAny('\r','\n'),node.Start-start);
    }
    public static bool HasInlineComment(string source,SyntaxNode node)
    {
        foreach(var comment in node.ChildNodes().Where(n=>n.SyntaxKind==Comment))
        {
            int start=comment.Start;
            while(start>node.Start && source[start-1] is ' ' or '\t')start--;
            if(start>node.Start && source[start-1] is not ('\r' or '\n'))return true;
        }
        return false;
    }
    private sealed class LayoutGap(int begin,LuaTokenData token,int depth,string space,bool first)
    {
        internal readonly int Begin=begin;
        internal int Depth=depth;
        internal readonly LuaTokenData Token=token;
        internal string Space=space;
        internal bool First=first;
    }

    // Restore the continuation anchor on the receiver spine, including the bodies
    // of arguments on continued segments. Do not treat a namespace as a receiver call.
    private static void RestoreExplicitChainIndent(SyntaxNode root,List<LayoutGap> gaps,
        Dictionary<int,int> positions,string unit,Func<int,int,bool> editable)
    {
        foreach(var tail in root.DescendantsAndSelf().Where(n=>n.SyntaxKind==CallExpr && n.Parent?.SyntaxKind!=IndexExpr))
        {
            if(!editable(tail.Start,tail.End)) continue;
            int first=gaps.Count;
            for(var call=tail;call?.SyntaxKind==CallExpr;)
            {
                var member=call.ChildNodes().FirstOrDefault();
                if(member?.SyntaxKind!=IndexExpr || member.ChildNodes().FirstOrDefault() is not { } receiver) break;
                var separator=member.ChildTokens().FirstOrDefault(t=>t.TokenKind is TkDot or TkColon);
                if(separator==null) break;
                if(positions.TryGetValue(separator.Start,out int i) && gaps[i].First)
                {
                    // Only standalone comments immediately preceding the segment share its anchor.
                    while(i>0 && gaps[i-1].First && (gaps[i-1].Token.Kind is TkShortComment or TkLongComment) &&
                        gaps[i-1].Token.Range.Start>=receiver.End) i--;
                    first=i;
                }
                call=receiver;
            }
            for(int i=first;i<gaps.Count && gaps[i].Token.Range.Start<tail.End;i++)
            {
                gaps[i].Depth++;
                if(gaps[i].First) gaps[i].Space+=unit;
            }
        }
    }

    private static bool LegacyBooleanComparison(SyntaxNode n) => n.SyntaxKind==BinaryExpr &&
        n.Parent is { SyntaxKind: BinaryExpr } parent && parent.ChildTokens().Any(t=>t.TokenKind is TkAnd or TkOr) &&
        parent.ChildNodes().FirstOrDefault(c=>c.SyntaxKind!=Comment)?.Start<n.Start &&
        n.ChildTokens().Any(t=>t.TokenKind is TkEq or TkNe or TkLt or TkLe or TkGt or TkGe);

    private static void WrapLines(string source,SyntaxNode root,List<LayoutGap> gaps,HashSet<int> operators,
        string unit,int width,int limit,SourceRange? selection,List<(int Start,int End)> disabled,Layout layout)
    {
        var newline = layout.Newline ?? (source.Contains("\r\n") ? "\r\n" : source.Contains('\n') ? "\n" : source.Contains('\r') ? "\r" : Environment.NewLine);
        var groups = new Dictionary<int,(int End,bool Table,Expansion Mode)>();
        foreach (var node in root.DescendantsAndSelf().Where(n => n.SyntaxKind is CallArgList or ParamList or TableObjectExpr or TableArrayExpr))
        {
            bool table = node.SyntaxKind is TableObjectExpr or TableArrayExpr;
            var open = node.FirstToken(table ? TkLeftBrace : TkLeftParen);
            var close = node.FirstToken(table ? TkRightBrace : TkRightParen);
            if (open != null && close != null) groups[open.Start]=(close.Start,table,table ? layout.TableExpand : node.SyntaxKind == ParamList ? layout.FuncParamsExpand : layout.CallArgsExpand);
        }
        int tabSize=Math.Clamp(width,1,32);
        int Size(int i) => gaps[i].Token.Range.Length + gaps[i].Space.Count(c => c is not ('\n' or '\r')) + gaps[i].Space.Count(c => c=='\t')*(tabSize-1);
        int Length(int a,int b)
        {
            int total=0;
            for(int i=a;i<b;i++) total+=Size(i);
            return total;
        }
        void Break(int i,int extra=0)
        {
            gaps[i].Space=newline+string.Concat(Enumerable.Repeat(unit,Math.Min(256,gaps[i].Depth+extra)));
            gaps[i].First=true;
        }
        bool upstream=layout.ReflowMultiline || layout.RequireFieldSignal;
        var attachedComparisons=new HashSet<int>();
        if(upstream)
            foreach(var expression in root.DescendantsAndSelf().Where(n=>n.SyntaxKind==BinaryExpr))
            {
                if(expression.ChildNodes().Where(n=>n.SyntaxKind!=Comment).ToArray() is not [var left,var right] ||
                    left.SyntaxKind!=CallExpr || right.SyntaxKind is not (LiteralExpr or NameExpr) ||
                    !source.AsSpan(left.Start,left.End-left.Start).ContainsAny('\r','\n') ||
                    right.Start<left.End || source.AsSpan(left.End,right.End-left.End).ContainsAny('\r','\n') || right.End-right.Start>16) continue;
                var op=expression.ChildTokens().FirstOrDefault(t=>t.TokenKind is TkEq or TkNe or TkLt or TkLe or TkGt or TkGe);
                if(op!=null) attachedComparisons.Add(op.Start);
            }
        var legacyBooleanTails=new Dictionary<int,int>();
        if(upstream || layout.PreferCallArgsLayoutFromSource || layout.PreferTableLayoutFromSource || layout.PreferChainBreakOnStatementTail)
        {
            var positions=gaps.Select((g,i)=>(g.Token.Range.Start,i)).ToDictionary(x=>x.Start,x=>x.i);
            bool Editable(int start,int end) => (selection is not { } r || start>=r.Start && end<=r.End) &&
                !disabled.Any(d=>d.Start<end && d.End>start);
            void NewLineAt(int i,int extra=0)
            {
                if(!gaps[i].First) Break(i,extra);
                else if(extra>0)
                {
                    var prefix=gaps[i].Space.ContainsAny('\r','\n') ? newline : "";
                    gaps[i].Space=prefix+string.Concat(Enumerable.Repeat(unit,Math.Min(256,gaps[i].Depth+extra)));
                }
            }
            if(upstream && !layout.PreferBinaryChainOperandPerLine)
                foreach(var expr in root.DescendantsAndSelf().Where(LegacyBooleanComparison))
                {
                    var lhs=expr.ChildNodes().FirstOrDefault(n=>n.SyntaxKind!=Comment);
                    if(lhs?.SyntaxKind!=CallExpr || !Editable(expr.Parent.Start,expr.Parent.End) ||
                        lhs.FirstChild(CallArgList) is not { } args || args.FirstToken(TkLeftParen) is not { } open ||
                        args.FirstToken(TkRightParen) is not { } close || !positions.TryGetValue(open.Start,out int start) ||
                        !positions.TryGetValue(close.Start,out int stop) || stop<=start+1) continue;
                    var op=expr.ChildTokens().FirstOrDefault(t=>operators.Contains(t.Start));
                    if(op==null || !positions.TryGetValue(op.Start,out int comparison) || comparison<=stop) continue;
                    legacyBooleanTails[open.Start]=comparison;
                    if(!Enumerable.Range(start+1,stop-start).Any(i=>gaps[i].First)) continue;
                    for(int i=start+1;i<=stop;i++)
                    {
                        gaps[i].Depth++;
                        if(gaps[i].First) gaps[i].Space+=unit;
                    }
                    NewLineAt(comparison,2);
                }
            if(upstream && !layout.PreferChainBreakOnStatementTail)
                RestoreExplicitChainIndent(root,gaps,positions,unit,Editable);
            if(upstream) PlanSequences(root,gaps,positions,limit,tabSize,Size,NewLineAt,Editable,source);
            foreach(var n in root.DescendantsAndSelf())
            {
                bool table=n.SyntaxKind is TableObjectExpr or TableArrayExpr;
                if(upstream && n.SyntaxKind==IfStat && n.FirstToken(TkEnd) is { } finish &&
                    positions.TryGetValue(n.Start,out int head) && positions.TryGetValue(finish.Start,out int tailIndex) &&
                    Editable(n.Start,finish.End) && !source.AsSpan(n.Start,finish.End-n.Start).ContainsAny('\r','\n') &&
                    (n.FirstChild(ElseClauseStat)!=null || n.FirstChild(ElseIfClauseStat)!=null || Length(head,tailIndex+1)>limit-tabSize))
                {
                    foreach(var clause in n.ChildNodes().Where(x=>x.SyntaxKind is ElseClauseStat or ElseIfClauseStat).Prepend(n))
                    {
                        if(clause!=n && positions.TryGetValue(clause.Start,out int clauseIndex)) NewLineAt(clauseIndex);
                        if(clause.FirstChild(Block)?.ChildNodes().FirstOrDefault() is { } statement && positions.TryGetValue(statement.Start,out int statementIndex)) NewLineAt(statementIndex);
                    }
                    NewLineAt(tailIndex);
                }
                bool forced=false;
                if(upstream && table && n.Parent?.SyntaxKind is LocalStat or AssignStat && n.Parent.Start>0)
                {
                    int lineStart=source.LastIndexOfAny(['\n','\r'],n.Parent.Start-1)+1;
                    int prevEnd=lineStart;
                    while(prevEnd>0 && source[prevEnd-1] is '\r' or '\n') prevEnd--;
                    if(prevEnd>0)
                    {
                        int prevStart=source.LastIndexOfAny(['\n','\r'],prevEnd-1)+1;
                        var annotation=source.AsSpan(prevStart,prevEnd-prevStart).TrimStart();
                        forced=annotation.StartsWith("---@class ") || annotation.StartsWith("---@enum ") || annotation.StartsWith("--- @class ") || annotation.StartsWith("--- @enum ");
                    }
                }
                if(upstream && table && n.ChildNodes().Any(x=>x.SyntaxKind==TableFieldAssign) &&
                    n.DescendantsAndSelf().Any(x=>x.SyntaxKind==Comment && x.Parent?.Start==n.Start)) forced=true;
                if(upstream && n.SyntaxKind==CallArgList && n.FirstChild(ClosureExpr) is { } callback)
                {
                    if(layout.SimpleLambda==LambdaStyle.Never || layout.ExpandLambdaCalls &&
                        source.AsSpan(callback.Start,callback.End-callback.Start).ContainsAny('\r','\n')) forced=true;
                    if(n.FirstToken(TkRightParen) is { } closeCall && positions.TryGetValue(closeCall.Start,out int closePos) &&
                        positions.TryGetValue(callback.Start,out int fnPos) && n.ChildNodes().FirstOrDefault()?.Start!=callback.Start &&
                        source.AsSpan(callback.Start,callback.End-callback.Start).ContainsAny('\r','\n') && Editable(n.Start,n.End))
                    {
                        int anchor=fnPos;
                        while(anchor>0 && !gaps[anchor].First) anchor--;
                        int header=fnPos;
                        while(header<closePos && !gaps[header+1].First) header++;
                        if(Length(anchor,header+1)>=limit) forced=true;
                        else if(!gaps[fnPos].First && callback.End<closeCall.Start && source.AsSpan(callback.End,closeCall.Start-callback.End).Contains(',')) NewLineAt(closePos);
                    }
                }
                if(forced || table && layout.PreferTableLayoutFromSource || n.SyntaxKind==CallArgList && layout.PreferCallArgsLayoutFromSource)
                {
                    var open=n.FirstToken(table ? TkLeftBrace : TkLeftParen);
                    if(open==null || !groups.TryGetValue(open.Start,out var group) || group.Mode==Expansion.Never ||
                        !positions.TryGetValue(open.Start,out int left) || !positions.TryGetValue(group.End,out int right) || right<=left+1 ||
                        !Editable(open.Start,group.End+1) || !forced && !SequenceLayout(source,n,layout).PreserveMultiline) continue;
                    // Only direct children are boundaries; commas inside closures and nested lists belong to their own nodes.
                    if(!table && gaps[left+1].Depth==gaps[left].Depth)
                    {
                        for(int i=left+1;i<right;i++)
                        {
                            gaps[i].Depth++;
                            if(gaps[i].First) gaps[i].Space+=unit;
                        }
                    }
                    foreach(var item in n.ChildNodes())
                        if(positions.TryGetValue(item.Start,out int i) && i>left && i<right && gaps[i].Token.Kind is not (TkShortComment or TkLongComment)) NewLineAt(i);
                    NewLineAt(right);
                    if(table && n.Parent?.SyntaxKind==TableFieldAssign && right+1<gaps.Count &&
                        gaps[right+1].Token.Kind==TkRightBrace && gaps[right+1].Token.Range.Start>=n.End)
                        NewLineAt(right+1);
                }
                if(!layout.PreferChainBreakOnStatementTail || n.SyntaxKind is not (CallExprStat or ReturnStat or LocalStat or AssignStat or TableFieldAssign)) continue;
                var tail=n.ChildNodes().LastOrDefault(x=>x.SyntaxKind!=Comment);
                if(tail?.SyntaxKind!=CallExpr || !Editable(tail.Start,tail.End)) continue;
                int extra=n.SyntaxKind is ReturnStat or LocalStat or AssignStat ? 2 : 1;
                // Walk the receiver spine only. Never split a namespace or a call inside an argument.
                for(var call=tail;call?.SyntaxKind==CallExpr;)
                {
                    var member=call.ChildNodes().FirstOrDefault();
                    if(member?.SyntaxKind!=IndexExpr) break;
                    var receiver=member.ChildNodes().FirstOrDefault();
                    if(receiver?.FirstChild(CallArgList)==null) break;
                    var separator=member.ChildTokens().FirstOrDefault(t=>t.TokenKind is TkColon or TkDot);
                    if(separator==null || !positions.TryGetValue(separator.Start,out int i)) break;
                    NewLineAt(i,extra);
                    if(upstream && n.SyntaxKind==TableFieldAssign && n.Parent is { } enclosing &&
                        (enclosing.SyntaxKind is TableObjectExpr or TableArrayExpr) && Editable(enclosing.Start,enclosing.End))
                    {
                        if(positions.TryGetValue(n.Start,out int fieldStart)) NewLineAt(fieldStart);
                        if(enclosing.FirstToken(TkRightBrace) is { } brace && positions.TryGetValue(brace.Start,out int braceIndex)) NewLineAt(braceIndex);
                    }
                    call=receiver;
                }
            }
        }
        // Collect method boundaries from the receiver spine, not from argument subtrees.
        var methods=new Dictionary<int,int[]>();
        var continuations=new HashSet<int>();
        if(!layout.PreferChainBreakOnStatementTail)
        {
            foreach(var tail in root.DescendantsAndSelf().Where(n=>n.SyntaxKind==CallExpr && n.Parent?.SyntaxKind!=IndexExpr))
            {
                var starts=new List<int>();
                for(var call=tail;call?.SyntaxKind==CallExpr;)
                {
                    var member=call.ChildNodes().FirstOrDefault();
                    if(member?.SyntaxKind!=IndexExpr || member.FirstToken(TkColon) is not { } colon) break;
                    starts.Add(colon.Start);
                    call=member.ChildNodes().FirstOrDefault();
                }
                if(starts.Count<2) continue;
                starts.Reverse();
                methods[starts[0]]=starts.ToArray();
                continuations.UnionWith(starts);
            }
            foreach(var gap in gaps)
                if(!upstream && gap.First && continuations.Contains(gap.Token.Range.Start)) gap.Space+=unit;
        }
        // For comparison operands nested under a boolean chain, a single packed
        // break can beat the per-operand layout. Restore that indent on a second pass.
        var nestedComparisons=new HashSet<int>();
        if(layout.PreferBinaryChainOperandPerLine)
        {
            foreach(var node in root.DescendantsAndSelf().Where(n=>n.SyntaxKind==BinaryExpr && n.Parent?.SyntaxKind==BinaryExpr))
            {
                if(!node.Parent.ChildTokens().Any(t=>t.TokenKind is TkAnd or TkOr)) continue;
                foreach(var token in node.ChildTokens())
                    if(operators.Contains(token.Start) && LuaOperators.ToBinaryOperator(token.TokenKind).GetPriority().Left==3)
                        nestedComparisons.Add(token.Start);
            }
            foreach(var gap in gaps) if(gap.First && nestedComparisons.Contains(gap.Token.Range.Start)) gap.Space+=unit;
        }
        for(int a=0;a<gaps.Count;)
        {
            int b=a+1;
            while(b<gaps.Count && !gaps[b].First) b++;
            int begin=gaps[a].Begin, end=gaps[b-1].Token.Range.End;
            bool overflow = Length(a,b)>limit;
            if (selection is { } range && (begin<range.Start || end>range.End) ||
                disabled.Any(d=>d.Start<end && d.End>begin) || source.AsSpan(begin,end-begin).ContainsAny('\r','\n')) { a=b; continue; }
            if (overflow && layout.PreferBinaryChainOperandPerLine)
            {
                var chain = Enumerable.Range(a+1,b-a-1).Where(i => gaps[i].Depth == gaps[a].Depth &&
                    gaps[i].Token.Kind is TkAnd or TkOr && operators.Contains(gaps[i].Token.Range.Start)).ToArray();
                if(chain.Length>=2 && nestedComparisons.Count>0)
                {
                    int total=Length(a,b),prefix=Size(a),chosen=-1;
                    for(int i=a+1;i<b && prefix<=limit;i++)
                    {
                        int indent=(gaps[i].Depth+2)*(unit=="\t" ? tabSize : unit.Length);
                        if(i>chain[0] && gaps[i].Depth==gaps[a].Depth && nestedComparisons.Contains(gaps[i].Token.Range.Start) &&
                            total-prefix-gaps[i].Space.Length+indent<=limit) chosen=i;
                        prefix+=Size(i);
                    }
                    if(chosen>0) { Break(chosen,2); continue; }
                }
                if(chain.Length>=2 && chain.Any(i=>gaps[i].Token.Kind==TkOr) && chain.Any(i=>gaps[i].Token.Kind==TkAnd))
                {
                    foreach(var op in chain.Where(i=>gaps[i].Token.Kind==TkOr)) Break(op,1);
                    continue;
                }
                if (chain.Length >= 2 && chain.All(i => gaps[i].Token.Kind == gaps[chain[0]].Token.Kind))
                {
                    foreach (var op in chain) Break(op,1);
                    continue;
                }
            }
            if(overflow && methods.Count>0)
            {
                for(int i=a+1;i<b;i++)
                {
                    if(gaps[i].Depth!=gaps[a].Depth || !methods.TryGetValue(gaps[i].Token.Range.Start,out var starts)) continue;
                    var parts=new List<int>();
                    for(int j=i;j<b && parts.Count<starts.Length;j++)
                        if(gaps[j].Token.Range.Start==starts[parts.Count]) parts.Add(j);
                    if(parts.Count!=starts.Length) continue;
                    int indent=(gaps[i].Depth+1)*(unit=="\t" ? tabSize : unit.Length);
                    int used=0;
                    for(int j=0;j<parts.Count;j++)
                    {
                        int size=Length(parts[j],j+1<parts.Count ? parts[j+1] : b);
                        if(j==0 || used+size>limit) { Break(parts[j],1); used=indent; }
                        used+=size;
                    }
                    b=i;
                    break;
                }
            }
            bool split=false;
            for(int i=a;i<b;i++)
            {
                if (!groups.TryGetValue(gaps[i].Token.Range.Start,out var group)) continue;
                int close=i+1;
                while(close<b && gaps[close].Token.Range.Start<group.End) close++;
                if(close>=b || close==i+1 || gaps[close].Token.Range.Start!=group.End) continue;
                if(group.Mode == Expansion.Never || group.Mode == Expansion.Auto && (!overflow || Length(a,close+1)<=limit && close+1<b)) continue;
                bool legacy=legacyBooleanTails.TryGetValue(gaps[i].Token.Range.Start,out int comparison) && comparison<b;
                Break(i+1,legacy ? 1 : 0);
                Break(close,legacy ? 1 : 0);
                if(legacy) Break(comparison,2);
                bool packArray=group.Table && (layout.RequireFieldSignal || layout.ReflowMultiline) && !layout.AlignFields &&
                    !Enumerable.Range(i+1,close-i-1).Any(k=>gaps[k].Token.Kind==TkAssign);
                int line=i+1, field=line;
                for(int j=line;j<=close;j++)
                {
                    if(j!=close && (gaps[j].Depth!=gaps[i].Depth+1 || gaps[j].Token.Kind is not (TkComma or TkSemicolon))) continue;
                    if(field>line && field<close && (group.Table && !packArray || group.Mode == Expansion.Always || Length(line,Math.Min(j+1,close))>limit))
                    {
                        Break(field);
                        line=field;
                    }
                    field=j+1;
                }
                split=true;
                break;
            }
            if(split) continue;
            if(upstream && overflow)
            {
                var ops=Enumerable.Range(a+1,b-a-1).Where(i=>gaps[i].Depth==gaps[a].Depth && operators.Contains(gaps[i].Token.Range.Start) &&
                    !attachedComparisons.Contains(gaps[i].Token.Range.Start)).ToArray();
                if(ops.Length>=2 && ops.All(i=>gaps[i].Token.Kind==gaps[ops[0]].Token.Kind))
                {
                    var parts=BalancedCuts(new[]{a}.Concat(ops).ToArray(),b,limit,tabSize,gaps,Size,1,preferPackedHead:ops.Length>=3 && gaps[a].Token.Kind!=TkIf).ToArray();
                    if(parts.Length>0) { foreach(int cut in parts) Break(cut,1); a=b; continue; }
                }
            }
            int best=-1, column=0;
            // Prefer outer, weakly binding operators; pack equal-precedence runs from the left.
            (int Depth,int Priority) rank=(int.MaxValue,int.MaxValue);
            for(int i=a;i<b;i++)
            {
                if(i>a && operators.Contains(gaps[i].Token.Range.Start) && !attachedComparisons.Contains(gaps[i].Token.Range.Start))
                {
                    var candidate=(gaps[i].Depth,LuaOperators.ToBinaryOperator(gaps[i].Token.Kind).GetPriority().Left);
                    if(candidate.CompareTo(rank)<=0) { rank=candidate; best=i; }
                }
                column+=Size(i);
                if(column>limit && best>a) { Break(best,1); b=best; break; }
            }
            a=b;
        }
    }
}
