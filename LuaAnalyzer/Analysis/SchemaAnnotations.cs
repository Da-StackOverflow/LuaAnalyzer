using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LuaAnalyzer.Analysis;

public static class SchemaAnnotations
{
    public static string Convert(string json) => ConvertCore(json,null);
    public static string ConvertFile(string file)
    {
        var path=Path.GetFullPath(file);
        return ConvertCore(File.ReadAllText(path),path);
    }
    private static string ConvertCore(string json,string rootFile)
    {
        var parsed=JsonNode.Parse(json);
        if(parsed is JsonValue flag && flag.TryGetValue<bool>(out var allowed)) return "---@meta\n\n---@alias Root "+(allowed?"any":"never")+"\n";
        if (parsed is not JsonObject root) throw new JsonException("Expected an object or boolean schema.");
        var output=new StringBuilder("---@meta\n\n");
        var reserved=new HashSet<string>(StringComparer.Ordinal);
        var refs=new Dictionary<string,string>();
        var names=new Dictionary<JsonNode,string>(ReferenceEqualityComparer.Instance);
        var documents=new Dictionary<string,JsonNode>(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
        var origins=new Dictionary<JsonNode,string>(ReferenceEqualityComparer.Instance);
        var anchorSets=new Dictionary<JsonNode,Dictionary<string,JsonNode>>(ReferenceEqualityComparer.Instance);
        void CollectAnchors(JsonNode node,Dictionary<string,JsonNode> anchors)
        {
            if(node is not JsonObject obj) return;
            if(obj["$anchor"] is JsonValue a && a.TryGetValue<string>(out var anchor) && !anchors.TryAdd("#"+anchor,obj))
                throw new JsonException("Duplicate schema anchor: "+anchor);
            foreach(var key in new[]{"properties","$defs","definitions","patternProperties","dependentSchemas"})
                if(obj[key] is JsonObject map) foreach(var child in map) CollectAnchors(child.Value,anchors);
            foreach(var key in new[]{"items","additionalProperties","contains","not","if","then","else"}) CollectAnchors(obj[key],anchors);
            foreach(var key in new[]{"anyOf","allOf","oneOf","prefixItems","items"})
                if(obj[key] is JsonArray array) foreach(var child in array) CollectAnchors(child,anchors);
        }
        void Track(JsonNode document,string path)
        {
            documents[path]=document;
            origins[document]=path;
            CollectAnchors(document,anchorSets[document]=new());
        }
        Track(root,rootFile ?? "");
        var queue=new Queue<(string Name,JsonNode Schema)>();
        var shapes=new HashSet<string>();
        string Register(string hint,JsonNode schema)
        {
            if(schema==null) throw new JsonException("Expected a schema for "+hint);
            if(names.TryGetValue(schema,out var existing)) return existing;
            var stem=Regex.Replace(hint,@"[^A-Za-z0-9_]","_");
            if (stem.Length==0 || char.IsDigit(stem[0])) stem="T_"+stem;
            var name=stem;
            for(int i=2;!reserved.Add(name);i++) name=stem+"_"+i;
            names.Add(schema,name);
            queue.Enqueue((name,schema));
            return name;
        }
        refs["#"]=Register(root["title"]?.GetValue<string>() ?? "Root",root);
        foreach(var key in new[]{"$defs","definitions"})
            if(root[key] is JsonObject defs)
                foreach(var (name,def) in defs) refs["#/"+key+"/"+name.Replace("~","~0").Replace("/","~1")]=Register(name,def);
        string Resolve(string raw,JsonNode source)
        {
            var document=source.Root;
            var path=origins[document];
            var parts=raw.Split('#',2);
            if(parts[0].Length>0)
            {
                var relative=Uri.UnescapeDataString(parts[0]);
                if(rootFile==null || Path.IsPathRooted(relative) || relative.IndexOfAny([':', '?', '\\'])>=0 || !relative.EndsWith(".json",StringComparison.OrdinalIgnoreCase))
                    throw new JsonException("Expected a relative JSON schema path: "+raw);
                path=Path.GetFullPath(relative,Path.GetDirectoryName(path));
                var folder=Path.GetDirectoryName(rootFile);
                var local=Path.GetRelativePath(folder,path);
                if(Path.IsPathRooted(local) || local==".." || local.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal))
                    throw new JsonException("Schema reference outside input directory: "+raw);
                if(!documents.TryGetValue(path,out document))
                {
                    var check=folder;
                    foreach(var part in local.Split(Path.DirectorySeparatorChar))
                    {
                        check=Path.Combine(check,part);
                        if(File.GetAttributes(check).HasFlag(FileAttributes.ReparsePoint)) throw new JsonException("Schema link not allowed: "+raw);
                    }
                    if(documents.Count>=256) throw new JsonException("Too many schema documents");
                    document=JsonNode.Parse(File.ReadAllText(path));
                    if(document is not JsonObject && !(document is JsonValue b && b.TryGetValue<bool>(out _))) throw new JsonException("Invalid external schema: "+path);
                    Track(document,path);
                }
            }
            var id=parts.Length==1 ? "#" : "#"+Uri.UnescapeDataString(parts[1]);
            if(document==root && refs.TryGetValue(id,out var known)) return known;
            string hint=document==root ? "Root" : Path.GetFileNameWithoutExtension(path);
            if(id=="#") return Register(document is JsonObject o ? o["title"]?.GetValue<string>() ?? hint : hint,document);
            if(anchorSets[document].TryGetValue(id,out var anchor)) return Register(id[1..],anchor);
            if(!id.StartsWith("#/",StringComparison.Ordinal)) throw new JsonException("Unknown schema anchor: "+raw);
            JsonNode target=document;
            foreach(var part in id[2..].Split('/'))
            {
                if(Regex.IsMatch(part,"~(?:[^01]|$)")) throw new JsonException("Invalid JSON pointer: "+raw);
                var key=part.Replace("~1","/").Replace("~0","~");
                target=target switch
                {
                    JsonObject o=>o[key],
                    JsonArray arr when Regex.IsMatch(key,"^(0|[1-9][0-9]*)$") && int.TryParse(key,out var index) && index<arr.Count=>arr[index],
                    _=>null
                };
                if(target==null) throw new JsonException("Unresolved schema reference: "+raw);
                if(key is not ("properties" or "$defs" or "definitions")) hint+="_"+key;
            }
            if(target is not JsonObject && !(target is JsonValue v && v.TryGetValue<bool>(out _))) throw new JsonException("Not a schema: "+raw);
            return Register(hint,target);
        }
        static string Primitive(string type) => type switch
        {
            "null"=>"nil", "integer" or "number" or "string" or "boolean"=>type, "object"=>"table", "array"=>"any[]", _=>"any"
        };
        static string Literal(JsonNode n) => n==null ? "nil" : n is JsonValue ? n.ToJsonString() : throw new JsonException("Non-scalar enum value.");
        string Describe(JsonNode n,string hint,bool declaration=false)
        {
            if(n is not JsonObject s) return n is JsonValue v && v.TryGetValue<bool>(out var allow) && !allow ? "never" : "any";
            if(s["$ref"] is JsonValue reference)
            {
                var id=reference.GetValue<string>();
                return Resolve(id,s);
            }
            if(s.ContainsKey("const")) return Literal(s["const"]);
            if(s["enum"] is JsonArray values) return values.Count==0?"never":string.Join(" | ",values.Select(Literal).Distinct());
            foreach(var op in new[]{"anyOf","oneOf","allOf"})
                if(s[op] is JsonArray options)
                {
                    if(options.Count==0) return op=="allOf" ? "any" : "never";
                    var parts=options.Select((o,i)=>Describe(o,hint+"_"+i)).Distinct();
                    if(op=="allOf") parts=parts.Select(p=>p.Contains(" | ") ? "("+p+")" : p);
                    return string.Join(op=="allOf"?" & ":" | ",parts);
                }
            if(s["type"] is JsonArray types)
            {
                var variants=new List<string>();
                foreach(var item in types)
                {
                    if(item is not JsonValue valueType || !valueType.TryGetValue<string>(out var kind)) throw new JsonException("Invalid schema type");
                    if(kind=="array" && s["items"]!=null)
                    {
                        var element=Describe(s["items"],hint+"_Item");
                        variants.Add(element.Contains(' ') ? "("+element+")[]" : element+"[]");
                    }
                    else if(kind=="object" && s["properties"] is JsonObject)
                    {
                        if(!declaration) variants.Add(Register(hint,s));
                        else
                        {
                            var shape=hint+"_Object";
                            for(int count=2;!reserved.Add(shape);count++) shape=hint+"_Object_"+count;
                            shapes.Add(shape);
                            queue.Enqueue((shape,s));
                            variants.Add(shape);
                        }
                    }
                    else variants.Add(Primitive(kind));
                }
                if(!declaration && s["properties"] is JsonObject && names.TryGetValue(s,out var alias)) return alias;
                return variants.Count==0?"never":string.Join(" | ",variants.Distinct());
            }
            if(s["properties"] is JsonObject && !declaration) return Register(hint,s);
            if(s["type"]?.ToString()=="array")
            {
                var element=Describe(s["items"],hint+"_Item");
                return element.Contains(' ') ? "("+element+")[]" : element+"[]";
            }
            if(s["additionalProperties"] is JsonObject value) return "table<string, "+Describe(value,hint+"_Value")+">";
            return Primitive(s["type"]?.ToString());
        }
        while(queue.TryDequeue(out var entry))
        {
            var (name,schema)=entry;
            if(schema is JsonObject obj && obj["description"] is JsonValue desc)
                foreach(var line in desc.ToString().ReplaceLineEndings("\n").Split('\n')) output.AppendLine("--- "+line);
            if(schema is JsonObject s && s["properties"] is JsonObject properties && (s["type"] is not JsonArray || shapes.Contains(name)) && s["$ref"]==null)
            {
                output.AppendLine("---@class "+name);
                var required=(s["required"] as JsonArray)?.Select(x=>x.GetValue<string>()).ToHashSet() ?? [];
                foreach(var (key,child) in properties)
                {
                    var field=Regex.IsMatch(key,@"^[A-Za-z_]\w*$")?key:"["+JsonSerializer.Serialize(key)+"]";
                    var description=child is JsonObject prop && prop["description"] is JsonValue note ? " # "+note.ToString().ReplaceLineEndings(" ") : "";
                    output.AppendLine($"---@field {field}{(required.Contains(key)?"":"?")} {Describe(child,name+"_"+key)}{description}");
                }
            }
            else output.AppendLine($"---@alias {name} {Describe(schema,name,true)}");
            output.AppendLine();
        }
        return output.ToString();
    }
}
