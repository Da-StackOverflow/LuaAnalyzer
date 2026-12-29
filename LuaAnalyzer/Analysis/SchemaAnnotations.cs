using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LuaAnalyzer.Analysis;

public static class SchemaAnnotations
{
    public static string Convert(string json) => ConvertCore(json,null);
    public static string ConvertUpstream(string json,bool fileLocal=false) => ConvertCore(json,null,true,fileLocal);
    public static string ConvertFile(string file) => ConvertFile(file,false);
    public static string ConvertFile(string file,bool upstream)
    {
        var path=Path.GetFullPath(file);
        return ConvertCore(File.ReadAllText(path),path,upstream);
    }
    private static string ConvertCore(string json,string rootFile,bool upstream=false,bool fileLocal=false)
    {
        var classTag=fileLocal?"---@class(file) ":"---@class ";
        var aliasTag=fileLocal?"---@alias(file) ":"---@alias ";
        var parsed=JsonNode.Parse(json);
        var prefix=upstream ? "schema." : "";
        var header=upstream ? "--- This file was auto-generated from JSON Schema.\n--- Do not edit manually.\n\n" : "---@meta\n\n";
        if(parsed is JsonValue flag && flag.TryGetValue<bool>(out var allowed)) return header+aliasTag+prefix+"Root "+(allowed?"any":"never")+"\n";
        if (parsed is not JsonObject root) throw new JsonException("Expected an object or boolean schema.");
        var output=new StringBuilder(header);
        var reserved=new HashSet<string>(StringComparer.Ordinal);
        var refs=new Dictionary<string,string>();
        var names=new Dictionary<JsonNode,string>(ReferenceEqualityComparer.Instance);
        var documents=new Dictionary<string,JsonNode>(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
        var origins=new Dictionary<JsonNode,string>(ReferenceEqualityComparer.Instance);
        var anchorSets=new Dictionary<JsonNode,Dictionary<string,JsonNode>>(ReferenceEqualityComparer.Instance);
        var resources=new Dictionary<Uri,JsonNode>();
        var bases=new Dictionary<JsonNode,Uri>(ReferenceEqualityComparer.Instance);
        var virtualRoot=new Uri("https://schema.invalid/");
        Uri BaseOf(JsonNode node)
        {
            while(node!=null)
            {
                if(bases.TryGetValue(node,out var address)) return address;
                node=node.Parent;
            }
            throw new JsonException("Missing schema resource scope");
        }
        void CollectAnchors(JsonNode node,Dictionary<string,JsonNode> anchors)
        {
            if(node is not JsonObject obj) return;
            if(obj.TryGetPropertyValue("$id",out var identifier))
            {
                if(identifier is not JsonValue id || !id.TryGetValue<string>(out var text) ||
                   !Uri.TryCreate(BaseOf(obj),text,out var address) || address.Fragment.Length>1)
                    throw new JsonException("Invalid schema $id");
                address=new Uri(address.GetLeftPart(UriPartial.Query));
                if(!resources.TryAdd(address,obj) && resources[address]!=obj)
                    throw new JsonException("Duplicate schema $id: "+text);
                bases[obj]=address;
                anchors=anchorSets[obj]=new();
            }
            if(obj["$anchor"] is JsonValue a && a.TryGetValue<string>(out var anchor) && !anchors.TryAdd("#"+anchor,obj))
                throw new JsonException("Duplicate schema anchor: "+anchor);
            foreach(var key in new[]{"properties","$defs","definitions","patternProperties","dependentSchemas"})
                if(obj[key] is JsonObject map) foreach(var child in map) CollectAnchors(child.Value,anchors);
            foreach(var key in new[]{"items","additionalItems","additionalProperties","contains","not","if","then","else"}) CollectAnchors(obj[key],anchors);
            foreach(var key in new[]{"anyOf","allOf","oneOf","prefixItems","items"})
                if(obj[key] is JsonArray array) foreach(var child in array) CollectAnchors(child,anchors);
        }
        void Track(JsonNode document,string path)
        {
            documents[path]=document;
            origins[document]=path;
            var retrieval=path.Length==0 ? virtualRoot : new Uri(path);
            bases[document]=retrieval;
            if(!resources.TryAdd(retrieval,document)) throw new JsonException("Duplicate schema resource: "+path);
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
            if(upstream && hint.StartsWith(prefix,StringComparison.Ordinal)) stem=stem[prefix.Length..];
            stem=prefix+stem;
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
            var scope=BaseOf(source);
            if(!Uri.TryCreate(scope,parts[0],out var address)) throw new JsonException("Invalid schema reference: "+raw);
            if(resources.TryGetValue(address,out var embedded))
            {
                document=embedded;
                path=origins[document.Root];
            }
            else
            {
                // Identifiers are metadata, never permission to fetch a URL or change the disk sandbox.
                if(!scope.IsFile || !address.IsFile || scope!=new Uri(path))
                    throw new JsonException("Unresolved schema resource: "+raw);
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
            string hint=document==root ? "Root" : names.TryGetValue(document,out var registered) ? registered : Path.GetFileNameWithoutExtension(address.AbsolutePath);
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
        var literalOptions=upstream?new JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}:null;
        string Literal(JsonNode n) => n==null ? "nil" : n is JsonValue ? n.ToJsonString(literalOptions) : throw new JsonException("Non-scalar enum value.");
        // Keep original nodes: cloning a branch would lose its resource URI and anchors.
        bool ObjectParts(JsonObject schema,List<JsonObject> parts,HashSet<JsonObject> visited)
        {
            if(!visited.Add(schema)) return true;
            if(visited.Count>256) throw new JsonException("Too many composed schema branches");
            if(schema["type"] is { } type && type.ToString()!="object" || schema.ContainsKey("enum") || schema.ContainsKey("const") || schema.ContainsKey("anyOf") || schema.ContainsKey("oneOf")) return false;
            if(schema["$ref"] is JsonValue reference)
            {
                var resolved=Resolve(reference.GetValue<string>(),schema);
                if(names.FirstOrDefault(p=>p.Value==resolved).Key is not JsonObject target || !ObjectParts(target,parts,visited)) return false;
            }
            if(schema["allOf"] is JsonArray branches)
                foreach(var branch in branches)
                {
                    if(branch is JsonValue flag && flag.TryGetValue<bool>(out var allowed) && allowed) continue;
                    if(branch is not JsonObject obj || !ObjectParts(obj,parts,visited)) return false;
                }
            parts.Add(schema);
            return true;
        }
        List<JsonObject> Combined(JsonObject schema)
        {
            var parts=new List<JsonObject>();
            if((schema.ContainsKey("allOf") || schema.ContainsKey("$ref") && schema.ContainsKey("properties")) &&
                ObjectParts(schema,parts,new()) && parts.Any(p=>p["properties"] is JsonObject)) return parts;
            return null;
        }
        static string Note(JsonObject prop)
        {
            if(prop==null) return "";
            var notes=new List<string>();
            if((prop["description"] ?? prop["markdownDescription"]) is JsonValue note) notes.Add(note.ToString().ReplaceLineEndings(" "));
            if(prop.ContainsKey("default")) notes.Add("Default: "+(prop["default"]?.ToJsonString() ?? "null"));
            if(prop["deprecated"] is JsonValue d && d.TryGetValue<bool>(out var old) && old) notes.Add("Deprecated");
            return notes.Count==0 ? "" : " # "+string.Join("; ",notes);
        }
        string ArrayTypeOf(JsonObject s,string hint)
        {
            var prefix=s["prefixItems"] as JsonArray ?? s["items"] as JsonArray;
            var minimum=s["minItems"] is JsonValue low && low.TryGetValue<int>(out var lower)?lower:0;
            var maximum=s["maxItems"] is JsonValue high && high.TryGetValue<int>(out var upper)?upper:int.MaxValue;
            if(minimum>maximum) return "never";
            if(maximum==0) return "never[]";
            if(prefix==null)
            {
                var item=Describe(s["items"],hint+"_Item");
                if(item=="never" && minimum>0) return "never";
                if(minimum==maximum && minimum<=64) return "["+string.Join(", ",Enumerable.Repeat(item,minimum))+"]";
                return item.Contains(' ') ? "("+item+")[]" : item+"[]";
            }
            var elements=prefix.Take(maximum).Select((p,i)=>Describe(p,hint+"_Item"+(i+1))).ToList();
            var tail=s[s["prefixItems"]!=null ? "items" : "additionalItems"];
            var extra=maximum<=prefix.Count ? "never" : Describe(tail,hint+"_Tail");
            if(extra=="never") maximum=Math.Min(maximum,prefix.Count);
            int blocked=elements.IndexOf("never");
            if(blocked>=0) {maximum=Math.Min(maximum,blocked);elements.RemoveRange(blocked,elements.Count-blocked);extra="never";}
            if(minimum>maximum) return "never";
            if(minimum==maximum && minimum>0 && (minimum<=64 || minimum==elements.Count))
                return "["+string.Join(", ",elements.Concat(Enumerable.Repeat(extra,minimum-elements.Count)))+"]";
            if(extra=="any") return "any[]";
            if(extra!="never") elements.Add(extra);
            var union=elements.Distinct().ToArray();
            return union.Length switch {0=>"never[]",1 when !union[0].Contains(' ')=>union[0]+"[]",_=>"("+string.Join(" | ",union)+")[]"};
        }
        static bool ImpossibleIntersection(JsonObject schema) => schema["allOf"] is JsonArray branches &&
            branches.Any(branch => branch is JsonValue flag && flag.TryGetValue<bool>(out var value) && !value);

        string MapValue(JsonObject schema,string hint)
        {
            var types=new List<string>();
            if(schema["patternProperties"] is JsonObject patterns)
                foreach(var pair in patterns) types.Add(Describe(pair.Value,hint+"_Pattern"+types.Count));
            if(schema["additionalProperties"] is JsonObject extra) types.Add(Describe(extra,hint+"_Value"));
            else if(schema["additionalProperties"] is JsonValue flag && flag.TryGetValue<bool>(out var allowed) && allowed) return "any";
            if(types.Count==0) return null;
            if(types.Contains("any")) return "any";
            var choices=types.Where(t=>t!="never").Distinct().ToArray();
            return choices.Length==0?"never":string.Join(" | ",choices);
        }
        string Describe(JsonNode n,string hint,bool declaration=false)
        {
            if(n is not JsonObject s) return n is JsonValue v && v.TryGetValue<bool>(out var allow) && !allow ? "never" : "any";
            if (ImpossibleIntersection(s)) return "never";
            if(!declaration && Combined(s)!=null) return Register(hint,s);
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
                    var parts = new List<string>();
                    var unconditional = 0;
                    for (var i = 0; i < options.Count; i++)
                    {
                        if (options[i] is JsonValue flag && flag.TryGetValue<bool>(out var accepted))
                        {
                            if (accepted) unconditional++;
                            else if (op == "allOf") return "never";
                            continue;
                        }
                        parts.Add(Describe(options[i], hint + "_" + i));
                    }
                    if (op == "oneOf" && unconditional > 1) return "never";
                    // A single true oneOf branch needs a complement type, which EmmyLua
                    // cannot express in general. Use a conservative upper bound.
                    if (op != "allOf" && unconditional > 0) return "any";
                    if (parts.Count == 0) return op == "allOf" ? "any" : "never";
                    if (op == "allOf" && parts.Count > 1)
                        return string.Join(" & ", parts.Distinct().Select(p => p.Contains(" | ") ? "(" + p + ")" : p));
                    return string.Join(" | ", parts.Distinct());
                }
            if(s["type"] is JsonArray types)
            {
                var variants=new List<string>();
                foreach(var item in types)
                {
                    if(item is not JsonValue valueType || !valueType.TryGetValue<string>(out var kind)) throw new JsonException("Invalid schema type");
                    if(kind=="array") variants.Add(ArrayTypeOf(s,hint));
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
                    else if(kind=="object" && MapValue(s,hint) is string map) variants.Add("table<string, "+map+">");
                    else variants.Add(Primitive(kind));
                }
                if(!declaration && s["properties"] is JsonObject && names.TryGetValue(s,out var alias)) return alias;
                return variants.Count==0?"never":string.Join(" | ",variants.Distinct());
            }
            if(s["properties"] is JsonObject && !declaration) return Register(hint,s);
            if(s["type"]?.ToString()=="array" || s["prefixItems"]!=null) return ArrayTypeOf(s,hint);
            if(MapValue(s,hint) is string mapped) return "table<string, "+mapped+">";
            return Primitive(s["type"]?.ToString());
        }
        static string Optional(string type,bool optional)
        {
            if(type.EndsWith(" | nil",StringComparison.Ordinal) && !type.Contains('"')) { type=type[..^6]; optional=true; }
            else if(type.StartsWith("nil | ",StringComparison.Ordinal)) { type=type[6..]; optional=true; }
            if(!optional || type is "nil" or "any" || type.EndsWith('?')) return type;
            return type.Contains(" | ") || type.Contains(" & ") ? "("+type+")?" : type+"?";
        }
        void Comment(string text)
        {
            if(string.IsNullOrWhiteSpace(text)) return;
            foreach(var line in text.Trim().ReplaceLineEndings("\n").Split('\n')) output.AppendLine("--- "+line);
        }
        bool MultilineAlias(string name,JsonObject obj)
        {
            if(obj.ContainsKey("$ref") || obj.ContainsKey("const") || ImpossibleIntersection(obj)) return false;
            if(obj["enum"] is JsonArray {Count:>0} values)
            {
                output.AppendLine(aliasTag+name);
                foreach(var literal in values.Select(Literal).Distinct()) output.AppendLine("---| "+literal);
                return true;
            }
            var variants=obj["anyOf"] as JsonArray ?? obj["oneOf"] as JsonArray;
            if(variants is not {Count:>0} || variants.Any(v=>v is not JsonObject)) return false;
            output.AppendLine(aliasTag+name);
            for(int i=0;i<variants.Count;i++)
            {
                var item=variants[i].AsObject();
                var choice=item["enum"] is JsonArray {Count:>0} options ? Literal(options[0]) : Describe(item,name+"_"+i);
                output.AppendLine("---| "+choice+Note(item));
            }
            return true;
        }
        if(upstream)
        {
            var ordered=queue.OrderBy(x=>x.Schema==root?2:x.Schema is JsonObject o && o.ContainsKey("properties")?1:0).ToArray();
            queue.Clear();
            foreach(var item in ordered) queue.Enqueue(item);
        }
        while(queue.TryDequeue(out var entry))
        {
            var (name,schema)=entry;
            if(schema is JsonObject obj) Comment((obj["description"] ?? obj["markdownDescription"])?.ToString());
            var combined=schema is JsonObject candidate ? Combined(candidate) : null;
            if(schema is JsonObject s && !ImpossibleIntersection(s) && (combined!=null || s["properties"] is JsonObject && (s["type"] is not JsonArray || shapes.Contains(name)) && s["$ref"]==null))
            {
                output.AppendLine(classTag+name);
                var parts=combined ?? [s];
                var required=parts.SelectMany(p=>(p["required"] as JsonArray)?.Select(x=>x.GetValue<string>()) ?? []).ToHashSet();
                var fields=parts.SelectMany(p=>p["properties"] as JsonObject ?? new JsonObject()).GroupBy(p=>p.Key);
                foreach(var group in upstream ? fields.OrderBy(g=>g.Key,StringComparer.Ordinal).AsEnumerable() : fields)
                {
                    var key=group.Key;
                    var field=Regex.IsMatch(key,@"^[A-Za-z_]\w*$")?key:"["+JsonSerializer.Serialize(key)+"]";
                    var description=group.Select(p=>Note(p.Value as JsonObject)).LastOrDefault(v=>v.Length>0) ?? "";
                    var types=group.Select(p=>Describe(p.Value,name+"_"+key)).Distinct().Where(t=>t!="any").ToArray();
                    var type=types.Contains("never") ? "never" : types.Length switch {0=>"any",1=>types[0],_=>string.Join(" & ",types.Select(t=>t.Contains(" | ") ? "("+t+")" : t))};
                    if(upstream)
                    {
                        var prop=group.Select(p=>p.Value as JsonObject).LastOrDefault(p=>p!=null);
                        Comment((prop?["description"] ?? prop?["markdownDescription"])?.ToString());
                        output.AppendLine($"---@field {field} {Optional(type,!required.Contains(key))}");
                    }
                    else output.AppendLine($"---@field {field}{(required.Contains(key)?"":"?")} {type}{description}");
                }
                var indexTypes=parts.Select(p=>MapValue(p,name)).Where(t=>t!=null).Distinct().ToArray();
                if(indexTypes.Length>0) output.AppendLine("---@field [string] "+string.Join(" & ",indexTypes.Select(t=>indexTypes.Length>1 && t.Contains(" | ")?"("+t+")":t)));
            }
            else if(!upstream || schema is not JsonObject alias || !MultilineAlias(name,alias)) output.AppendLine($"{aliasTag}{name} {Describe(schema,name,true)}");
            output.AppendLine();
        }
        return upstream ? output.ToString().ReplaceLineEndings("\n") : output.ToString();
    }
}
