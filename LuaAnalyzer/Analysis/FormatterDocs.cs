using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaTokenKind;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public static partial class LuaFormatter
{
    public sealed record DocOptions(bool Align=true,bool Declarations=true,bool References=true,
        bool Aliases=true,bool Spaced=false,bool Compact=false);
    private sealed record DocRow(int Group,string Tag,int Start,int End,string Prefix,string Name,string Body,string Note);

    private static IReadOnlyList<Change> DocEdits(string source,ParserConfig config,int width,bool spaces,SourceRange? selection,int limit,Layout layout)
    {
        var basic=Edits(source,config,width,spaces,selection,limit,layout with {SkipDocs=true});
        var text=Apply(source,basic);
        var settings=layout.Docs;
        var tree=LuaParser.Parse(text,config);
        var nodes=tree.Root.DescendantsAndSelf().ToArray();
        var tags=nodes.Where(n=>n.SyntaxKind is DocTagParam or DocTagField or DocTagReturn or DocTagReturnOverload or DocTagClass or DocTagAlias or DocTagType or DocTagGeneric or DocTagOverload or DocTagInterface or DocTagEnum).DistinctBy(n=>n.Start).ToDictionary(n=>n.Start);
        var pipes=nodes.Where(n=>n.SyntaxKind==TypeBinary).SelectMany(n=>n.ChildTokens()).Where(t=>t.Text=="|").Select(t=>t.Start).ToHashSet();
        var rows=new List<DocRow>();
        var changed=new Dictionary<int,string>();
        int group=0,prior=-1,alias=-1;
        bool alignAlias=false;
        int fence=0;
        char delimiter=default;
        var tokens=new LuaLexer(text,config.LexerConfig).Tokenize();
        var (off,_)=FormattingDisabledRanges(text,tokens);
        var original=new LuaLexer(source,config.LexerConfig).Tokenize().Where(t=>t.Kind==TkShortComment).ToArray();
        int ordinal=0;
        foreach(var token in tokens)
        {
            if(token.Kind!=TkShortComment) continue;
            if(ordinal>=original.Length) return basic;
            var span=original[ordinal++].Range;
            int a=token.Range.Start,b=token.Range.End;
            var raw=text[a..b];
            if(!raw.StartsWith("---",StringComparison.Ordinal)) continue;
            int line=text.LastIndexOfAny(['\n','\r'],a)+1;
            if(!text.AsSpan(line,a-line).Trim().IsEmpty) continue;
            if(prior<0 || text[prior..line].ReplaceLineEndings("\n")!="\n") {group++; alias=-1; fence=0;}
            prior=b;
            var body=raw[3..].TrimStart(' ','\t');
            if(body.StartsWith("```",StringComparison.Ordinal) || body.StartsWith("~~~",StringComparison.Ordinal))
            {
                int length=3;
                while(length<body.Length && body[length]==body[0]) length++;
                if(fence==0) { fence=length; delimiter=body[0]; }
                else if(delimiter==body[0] && length>=fence && body.AsSpan(length).Trim().IsEmpty) fence=0;
                continue;
            }
            if(fence!=0 || off.Any(r=>a<r.End && b>r.Start) || selection is { } range && (span.Start<range.Start || span.End>range.End)) continue;
            if(body.StartsWith('|') && alias>=0 && (!alignAlias || settings.Aliases || layout.Comments.DescriptionSpace.HasValue))
            {
                int hash=DescriptionHash(body);
                int marker=body.Length>1 && body[1] is '+' or '>' ? 2 : 1;
                string value=(hash<0 ? body[marker..] : body[marker..hash]).Trim();
                var continuation=(layout.Comments.DescriptionSpace==false ? "---" : "--- ")+body[..marker]+" ";
                if(value.Length>0) rows.Add(new(alignAlias && settings.Aliases ? alias : a,"|",a,b,continuation,"",value,hash<0 ? "" : body[hash..]));
                continue;
            }
            if(!body.StartsWith('@')) continue;
            alias=-1;
            int at=b-body.Length;
            int end=at+1;
            while(end<b && (char.IsAsciiLetterOrDigit(text[end]) || text[end]=='_')) end++;
            if(end==at+1) continue;
            string tag=text[(at+1)..end];
            string prefix=(settings.Spaced ? "--- @" : "---@")+tag;
            alignAlias=tag=="alias";
            if(alignAlias || (layout.ReflowMultiline || layout.RequireFieldSignal) && tag is "param" or "return" or "field" or "type") alias=a;
            if(prefix!=text[a..end]) changed[a]=prefix+text[end..b];
            if(!tags.TryGetValue(at+1,out var node) && !tags.TryGetValue(at,out node)) continue;
            bool reference=tag is "param" or "field" or "return" or "return_overload";
            bool align=settings.Align && (reference ? settings.References : settings.Declarations);
            int start=end;
            while(start<b && char.IsWhiteSpace(text[start])) start++;
            if(start==b) continue;
            // RecalcDetail may consume the first detail before ParseDescription marks its node.
            // Never use nested function-parameter descriptions or the next physical line.
            int split=node.ChildTokens().Concat(node.FirstChild(DocDescription)?.ChildTokens() ?? [])
                .Where(t=>t.TokenKind==TkDocDetail && t.Start>=start && t.Start<b)
                .Select(t=>t.Start).DefaultIfEmpty(b).Min();
            if(split==b && node.FirstChild(DocDescription) is { } description && description.Start>=start && description.Start<b)
                split=description.Start;
            if(split==b)
            {
                // A bare final word can stay outside the description node at EOF.
                int headEnd=node.ChildNodes().Where(n=>n.SyntaxKind!=DocDescription && n.End<=b)
                    .Select(n=>n.End).Concat(node.ChildTokens().Where(t=>t.End<=b && (t.TokenKind is TkName or TkDots || t.Text=="?")).Select(t=>t.End))
                    .DefaultIfEmpty(start).Max();
                if(headEnd>start && headEnd<b && char.IsWhiteSpace(text[headEnd])) split=headEnd;
            }
            string name="";
            if(tag is "param" or "field")
            {
                var type=node.ChildNodes().LastOrDefault(n=>n.SyntaxKind.ToString().StartsWith("Type",StringComparison.Ordinal));
                if(type==null || type.Start<=start || type.Start>=split) continue;
                int boundary=type.Start;
                // Some grouped types start at their inner node; recover the
                // opening parentheses even when the source pads their interior.
                for(int i=boundary-1;i>=start;i--)
                {
                    if(text[i] is ' ' or '\t') continue;
                    if(text[i]!='(') break;
                    boundary=i;
                }
                name=text[start..boundary].Trim();
                if(name.EndsWith('?')) name=name[..^1].TrimEnd()+"?";
                start=boundary;
            }
            string part=text[start..split].TrimEnd();
            if(part.Length==0) continue;
            if(tag!="alias" && part.Contains('|'))
            {
                for(int k=part.Length-1;k>=0;k--)
                {
                    if(part[k]!='|' || !pipes.Contains(start+k)) continue;
                    int left=k,right=k+1;
                    while(left>0 && char.IsWhiteSpace(part[left-1])) left--;
                    while(right<part.Length && char.IsWhiteSpace(part[right])) right++;
                    part=part[..left]+(settings.Compact ? "|" : " | ")+part[right..];
                }
            }
            if(tag is "type" or "generic" or "param" or "field" or "return") part=TypeSpacing(part);
            if(!align)
            {
                if(part!=text[start..split].TrimEnd()) changed[a]=prefix+text[end..start]+part+text[(start+text[start..split].TrimEnd().Length)..b];
                continue;
            }
            rows.Add(new(group,tag,a,b,prefix+" ",name,part,text[split..b].TrimStart()));
        }
        foreach(var batch in rows.GroupBy(r=>(r.Group,r.Tag)))
        {
            int names=batch.Max(r=>r.Name.Length),types=batch.Max(r=>r.Body.Length);
            foreach(var row in batch)
            {
                string head=row.Prefix+(names==0 ? "" : row.Name.PadRight(names)+" ");
                string line=head+(row.Note.Length==0 ? row.Body : row.Body.PadRight(types)+" "+row.Note);
                if(line!=text[row.Start..row.End]) changed[row.Start]=line;
            }
        }
        if(changed.Count==0) return basic;
        var edits=tokens.Where(t=>changed.ContainsKey(t.Range.Start) && t.Kind==TkShortComment).Select(t=>new Change(t.Range,changed[t.Range.Start])).ToArray();
        var result=Apply(text,edits);
        if(result==source) return [];
        var parsed=LuaParser.Parse(result,config);
        if(parsed.Errors.Count>tree.Errors.Count || !Shape(tree.Root).SequenceEqual(Shape(parsed.Root))) return basic;
        static IEnumerable<(LuaTokenKind,string)> Significant(SyntaxNode root)=>root.DescendantsAndSelf().SelectMany(n=>n.ChildTokens()).Where(t=>t.TokenKind is not (TkWhitespace or TkEndOfLine or TkDocStart or TkDocContinueOr or TkDocTriviaStart)).Select(t=>(t.TokenKind,NormalizeDetail(t.TokenKind,t.Text)));
        static string NormalizeDetail(LuaTokenKind kind,string text)
        {
            var trimmed=text.Trim();
            if(kind!=TkDocDetail) return trimmed;
            var span=trimmed.AsSpan();
            if(span.StartsWith("---")) span=span[3..].TrimStart();
            if(span.IsEmpty || span[0]!='|') return trimmed;
            int marker=span.Length>1 && span[1] is '+' or '>' ? 2 : 1;
            return span[..marker].ToString()+" "+span[marker..].TrimStart().ToString();
        }
        if(!Significant(tree.Root).SequenceEqual(Significant(parsed.Root))) return basic;
        if(basic.Count==0) return edits.Where(e=>source[e.Range.Start..e.Range.End]!=e.Text).ToArray();
        if(selection is { } selected) return [new(selected,result[selected.Start..(result.Length-source.Length+selected.End)])];
        return [new(new SourceRange(0,source.Length),result)];
    }

    private static string TypeSpacing(string value)
    {
        var output=new System.Text.StringBuilder(value.Length);
        char previous='\0';
        bool gap=false;
        for(int i=0;i<value.Length;i++)
        {
            char ch=value[i];
            if(ch is ' ' or '\t') { gap=true; continue; }
            if(ch=='#') { if(gap) output.Append(' '); output.Append(value.AsSpan(i)); break; }
            bool pad=ch is ')' or ']' or '>' or ',' or ':' or '?' or '<' || previous is '(' or '[' or '<' ? false :
                previous=='{' ? ch!='}' : previous is ',' or ':' || ch=='}' || gap;
            if(pad && output.Length>0) output.Append(' ');
            gap=false;
            output.Append(ch);
            if(ch is '\'' or '"' or '`')
            {
                while(++i<value.Length)
                {
                    output.Append(value[i]);
                    if(value[i]==ch) break;
                    if(value[i]=='\\' && i+1<value.Length) output.Append(value[++i]);
                }
            }
            previous=ch;
        }
        return output.ToString();
    }

    private static int DescriptionHash(string body)
    {
        char quote='\0';
        for(int i=1;i<body.Length;i++)
        {
            char ch=body[i];
            if(quote!='\0') { if(ch=='\\') i++; else if(ch==quote) quote='\0'; }
            else if(ch is '\'' or '"' or '`') quote=ch;
            else if(ch=='#' && char.IsWhiteSpace(body[i-1])) return i;
        }
        return -1;
    }
}
