using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LuaAnalyzer.Analysis;

internal static class MarkdownSite
{
    // Interpret the variable, branch and loop constructs used by the eight bundled templates.
    static string Render(string template,JsonObject context,bool yaml)
    {
        var parts=Regex.Split(template,@"(\{\{.*?\}\}|\{%.*?%\})",RegexOptions.Singleline,TimeSpan.FromSeconds(1));
        var output=new StringBuilder();var bindings=new Dictionary<string,JsonNode>();
        JsonNode Lookup(string path)
        {
            var keys=path.Split('.');
            var value=bindings.GetValueOrDefault(keys[0]) ?? context[keys[0]];
            foreach(var key in keys.Skip(1)) value=value?[key];
            return value;
        }
        int Block(int first,bool emit,int depth,out string stop)
        {
            if(depth>24) throw new FormatException("Template nesting too deep");
            for(int i=first;i<parts.Length;i++)
            {
                var part=parts[i];
                if((i&1)==0) { if(emit) output.Append(part);continue; }
                var code=part[2..^2].Trim().Trim('-').Trim();
                if(part.StartsWith("{{"))
                {
                    if(emit && Lookup(code) is {} value) output.Append(yaml?JsonSerializer.Serialize(value.ToString()):value.ToString());
                    continue;
                }
                if(code is "else" or "endif" or "endfor") {stop=code;return i;}
                if(code.StartsWith("if "))
                {
                    var condition=emit?Lookup(code[3..].Trim()):null;
                    bool truth=condition is JsonArray a?a.Count!=0:condition!=null && condition.ToString() is not ("" or "false");
                    i=Block(i+1,emit && truth,depth+1,out var end);
                    if(end=="else") i=Block(i+1,emit && !truth,depth+1,out end);
                    if(end!="endif") throw new FormatException("Expected endif");
                }
                else if(code.Split(' ',StringSplitOptions.RemoveEmptyEntries) is ["for",var variable,"in",var expression])
                {
                    int body=i+1;string end=null;
                    if(emit && Lookup(expression) is JsonArray {Count:>0} items)
                    {
                        bool restore=bindings.TryGetValue(variable,out var previous);
                        foreach(var item in items) { bindings[variable]=item;i=Block(body,true,depth+1,out end); }
                        if(restore) bindings[variable]=previous;else bindings.Remove(variable);
                    }
                    else i=Block(body,false,depth+1,out end);
                    if(end!="endfor") throw new FormatException("Expected endfor");
                }
                else throw new FormatException("Unsupported template directive: "+code);
                if(output.Length>16000000) throw new FormatException("Template result exceeds limit");
            }
            stop=null;return parts.Length;
        }
        Block(0,true,0,out var trailing);
        if(trailing!=null) throw new FormatException("Unexpected "+trailing);
        return output.ToString();
    }

    static JsonObject Project(JsonNode item)
    {
        var result=new JsonObject();
        foreach(var key in new[]{"name","description","namespace"}) result[key]=item[key]?.DeepClone();
        result["display"]=(item["literal"] ?? item["typ"])?.DeepClone();
        result["property"]=new JsonObject { ["description"]=item["description"]?.DeepClone(),["deprecated"]=item["deprecated"]?.GetValue<bool>()==true?item["deprecation_reason"]?.ToString()??"deprecated":null,["see"]=item["see"]?.DeepClone() };
        if(item["bases"] is JsonArray bases) result["supers"]=string.Join(", ",bases.Select(b=>b.ToString()));
        var methods=new JsonArray();var fields=new JsonArray();
        if(item["members"] is JsonArray members)
            foreach(var member in members) (member["type"]?.ToString()=="fn"?methods:fields).Add(Project(member));
        result["methods"]=methods;result["fields"]=fields;return result;
    }

    internal static void Export(string json,string destination,string title,string overrides,string mixin)
    {
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if(Directory.Exists(root)||File.Exists(root)) throw new IOException("Expected a new site directory: "+root);
        foreach(var dir in new[]{overrides,mixin}) if(dir!=null && (!Directory.Exists(dir) || File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))) throw new IOException("Invalid template or mixin directory: "+dir);
        var templates=new Dictionary<string,string>();
        string Template(string name)
        {
            if(templates.TryGetValue(name,out var text)) return text;
            string file=overrides==null?null:Path.Combine(overrides,name);
            if(File.Exists(file) && File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Linked template: "+file);
            return templates[name]=File.Exists(file)?File.ReadAllText(file):UpstreamData.Read("template/"+name);
        }
        var api=JsonNode.Parse(json);var index=new JsonObject { ["site_name"]=title??"Docs" };
        var pages=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        foreach(var group in new[]{"types","modules","globals"})
        {
            var list=new JsonArray();index[group]=list;
            foreach(var item in api[group].AsArray())
            {
                var name=item["name"].ToString();
                var stem=Regex.Replace(name,"[^\\p{L}\\p{N}_.-]","_").Trim('.');
                if(stem.Length==0 || Regex.IsMatch(stem,@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)",RegexOptions.IgnoreCase)) stem="_"+stem;
                string path=group+"/"+stem+".md";
                for(int n=2;pages.ContainsKey("docs/"+path);n++) path=$"{group}/{stem}-{n}.md";
                var template=group switch {"modules"=>"lua_module_template.tl","globals"=>item["members"]==null?"lua_global_template_simple.tl":"lua_global_template.tl",_=>item["type"]?.ToString() switch {"enum"=>"lua_enum_template.tl","alias"=>"lua_alias_template.tl",_=>"lua_type_template.tl"}};
                pages.Add("docs/"+path,Render(Template(template),new JsonObject { ["doc"]=Project(item) },false));
                list.Add(new JsonObject { ["name"]=name,["file"]=path });
            }
        }
        pages["docs/index.md"]=Render(Template("index_template.tl"),index,false);
        pages["mkdocs.yml"]=Render(Template("mkdocs_template.tl"),index,true);
        var extras=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        if(mixin!=null)
            foreach(var source in Directory.EnumerateFiles(mixin,"*",new EnumerationOptions {RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false}))
            {
                var relative=Path.GetRelativePath(mixin,source).Replace('\\','/');
                if(relative.Split('/').Any(p=>p is "." or ".." or "" || p.Contains(':'))) throw new IOException("Invalid mixin path");
                extras.Add(relative,source);pages.Remove(relative);
            }
        var staging=root+".stage-"+Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(staging);
        try
        {
            foreach(var group in new[]{"types","modules","globals"}) Directory.CreateDirectory(Path.Combine(staging,"docs",group));
            foreach(var (path,body) in pages) File.WriteAllText(Path.Combine(staging,path),body);
            foreach(var (path,source) in extras)
            {
                var file=Path.Combine(staging,path);Directory.CreateDirectory(Path.GetDirectoryName(file));File.Copy(source,file);
            }
            Directory.Move(staging,root);
        }
        catch { if(Directory.Exists(staging)) Directory.Delete(staging,true);throw; }
    }
}
