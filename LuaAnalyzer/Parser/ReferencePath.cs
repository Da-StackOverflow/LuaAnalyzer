using System.Globalization;
namespace LuaAnalyzer.Parser;

public enum ReferencePartKind { Name, Number, Type }
public readonly record struct ReferencePart(ReferencePartKind Kind,string Value,SourceRange Range);
public static class ReferencePath
{
    public static IReadOnlyList<ReferencePart> Parse(string text,SourceRange range,int cursor)
    {
        if(range.Start<0 || range.End>text.Length || cursor<range.Start || cursor>range.End) return null;
        var parts=new List<ReferencePart>();int i=range.Start;
        while(i<range.End)
        {
            int start=i;
            if(i>range.Start && text[i]=='[' && text[i-1]=='.')
            {
                start=++i;int depth=1,quotedEnd=-1;char quote='\0';
                for(;i<range.End;i++)
                {
                    char c=text[i];
                    if(quote!='\0')
                    {
                        if(c=='\\') i++;
                        else if(c==quote){quote='\0';quotedEnd=i+1;}
                        continue;
                    }
                    if(c is '\'' or '"') quote=c;
                    else if(c is '(' or '<' or '{' or '[') depth++;
                    else if(c is ')' or '>' or '}' or ']') {if(--depth==0) break;}
                }
                if(i>=range.End || text[i]!=']' || i+1<range.End && text[i+1]!='.') return null;
                int end=i;var kind=ReferencePartKind.Type;
                if(quotedEnd==i && text[start] is '\'' or '"' && text[start..i].IndexOf(text[start],1)==i-start-1)
                {kind=ReferencePartKind.Name;start++;end--;}
                else if(i>start && text[start..i].TrimStart('-').All(char.IsAsciiDigit))
                    kind=long.TryParse(text.AsSpan(start,i-start),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _)?ReferencePartKind.Number:ReferencePartKind.Name;
                parts.Add(new(kind,text[start..end],SourceRange.FromStartEnd(start,end)));
                if(i>=cursor) break;
                i+=2;
            }
            else
            {
                while(i<range.End && (char.IsAsciiLetterOrDigit(text[i]) || text[i] is '-' or '_')) i++;
                if(i<range.End && text[i]!='.' && i<cursor) return null;
                if(i>start || i<range.End && text[i]=='.') parts.Add(new(ReferencePartKind.Name,text[start..i],SourceRange.FromStartEnd(start,i)));
                if(i>=cursor || i==range.End) break;
                i++;
            }
        }
        return parts;
    }
}
