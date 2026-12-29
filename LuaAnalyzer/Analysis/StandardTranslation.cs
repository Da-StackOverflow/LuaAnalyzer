using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
namespace LuaAnalyzer.Analysis;

public static class StandardTranslation
{
    private static YamlNode Field(this YamlMappingNode node,string key)=>node.Children.TryGetValue(key,out var value)?value:null;
    public static string Module(string module,string locale)
    {
        var source=UpstreamData.Read($"std/{module}.lua");
        if(locale?.StartsWith("zh",StringComparison.OrdinalIgnoreCase)!=true) return source;
        var prefix=$"std_i18n/{module}/";
        return Apply(source,UpstreamData.Read(prefix+"meta.yaml"),new DeserializerBuilder().Build().Deserialize<Dictionary<string,string>>(UpstreamData.Read(prefix+"zh_CN.yaml")));
    }

    public static string Apply(string source,string meta,IReadOnlyDictionary<string,string> translations)
    {
        var yaml=new YamlStream();yaml.Load(new StringReader(meta));
        if(yaml.Documents.FirstOrDefault()?.RootNode is not YamlMappingNode root || root.Field("v")?.ToString()!="2" || root.Field("b") is not YamlSequenceNode blocks) return source;
        var nl=source.Contains("\r\n")?"\r\n":"\n";
        var lines=source.Split('\n');var starts=new int[lines.Length];
        for(int i=1;i<lines.Length;i++) starts[i]=starts[i-1]+lines[i-1].Length+1;
        int Offset(int row,int col)
        {
            if((uint)row>=lines.Length || col<0) return -1;
            var bytes=Encoding.UTF8.GetBytes(lines[row]);
            if(col>bytes.Length || col<bytes.Length && (bytes[col]&192)==128) return -1;
            return starts[row]+Encoding.UTF8.GetCharCount(bytes,0,col);
        }
        static string Hash(string s)
        {
            ulong h=14695981039346656037UL;
            foreach(byte b in Encoding.UTF8.GetBytes(s)) h=unchecked((h^b)*1099511628211UL);
            return h.ToString("x16");
        }
        static string Payload(string line)=>line.TrimStart().TrimStart('-').Trim();
        var edits=new List<(int Start,int End,string Value)>();
        foreach(var block in blocks.Children.OfType<YamlMappingNode>())
        {
            if(block.Field("e") is not YamlSequenceNode entries) continue;
            var anchor=block.Field("a")?.ToString();
            var guard=block.Field("g")?.ToString();
            int first=-1,last=-1;
            if(!string.IsNullOrWhiteSpace(anchor)) for(int i=0;i<lines.Length;i++)
            {
                if(lines[i].Trim()!=anchor.Trim()) continue;
                int a=i;while(a>0 && lines[a-1].TrimStart().StartsWith("--")) a--;
                if(!string.IsNullOrEmpty(guard) && !lines[a..i].Any(l=>Payload(l)==guard.Trim())) continue;
                first=a;last=i;break;
            }
            foreach(var e in entries.Children.OfType<YamlSequenceNode>())
            {
                if(e.Children.Count<5 || e[3] is not YamlSequenceNode {Children.Count:4} range || !translations.TryGetValue(e[0].ToString(),out var value) || string.IsNullOrWhiteSpace(value)) continue;
                var r=range.Children.Select(n=>int.TryParse(n.ToString(),out int x)?x:-1).ToArray();
                int a=Offset(r[0],r[1]),b=Offset(r[2],r[3]);
                bool doc=e[2].ToString()=="doc";
                var selector=e[1].ToString().Split(':',3);
                bool Matches(string slice,string hash)=>Hash(slice)==hash || Hash(slice.ReplaceLineEndings("\n"))==hash || Hash(slice.ReplaceLineEndings("\r\n"))==hash;
                if(a<0 || b<a || !Matches(source[a..b],e[4].ToString()))
                {
                    if(first<0) continue;
                    a=b=-1;int ret=0;
                    for(int j=first;j<last;j++)
                    {
                        var text=Payload(lines[j]);
                        if(text.StartsWith("@return") && (text.Length==7 || char.IsWhiteSpace(text[7]))) ret++;
                        if(doc && selector[0]=="d" && text.Length>0 && !text.StartsWith('@') && !text.StartsWith('|'))
                        {
                            a=starts[j];while(j<last && !Payload(lines[j]).StartsWith('@')) j++;
                            b=starts[j];break;
                        }
                        if(selector.Length<2) continue;
                        var name=Regex.Escape(selector[^1]);
                        bool match=selector[0] switch {
                            "ri" or "i" => (selector[0]=="i" || ret.ToString()==selector[1]) && Regex.IsMatch(text,"^\\|\\s*[`'\"]?"+name+"[`'\"]?(?:\\s|$)"),
                            "p" or "f" => Regex.IsMatch(text,"^@"+(selector[0]=="p"?"param":"field")+"\\s+"+name+"\\??(?:\\s|$)"),
                            "r" => text.StartsWith("@return") && ret.ToString()==selector[1], _=>false};
                        if(!match) continue;
                        int marker=lines[j].IndexOf('#');if(marker<0) break;
                        a=starts[j]+marker+1;b=starts[j]+lines[j].TrimEnd('\r').Length;break;
                    }
                    if(a<0) continue;
                }
                string replacement;
                if(doc)
                {
                    var indent=e.Children.Count>5?e[5].ToString():new string(source[a..b].TakeWhile(c=>c is ' ' or '\t').ToArray());
                    replacement=string.Join(nl,value.TrimEnd('\r','\n').ReplaceLineEndings("\n").Split('\n').Select(l=>indent+"---"+(l.Length==0?"":" "+l)));
                    if(b==source.Length || source[b] is not ('\n' or '\r')) replacement+=nl;
                }
                else replacement=(e.Children.Count>5?e[5].ToString():"")+string.Join(' ',value.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries));
                edits.Add((a,b,replacement));
            }
        }
        var output=new StringBuilder();int cursor=0;
        foreach(var edit in edits.OrderBy(x=>x.Start))
        {
            if(edit.Start<cursor) continue;
            output.Append(source,cursor,edit.Start-cursor).Append(edit.Value);cursor=edit.End;
        }
        return output.Append(source,cursor,source.Length-cursor).ToString();
    }
}
