using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaTokenKind;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public static partial class LuaFormatter
{
    public sealed record CommentOptions(bool? Align=null,bool? Statements=null,bool? Tables=null,
        bool? Calls=null,bool? Parameters=null,bool? Across=null,bool? SameKind=null,
        bool? Space=null,bool? DescriptionSpace=null,int Column=0);

    public static string RenderComment(string raw,string prefix)
    {
        if(!raw.StartsWith("--",StringComparison.Ordinal) || raw.StartsWith("--[",StringComparison.Ordinal))return raw;
        int n=raw.StartsWith("---",StringComparison.Ordinal)?3:2;
        if(n==3 && raw.Length>3 && raw[3]=='@' && prefix.EndsWith('@'))n++;
        return prefix+raw[n..].TrimStart(' ','\t');
    }

    private static IReadOnlyList<Change> CommentEdits(string source,ParserConfig config,int width,bool spaces,
        SourceRange? selection,int limit,Layout layout)
    {
        var c=layout.Comments;
        var basic=Edits(source,config,width,spaces,selection,limit,layout with {Comments=new(),AcrossComments=c.Across==true});
        var text=Apply(source,basic);
        var tree=LuaParser.Parse(text,config);
        var owners=tree.Root.DescendantsAndSelf().Where(n=>n.SyntaxKind is Block or TableArrayExpr or TableObjectExpr or TableEmptyExpr or CallArgList or ParamList).ToArray();
        LuaTokenData[] Lex(string s)=>new LuaLexer(s,config.LexerConfig).Tokenize().Where(t=>t.Kind is not (TkWhitespace or TkEndOfLine or TkEof)).ToArray();
        var originals=Lex(source).Where(t=>t.Kind==TkShortComment).ToArray();
        var tokens=Lex(text);
        if(tokens.Count(t=>t.Kind==TkShortComment)!=originals.Length) return basic;
        var edits=new List<Change>();
        var replacements=new Dictionary<int,string>();
        var group=new List<(int start,int column,int length,bool signal)>();
        int tab=Math.Clamp(width,1,32);
        int Columns(ReadOnlySpan<char> span)
        {
            int col=0;
            foreach(var rune in span.EnumerateRunes()) col+=rune.Value=='\t' ? tab-col%tab : 1;
            return col;
        }
        int line=-1,ordinal=0,cursor=0,currentLine=0;
        (int Start,LuaSyntaxKind Owner,LuaSyntaxKind Kind) previous=default;
        void Flush()
        {
            if(group.Count==0) return;
            bool signal=previous.Owner is not (CallArgList or ParamList) || group.Any(r=>r.signal);
            int column=signal && group.Count>1 ? group.Max(r=>r.column) : 0;
            column=Math.Max(c.Column,column);
            if(limit<=0 || group.All(r=>r.length+Math.Max(0,column-r.column)<=limit))
                foreach(var row in group.Where(r=>r.column<column)) edits.Add(new(new SourceRange(row.start,0),new string(' ',column-row.column)));
            group.Clear();
        }
        var (disabled,_)=FormattingDisabledRanges(text,tokens);
        foreach(var token in tokens)
        {
            if(token.Kind!=TkShortComment) continue;
            int start=token.Range.Start,end=token.Range.End;
            var original=originals[ordinal++].Range;
            var raw=text[start..end];
            if(!raw.StartsWith("--",StringComparison.Ordinal)) {Flush();continue;}
            var body=raw[2..].TrimStart();
            if(body.StartsWith("fmt:",StringComparison.Ordinal))
            {
                Flush(); continue;
            }
            if(disabled.Any(r=>start<r.End && end>r.Start) || selection is { } range && (original.Start<range.Start || original.End>range.End)) {Flush();continue;}
            int begin=text.LastIndexOfAny(['\r','\n'],start)+1;
            int number=LineNumber(begin);
            if(number!=line+1) Flush();
            line=number;
            bool doc=raw.StartsWith("---",StringComparison.Ordinal);
            int count=doc ? 3 : 2;
            var content=raw[count..].TrimStart(' ','\t');
            string formatted=raw;
            if((doc ? c.DescriptionSpace : c.Space) is bool space && content.Length>0 && content[0] is not ('-' or '@' or '|' or '[') && !content.StartsWith("fmt:",StringComparison.Ordinal))
                formatted=space && raw.Length>count && raw[count] is ' ' or '\t' ? raw : RenderComment(raw,raw[..count]+(space ? " " : ""));
            if(!doc && text.AsSpan(begin,start-begin).Trim().IsEmpty &&
                owners.LastOrDefault(n=>n.Start<=start && start<n.End)?.SyntaxKind is TableObjectExpr or TableArrayExpr or TableEmptyExpr) formatted=raw;
            if(formatted!=raw)
            {
                replacements[start]=formatted;
                edits.Add(new(token.Range,formatted));
            }
            var prefix=text.AsSpan(begin,start-begin);
            if(prefix.Trim().IsEmpty) { if(c.Across!=true) Flush(); continue; }
            int last=begin+prefix.TrimEnd().Length-1;
            if(text[last] is '{' or '(' or '[') { Flush(); continue; }
            var owner=owners.LastOrDefault(n=>n.Start<=last && last<n.End);
            var kind=owner?.SyntaxKind ?? Block;
            bool enabled=kind switch { TableArrayExpr or TableObjectExpr=>c.Tables!=false, CallArgList=>c.Calls!=false,ParamList=>c.Parameters!=false,_=>c.Statements==true };
            if(c.Align==false || !enabled) {Flush(); continue;}
            var stat=c.SameKind==true ? owner?.ChildNodes().FirstOrDefault(n=>n.Start<=last && last<n.End)?.SyntaxKind ?? kind : kind;
            var key=(owner?.Start ?? 0,kind,stat);
            if(key!=previous) Flush();
            previous=key;
            int col=Columns(prefix);
            int pos=original.Start;
            while(pos>0 && source[pos-1] is ' ' or '\t') pos--;
            group.Add((start,col,col+Columns(formatted),original.Start-pos>1 || source.AsSpan(pos,original.Start-pos).Contains('\t')));
        }
        Flush();
        if(edits.Count==0) return basic;
        var result=Apply(text,edits.OrderBy(e=>e.Range.Start).ThenBy(e=>e.Range.Length).ToArray());
        var expected=tokens.Select(t=>(t.Kind,replacements.GetValueOrDefault(t.Range.Start) ?? text[t.Range.Start..t.Range.End]));
        if(!expected.SequenceEqual(Lex(result).Select(t=>(t.Kind,result[t.Range.Start..t.Range.End])))) return basic;
        if(source==result) return [];
        if(selection is { } selected)
        {
            if(selected.Start<0 || selected.End>source.Length) return basic;
            return [new(selected,result[selected.Start..(result.Length-(source.Length-selected.End))])];
        }
        return [new(new SourceRange(0,source.Length),result)];

        int LineNumber(int position)
        {
            while(cursor<position)
            {
                char ch=text[cursor++];
                if(ch=='\r' || ch=='\n' && (cursor<2 || text[cursor-2]!='\r')) currentLine++;
            }
            return currentLine;
        }
    }
}
