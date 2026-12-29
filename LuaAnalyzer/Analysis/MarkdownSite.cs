using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LuaAnalyzer.Analysis;

internal static class MarkdownSite
{
    // Only sibling template files are valid includes. Bound both depth and total expansion.
    internal static string ExpandIncludes(string directory,string text)
    {
        var include=new Regex("""\{%\s*include\s+(["'])([A-Za-z0-9_-][A-Za-z0-9_.-]*\.(?:html|tl|md))\1\s*%\}""",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        var active=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int remaining=16000000, files=256;
        string Expand(string source)
        {
            if((remaining-=source.Length)<0 || active.Count>24 || --files<0) throw new FormatException("Template include limit exceeded");
            return include.Replace(source,m=>
            {
                string name=m.Groups[2].Value;
                if(!active.Add(name)) throw new FormatException("Recursive template include: "+name);
                var path=Path.Combine(directory,name);
                if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Linked template: "+path);
                var result=Expand(File.ReadAllText(path));
                active.Remove(name);
                return result;
            });
        }
        return Expand(text);
    }

    // Interpret the variable, branch and loop constructs used by the eight bundled templates.
    internal static string Render(string template,JsonObject context,bool yaml,bool html=false,HashSet<JsonNode> trusted=null)
    {
        var parts=Regex.Split(template,@"(\{\{.*?\}\}|\{%.*?%\})",RegexOptions.Singleline,TimeSpan.FromSeconds(1));
        var output=new StringBuilder();var bindings=new Dictionary<string,JsonNode>();
        JsonNode Lookup(string path)
        {
            if(path.Length>=2 && path[0]=='"' && path[^1]=='"') return JsonValue.Create(path[1..^1]);
            var keys=path.Split('.');
            var value=bindings.TryGetValue(keys[0],out var bound) ? bound : context[keys[0]];
            foreach(var key in keys.Skip(1)) value=value?[key];
            return value;
        }
        bool Test(string predicate)
        {
            foreach(var alternative in predicate.Split(" or "))
            {
                bool match=true;
                foreach(var term in alternative.Split(" and "))
                {
                    bool negate=term.StartsWith("not ",StringComparison.Ordinal);
                    string path=(negate?term[4..]:term).Trim();
                    var value=Lookup(Regex.Replace(path,@"\s*\|\s*length\s*>\s*0$",""));
                    bool truth=value switch {
                        null => false, JsonArray a => a.Count!=0, JsonObject o => o.Count!=0,
                        JsonValue v when v.TryGetValue<bool>(out var b) => b,
                        _ => value.ToString().Length!=0 };
                    if(truth==negate) { match=false;break; }
                }
                if(match) return true;
            }
            return false;
        }
        int operations=2000000;
        int Block(int first,bool emit,int depth,out string stop)
        {
            if(depth>24) throw new FormatException("Template nesting too deep");
            for(int i=first;i<parts.Length;i++)
            {
                if(--operations<0 || output.Length>16000000) throw new FormatException("Template rendering limit exceeded");
                var part=parts[i];
                if((i&1)==0) { if(emit) output.Append(part);continue; }
                var code=part[2..^2].Trim().Trim('-').Trim();
                if(part.StartsWith("{{"))
                {
                    if(!emit) continue;
                    var pipeline=code.Split('|',StringSplitOptions.TrimEntries);
                    var value=Lookup(pipeline[0]);
                    var text=value?.ToString() ?? "";
                    bool escape=html && !(pipeline.Length==1 && pipeline[0].EndsWith(".description",StringComparison.Ordinal) && trusted?.Contains(value)==true);
                    foreach(var filter in pipeline.Skip(1))
                    {
                        switch(filter)
                        {
                            case "escape": escape=true; break;
                            case "safe" when html && trusted?.Contains(value)==true: escape=false; break;
                            case "safe" when html: break;
                            case "upper": text=text.ToUpperInvariant(); break;
                            case "lower": text=text.ToLowerInvariant(); break;
                            case "trim": text=text.Trim(); break;
                            case "length": text=(value is JsonArray list?list.Count:text.EnumerateRunes().Count()).ToString(System.Globalization.CultureInfo.InvariantCulture);break;
                            default: throw new FormatException("Unsupported template filter: "+filter);
                        }
                    }
                    if(escape) text=System.Net.WebUtility.HtmlEncode(text);
                    if(value!=null || pipeline.Length>1) output.Append(yaml?JsonSerializer.Serialize(text):text);
                    continue;
                }
                if(code is "else" or "endif" or "endfor") {stop=code;return i;}
                if(code.StartsWith("if "))
                {
                    bool truth=emit && Test(code[3..].Trim());
                    i=Block(i+1,emit && truth,depth+1,out var end);
                    if(end=="else") i=Block(i+1,emit && !truth,depth+1,out end);
                    if(end!="endif") throw new FormatException("Expected endif");
                }
                else if(code.Split(' ',StringSplitOptions.RemoveEmptyEntries) is ["for",var variable,"in",var expression])
                {
                    int body=i+1;string end=null;
                    var sequence=emit?Lookup(expression) as JsonArray:null;
                    if(sequence is {Count:>0} items)
                    {
                        bool restore=bindings.TryGetValue(variable,out var previous);
                        bool hadLoop=bindings.TryGetValue("loop",out var outerLoop);
                        for(int j=0;j<items.Count;j++)
                        {
                            bindings[variable]=items[j];
                            bindings["loop"]=new JsonObject { ["index"]=j+1,["index0"]=j,["first"]=j==0,["last"]=j==items.Count-1 };
                            i=Block(body,true,depth+1,out end);
                        }
                        if(hadLoop) bindings["loop"]=outerLoop; else bindings.Remove("loop");
                        if(restore) bindings[variable]=previous;else bindings.Remove(variable);
                    }
                    else i=Block(body,false,depth+1,out end);
                    if(end=="else") i=Block(i+1,emit && sequence is not {Count:>0},depth+1,out end);
                    if(end!="endfor") throw new FormatException("Expected endfor");
                }
                else throw new FormatException("Unsupported template directive: "+code);
                if(output.Length>16000000) throw new FormatException("Template result exceeds limit");
            }
            stop=null;return parts.Length;
        }
        Block(0,true,0,out var trailing);
        if(trailing!=null) throw new FormatException("Unexpected "+trailing);
        if(output.Length>16000000) throw new FormatException("Template result exceeds limit");
        return output.ToString();
    }

    static JsonObject Project(JsonNode item)
    {
        var result=new JsonObject();
        foreach(var key in new[]{"name","description","namespace"}) result[key]=item[key]?.DeepClone();
        result["display"]=(item["literal"] ?? item["typ"])?.DeepClone();
        result["property"]=new JsonObject { ["description"]=item["description"]?.DeepClone(),["deprecated"]=item["deprecated"]?.GetValue<bool>()==true?item["deprecation_reason"]?.ToString()??"deprecated":null,["see"]=item["see"]?.DeepClone(),["other"]=item["other"]?.DeepClone() };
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
            return templates[name]=File.Exists(file)?ExpandIncludes(overrides,File.ReadAllText(file)):UpstreamData.Read("template/"+name);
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
            SitePublication.Publish(staging,root);
        }
        catch { if(Directory.Exists(staging)) Directory.Delete(staging,true);throw; }
    }
}
