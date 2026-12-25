using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaTokenKind;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public static partial class LuaFormatter
{
    private sealed class LayoutGap(int begin,LuaTokenData token,int depth,string space,bool first)
    {
        internal readonly int Begin=begin, Depth=depth;
        internal readonly LuaTokenData Token=token;
        internal string Space=space;
        internal bool First=first;
    }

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
                if (chain.Length >= 2 && chain.All(i => gaps[i].Token.Kind == gaps[chain[0]].Token.Kind))
                {
                    foreach (var op in chain) Break(op,1);
                    continue;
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
                Break(i+1);
                Break(close);
                int line=i+1, field=line;
                for(int j=line;j<=close;j++)
                {
                    if(j!=close && (gaps[j].Depth!=gaps[i].Depth+1 || gaps[j].Token.Kind is not (TkComma or TkSemicolon))) continue;
                    if(field>line && field<close && (group.Table || group.Mode == Expansion.Always || Length(line,Math.Min(j+1,close))>limit))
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
            int last=-1, column=0;
            for(int i=a;i<b;i++)
            {
                if(i>a && operators.Contains(gaps[i].Token.Range.Start)) last=i;
                column+=Size(i);
                if(column>limit && last>a) { Break(last,1); b=last; break; }
            }
            a=b;
        }
    }
}
