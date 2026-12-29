using LuaAnalyzer.Parser;
using T=LuaAnalyzer.Analysis.SemanticTokenType;
namespace LuaAnalyzer.Analysis;

// Only tokenize example text. Never run commands or load external language runtimes.
public static class ExampleLexer
{
    private static readonly Dictionary<string,HashSet<string>> Keywords=new()
    {
        ["json"]=new(["true","false","null"]),
        ["sql"]=new("select distinct from where with recursive join left right inner outer full cross natural on using group by order having limit offset asc desc insert into values update set delete create alter drop table index database view if exists not and or is in like between as null true false case when then else end union all primary foreign key references unique default constraint check begin transaction commit rollback returning over partition cast grant truncate".Split(' '),StringComparer.OrdinalIgnoreCase),
        ["protobuf"]=new("syntax package import public weak option message enum service rpc returns stream oneof map optional required repeated reserved extensions extend to max group true false".Split(' ')),
        ["shell"]=new("if then elif else fi case esac for in do done while until function select time coproc".Split(' ')),
        ["vim"]=new("let unlet const var if elseif else endif for in endfor while endwhile function endfunction call return try catch finally endtry set setlocal autocmd augroup echo echom execute command source finish silent normal map nnoremap inoremap def enddef".Split(' '))
    };
    private static readonly HashSet<string> SqlTypes=new("int integer smallint bigint real float double decimal numeric boolean bool char varchar text blob date time datetime timestamp json binary uuid".Split(' '),StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ProtoTypes=new("double float int32 int64 uint32 uint64 sint32 sint64 fixed32 fixed64 sfixed32 sfixed64 bool string bytes".Split(' '));
    private static readonly HashSet<string> Builtins=new("echo printf read cd pwd export unset local declare source eval exit test true false cat grep sed awk ls rm cp mv mkdir curl git make python node npm".Split(' '));
    private static readonly HashSet<string> SqlFunctions=new("count sum avg min max first last upper lower trim ltrim rtrim substring replace concat length len charindex patindex round ceiling floor abs power sqrt rand getdate now current_date current_time current_timestamp dateadd datediff datepart month day cast convert isnull coalesce nullif".Split(' '),StringComparer.OrdinalIgnoreCase);
    private static bool Word(char c)=>char.IsLetterOrDigit(c)||c=='_';

    private static int DollarQuote(string s,int start)
    {
        int i=start+1;
        if(i>=s.Length || char.IsDigit(s[i])) return -1;
        while(i<s.Length && Word(s[i])) i++;
        if(i==s.Length || s[i]!='$') return -1;
        string tag=s[start..++i];
        int close=s.IndexOf(tag,i,StringComparison.Ordinal);
        return close<0?s.Length:close+tag.Length;
    }

    private static int HereDelimiter(string s,int start,Queue<(string Name,bool Strip)> pending)
    {
        int i=start+2;
        if(i>=s.Length || s[i]=='<') return -1;
        bool strip=s[i]=='-';
        if(strip) i++;
        while(i<s.Length && s[i] is ' ' or '\t') i++;
        if(i==s.Length) return -1;
        char quote=s[i] is '\'' or '"' ? s[i++] : '\0';
        if(quote==0 && i<s.Length && s[i]=='\\') i++;
        int begin=i;
        while(i<s.Length && s[i]!='\n' && (quote==0 ? Word(s[i]) || s[i]=='-' : s[i]!=quote)) i++;
        if(i==begin || quote!=0 && (i==s.Length || s[i]!=quote)) return -1;
        pending.Enqueue((s[begin..i],strip));
        return quote==0 ? i : i+1;
    }

    public static IEnumerable<(SourceRange Range,string Kind)> SqlTokens(string text)
    {
        int end=0;
        foreach(var (range,type) in Scan(text,"sql",default))
        {
            for(int i=end;i<range.Start;i++)if(text[i]=='\n')yield return (new(i,1),"EndOfLine");
            end=range.End;
            string word=text[range.Start..end];
            yield return (range,type switch {
                T.Keyword=>"Keyword",T.Function=>"Function",T.Class=>"DataType",
                T.Variable=>word[0] is ':' or '@' or '$' or '?'?"Parameter":"Identifier",
                T.Number=>word.StartsWith("0x",StringComparison.OrdinalIgnoreCase)?"HexNumber":word.IndexOfAny(['.','e','E'])>=0?"Float":"Integer",
                T.Comment=>word.StartsWith("--")?"LineComment":"BlockComment",
                T.String=>word[0] switch {'\''=>"SingleQuotedString",'"'=>"DoubleQuotedString",'`'=>"BacktickString",_=>"DollarQuotedString"},
                _=>word switch {"("=>"LeftParen",")"=>"RightParen","["=>"LeftBracket","]"=>"RightBracket",","=>"Comma","."=>"Dot",";"=>"Semicolon",_=>"Operator"}});
        }
        for(int i=end;i<text.Length;i++)if(text[i]=='\n')yield return (new(i,1),"EndOfLine");
    }

    public static IEnumerable<(SourceRange Range,T Type)> Scan(string s,string lang,CancellationToken cancellation=default)
    {
        bool sql=lang=="sql", proto=lang=="protobuf", shell=lang=="shell", vim=lang=="vim", json=lang=="json";
        bool first=true;
        var pending=new Queue<(string Name,bool Strip)>();
        for(int i=0;i<s.Length;)
        {
            cancellation.ThrowIfCancellationRequested();
            int start=i;
            char c=s[i++], next=i<s.Length?s[i]:'\0';
            if(char.IsWhiteSpace(c))
            {
                if(c!='\n') continue;
                first=true;
                while(i<s.Length && pending.TryPeek(out var here))
                {
                    cancellation.ThrowIfCancellationRequested();
                    int end=s.IndexOf('\n',i);
                    if(end<0) end=s.Length;
                    int from=i;
                    if(here.Strip) while(from<end && s[from]=='\t') from++;
                    if(end-from==here.Name.Length && string.CompareOrdinal(s,from,here.Name,0,end-from)==0) pending.Dequeue();
                    if(end>i) yield return (SourceRange.FromStartEnd(i,end),T.String);
                    i=end+1;
                }
                continue;
            }
            T type;
            if(shell && c=='<' && next=='<' && HereDelimiter(s,start,pending) is int delimiter && delimiter>0)
            {
                i=delimiter;
                type=T.String;
            }
            else if(sql && c=='$' && DollarQuote(s,start) is int closeQuote && closeQuote>0)
            {
                i=closeQuote;
                type=T.String;
            }
            else if(sql && c==':' && next==':') { i++; type=T.Operator; }
            else if(vim && c is '=' or '!' && next=='~')
            {
                i++;
                if(i<s.Length && s[i] is '#' or '?') i++;
                type=T.Operator;
            }
            else if(vim && c is '$' or '&' && Word(next))
            {
                if(c=='&' && next is 'l' or 'g' && i+1<s.Length && s[i+1]==':') i+=2;
                while(i<s.Length && Word(s[i])) i++;
                type=T.Variable;
            }
            else if(sql && c=='-' && next=='-' || proto && c=='/' && next=='/' || shell && c=='#' && (first || char.IsWhiteSpace(s[start-1])) || vim && first && c=='"')
            {
                while(i<s.Length && s[i]!='\n') i++;
                type=T.Comment;
            }
            else if((sql||proto) && c=='/' && next=='*')
            {
                int close=s.IndexOf("*/",i+1,StringComparison.Ordinal);
                i=close<0?s.Length:close+2;
                type=T.Comment;
            }
            else if(c=='"' || !json && c=='\'' || (sql||shell) && c=='`')
            {
                while(i<s.Length)
                {
                    char ch=s[i++];
                    if(ch=='\\' && i<s.Length && !(c=='\'' && (shell||vim))) { i++; continue; }
                    if(ch=='\n' && (json||vim||proto)) { i--; break; }
                    if(ch!=c) continue;
                    if((sql||vim) && i<s.Length && s[i]==c) { i++; continue; }
                    break;
                }
                type=T.String;
            }
            else if(char.IsAsciiDigit(c) || (json||proto) && c=='-' && char.IsAsciiDigit(next))
            {
                if(proto && c=='-' && next=='0' && i+1<s.Length && s[i+1] is 'x' or 'X') i++;
                if(!json && s[i-1]=='0' && i<s.Length && s[i] is 'x' or 'X')
                {
                    i++;
                    while(i<s.Length && char.IsAsciiHexDigit(s[i])) i++;
                }
                else
                {
                    while(i<s.Length && char.IsAsciiDigit(s[i])) i++;
                    if(i<s.Length && s[i]=='.') { i++; while(i<s.Length && char.IsAsciiDigit(s[i])) i++; }
                    if(i<s.Length && s[i] is 'e' or 'E')
                    {
                        int j=i+1;
                        if(j<s.Length && s[j] is '+' or '-') j++;
                        if(j<s.Length && char.IsAsciiDigit(s[j])) { i=j; while(i<s.Length && char.IsAsciiDigit(s[i])) i++; }
                    }
                }
                type=T.Number;
            }
            else if(shell && c=='$' || sql && c is ':' or '@' or '$' or '?')
            {
                if(shell && next=='{')
                {
                    i++;
                    int depth=1;
                    while(i<s.Length && s[i]!='\n' && depth>0)
                    {
                        char current=s[i++];
                        if(current=='\\' && i<s.Length && s[i]!='\n') i++;
                        else if(current=='{') depth++;
                        else if(current=='}') depth--;
                    }
                }
                else if(shell && "?@#$!*-".Contains(next)) i++;
                else while(i<s.Length && Word(s[i])) i++;
                type=T.Variable;
            }
            else if(Word(c))
            {
                if(vim && next==':' && "gbwtslav".Contains(c)) i++;
                while(i<s.Length && (Word(s[i]) || vim && s[i]=='#')) i++;
                var word=s[start..i];
                int look=i;
                while(look<s.Length && s[look] is ' ' or '\t') look++;
                if(sql && SqlFunctions.Contains(word)) type=T.Function;
                else if(Keywords[lang].Contains(word)) type=T.Keyword;
                else if(json) continue;
                else if(sql && SqlTypes.Contains(word) || proto && ProtoTypes.Contains(word)) type=T.Class;
                else if(shell && (Builtins.Contains(word) || first && next!='=' && (i==s.Length || s[i]!='=')) || !proto && look<s.Length && s[look]=='(') type=T.Function;
                else type=T.Variable;
            }
            else
            {
                if(json && !"{}[]:,".Contains(c)) continue;
                if(!json && i<s.Length && s[start..(i+1)] is "&&" or "||" or "==" or "!=" or "<=" or ">=" or "<>" or ">>" or "<<") i++;
                type=T.Operator;
            }
            first=shell && c is ';' or '|' or '&';
            yield return (new SourceRange(start,i-start),type);
        }
    }
}
