using YamlDotNet.Serialization;
using YamlDotNet.RepresentationModel;
namespace LuaAnalyzer.Analysis;

internal static class UpstreamData
{
    static readonly System.Reflection.Assembly Source=typeof(UpstreamData).Assembly;
    static readonly Dictionary<string,string> Names=Source.GetManifestResourceNames().ToDictionary(n=>n.Replace('\\','/'));
    internal static void ExportStatic(string root)
    {
        const string prefix="Upstream/template/static/";
        foreach(var (path,name) in Names.Where(p=>p.Key.StartsWith(prefix,StringComparison.Ordinal)))
        {
            var file=Path.Combine(root,"static",path[prefix.Length..]);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            using var input=Source.GetManifestResourceStream(name);
            using var output=File.Open(file,FileMode.CreateNew);
            input.CopyTo(output);
        }
    }
    internal static string Read(string path)
    {
        if(!Names.TryGetValue("Upstream/"+path,out var name)) throw new IOException("Missing embedded data: "+path);
        using var reader=new StreamReader(Source.GetManifestResourceStream(name));return reader.ReadToEnd();
    }
}

public sealed class StandardDocumentation
{
    readonly Dictionary<string,string> en=new(StringComparer.Ordinal),zh=new(StringComparer.Ordinal);
    static readonly Lazy<StandardDocumentation> Default=new(()=>new());
    public static StandardDocumentation Builtin=>Default.Value;
    public StandardDocumentation(string directory=null)
    {
        var yaml=new DeserializerBuilder().Build();
        foreach(var module in "bit bit32 builtin coroutine debug ffi global io jit math os package string table utf8 jit/profile jit/util string/buffer table/new table/clear".Split(' '))
        {
            string Read(string name)
            {
                string key=$"std_i18n/{module}/{name}.yaml";
                if(directory!=null && File.Exists(Path.Combine(directory,key))) return File.ReadAllText(Path.Combine(directory,key));
                return UpstreamData.Read(key);
            }
            var translations=yaml.Deserialize<Dictionary<string,string>>(Read("zh_CN")) ?? new();
            var lines=UpstreamData.Read("std/"+module+".lua").ReplaceLineEndings("\n").Split('\n');
            var stream=new YamlStream();stream.Load(new StringReader(Read("meta")));
            if(stream.Documents.Count==0 || stream.Documents[0].RootNode is not YamlMappingNode root || !root.Children.TryGetValue("b",out var blocks) || blocks is not YamlSequenceNode list) continue;
            foreach(var node in list.Children.OfType<YamlMappingNode>())
            {
                if(!node.Children.TryGetValue("e",out var entries) || entries is not YamlSequenceNode seq) continue;
                foreach(var tuple in seq.Children.OfType<YamlSequenceNode>())
                {
                    if(tuple.Children.Count<3) continue;
                    if(tuple[2].ToString()=="tail")
                    {
                        var id=tuple[0].ToString();
                        var shortId=id.Replace(module+"lib.",module+".",StringComparison.Ordinal);
                        if(translations.TryGetValue(id,out var translated) && !string.IsNullOrWhiteSpace(translated)) zh[id]=zh[shortId]=translated.Trim();
                        if(tuple[3] is YamlSequenceNode {Children.Count:4} span && int.TryParse(span[0].ToString(),out int row) && (uint)row<lines.Length && int.TryParse(span[1].ToString(),out int col) && int.TryParse(span[3].ToString(),out int stop))
                        {
                            var bytes=System.Text.Encoding.UTF8.GetBytes(lines[row]);
                            if(col>=0 && stop>=col && stop<=bytes.Length) en[id]=en[shortId]=System.Text.Encoding.UTF8.GetString(bytes,col,stop-col).Trim();
                        }
                        continue;
                    }
                    if(tuple[2].ToString()!="doc") continue;
                    var key=tuple[0].ToString();var alias=key.Replace(module+"lib.",module+".",StringComparison.Ordinal);
                    if(node.Children.TryGetValue("g",out var desc) && desc is YamlScalarNode {Value:{Length:>0} value}) en[key]=en[alias]=value.Trim();
                    if(tuple.Children.Count>3 && tuple[3] is YamlSequenceNode {Children.Count:4} range && int.TryParse(range[0].ToString(),out var begin) && int.TryParse(range[2].ToString(),out var end) && begin>=0 && end<=lines.Length && begin<end)
                    {
                        var body=string.Join('\n',lines[begin..end].Where(l=>l.StartsWith("---")).Select(l=>l[3..].TrimStart()).Where(l=>!l.StartsWith('@'))).Trim();
                        if(body.Length>0) en[key]=en[alias]=body;
                    }
                    if(translations.TryGetValue(key,out var text) && !string.IsNullOrWhiteSpace(text)) zh[key]=zh[alias]=text.Trim();
                }
            }
        }
    }
    public string Lookup(string key,string locale=null)=>locale?.StartsWith("zh",StringComparison.OrdinalIgnoreCase)==true && zh.TryGetValue(key,out var text)?text:en.GetValueOrDefault(key);
    internal string ForSignature(LuaType type,string name,string locale,LuaAnalyzer.Parser.LuaLanguageLevel version)
    {
        if(type is not FunctionType || string.IsNullOrEmpty(name)) return null;
        var field=name.Split('.',':').Last();
        if(ReferenceEquals(type,StdLib.FindGlobal(field,version))) return Lookup(field,locale);
        foreach(var (library,members) in StdLib.Libraries)
            if(members.TryGetValue(field,out var member) && ReferenceEquals(type,member)) return Lookup(library+"."+field,locale);
        return null;
    }
}
