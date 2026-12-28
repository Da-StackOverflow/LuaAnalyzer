using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Serialization;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Analysis;

internal static class StandardLocales
{
    static string Guard(string text)
    {
        ulong hash=0xcbf29ce484222325;
        foreach(byte b in Encoding.UTF8.GetBytes(text)) hash=unchecked((hash^b)*0x100000001b3UL);
        return hash.ToString("x16");
    }
    public static void Export(string source,string dest,string locales,TextWriter log)
    {
        if(Directory.Exists(dest) || File.Exists(dest)) throw new IOException("Expected a new output directory");
        if(locales!=null && !Directory.Exists(locales)) throw new DirectoryNotFoundException(locales);
        var yaml=new SerializerBuilder().Build();
        var read=new DeserializerBuilder().WithDuplicateKeyChecking().Build();
        var options=new EnumerationOptions { RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false };
        var files=Directory.GetFiles(source,"*.lua",options).Order(StringComparer.Ordinal).ToArray();
        if(files.Length==0) throw new IOException("No Lua sources");
        var outputs=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var file in files)
        {
            string relative=Path.GetRelativePath(source,file).Replace('\\','/');
            string module=relative[..^4];
            if(module.Split('/').Any(p=>p is "" or "." or "..")) throw new IOException("Invalid module path");
            string old=locales==null ? null : Path.Combine(locales,module,"zh_CN.yaml");
            var translations=File.Exists(old) ? read.Deserialize<Dictionary<string,string>>(File.ReadAllText(old)) ?? new() : new Dictionary<string,string>();
            var english=new SortedDictionary<string,string>(StringComparer.Ordinal);
            var missing=new SortedDictionary<string,string>(StringComparer.Ordinal);
            string text=File.ReadAllText(file).ReplaceLineEndings("\n");
            var lines=text.Split('\n');
            var comments=new LuaLexer(text,ParserConfig.Default.LexerConfig).Tokenize().Where(t=>t.Kind==LuaTokenKind.TkShortComment).Select(t=>t.Range.Start).ToHashSet();
            var mapping=new Dictionary<string,string>();
            var blocks=new List<object>();
            int offset=0;
            for(int i=0;i<lines.Length;)
            {
                int begin=i;
                while(i<lines.Length && lines[i].StartsWith("---",StringComparison.Ordinal) && comments.Contains(offset)) offset+=lines[i++].Length+1;
                if(i==begin){offset+=lines[i++].Length+1; continue;}
                var anchor=i<lines.Length ? lines[i].Trim() : "";
                var declaration=Regex.Match(anchor,@"^(?:local\s+)?(?:function\s+([\w.:]+)\s*\(|([\w.]+)\s*=)");
                var tag=Regex.Match(string.Join('\n',lines[begin..i]),@"(?m)^---\s*@(class|alias|enum)\s+([\w.]+)");
                string symbol=declaration.Groups[1].Success ? declaration.Groups[1].Value : declaration.Groups[2].Value;
                if(tag.Success)
                {
                    if(symbol!="" && tag.Groups[1].Value=="class" && declaration.Groups[2].Success) mapping[symbol]=tag.Groups[2].Value;
                    symbol=tag.Groups[2].Value;
                }
                if(symbol=="" || !declaration.Success && !tag.Success) continue;
                symbol=symbol.Replace(':','.');
                var first=symbol.Split('.')[0];
                if(mapping.TryGetValue(first,out var mapped)) symbol=mapped+symbol[first.Length..];
                var entries=new List<object>();
                void Add(string suffix,string id,int start,int col,int last,string value)
                {
                    if(string.IsNullOrWhiteSpace(value)) return;
                    var key=symbol+suffix;
                    if(english.TryGetValue(key,out var prior) && prior!=value) {log.WriteLine("Conflicting key: "+key);return;}
                    english[key]=value;
                    if(!translations.TryGetValue(key,out var translated) || string.IsNullOrWhiteSpace(translated)) missing[key]=value;
                    var slice=string.Join('\n',lines[start..(last+1)])[col..];
                    entries.Add(new object[]{key,id,id=="d" ? "doc" : "tail",new[]{start,Encoding.UTF8.GetByteCount(lines[start][..col]),last,Encoding.UTF8.GetByteCount(lines[last])},Guard(slice)});
                }
                int j=begin;
                while(j<i && !lines[j][3..].TrimStart().StartsWith('@') && !lines[j][3..].TrimStart().StartsWith('|')) j++;
                var desc=string.Join('\n',lines[begin..j].Select(l=>l[3..].TrimStart())).Trim();
                if(j>begin) Add("","d",begin,0,j-1,desc);
                int ret=0;
                string context="";
                for(;j<i;j++)
                {
                    var line=lines[j];
                    var match=Regex.Match(line,"^---\\s*(?:@(param|field|return|alias)\\b\\s*([\\w.]+)?|\\|\\s*['\"]?([^'\"\\s#]+))");
                    if(!match.Success) continue;
                    var kind=match.Groups[1].Value;
                    var name=match.Groups[2].Value;
                    if(kind!="") context=kind;
                    if(kind=="return") ret++;
                    int sep=line.IndexOf('#',match.Length);
                    if(sep<0) continue;
                    int col=sep+1;
                    while(col<line.Length && char.IsWhiteSpace(line[col])) col++;
                    var value=line[col..];
                    if(kind=="param") Add(".param."+name,"p:"+name,j,col,j,value);
                    else if(kind=="field") Add(".field."+name,"f:"+name,j,col,j,value);
                    else if(kind=="return") Add(".return."+ret,"r:"+ret,j,col,j,value);
                    else if(match.Groups[3].Success)
                    {
                        string item=match.Groups[3].Value;
                        if(context=="return") Add($".return.{ret}.{item}",$"ri:{ret}:{item}",j,col,j,value);
                        else Add(".item."+item,"i:"+item,j,col,j,value);
                    }
                }
                if(entries.Count>0) blocks.Add(new {a=anchor,g=desc.Split('\n')[0],r=new[]{begin,0,i-1,Encoding.UTF8.GetByteCount(lines[i-1])},e=entries});
            }
            void Emit(string name,object data)=>outputs.Add(Path.Combine(dest,module,name+".yaml"),yaml.Serialize(data));
            Emit("meta",new {v=2,f=relative,b=blocks}); Emit("en",english); Emit("zh_CN",translations); Emit("missing",missing);
            log.WriteLine($"{relative}: {english.Count} keys, {missing.Count} missing");
        }
        foreach(var (file,content) in outputs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            using var writer=new StreamWriter(new FileStream(file,FileMode.CreateNew));
            writer.Write(content);
        }
    }
}
