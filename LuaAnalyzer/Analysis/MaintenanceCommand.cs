using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Tomlyn;
using Tomlyn.Model;
namespace LuaAnalyzer.Analysis;

public static class MaintenanceCommand
{
    public static string ToolVersion(string name)=>name switch
    {
        "emmylua_check" or "emmylua_doc_cli"=>"0.25.1",
        "schema_to_emmylua"=>"0.2.0",
        "std_i18n" or "edit_version" or "schema_json_gen"=>"0.1.0",
        _=>throw new ArgumentException(nameof(name))
    };
    public static int Run(string[] args,TextWriter output,TextWriter error)
    {
        try
        {
            if(args.Length>0 && args[0]=="--schema-json-gen") args=CommandInputs.Expand(args);
            switch(args)
            {
                case ["--schema-json-gen","--upstream"]: output.Write(OriginalSchema());break;
                case ["--schema-json-gen","--upstream","-o" or "--output",var path] when !path.StartsWith('-'):
                    CommandInputs.Save(path,OriginalSchema(),output);break;
                case ["--std-i18n","--upstream",var input,var destination,.. var prior] when prior.Length<=1:
                    StandardLocales.Export(input,destination,prior.FirstOrDefault(),output,true);break;
                case ["--schema-json-gen"]: output.Write(ConfigurationSchema()); break;
                case ["--schema-json-gen","-o" or "--output",var file] when !file.StartsWith('-'):
                    CommandInputs.Save(file,ConfigurationSchema(),output);
                    break;
                case ["--edit-version",var version,.. var rest]:
                    bool apply=rest.LastOrDefault()=="--apply";
                    if(apply) rest=rest[..^1];
                    if(rest.Length>1 || rest.Any(p=>p.StartsWith("--"))) throw new ArgumentException("Expected [ROOT] [--apply]");
                    VersionFiles(rest.FirstOrDefault() ?? Environment.CurrentDirectory,version,apply,output);
                    break;
                case ["--std-i18n",var source,var dest,.. var locales] when locales.Length<=1:
                    StandardLocales.Export(source,dest,locales.FirstOrDefault(),output); break;
                default: throw new ArgumentException("Invalid tool arguments; see --help");
            }
            return 0;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or FormatException or YamlDotNet.Core.YamlException)
        { error.WriteLine(e.Message); return 2; }
    }

    public static string OriginalSchema()=>UpstreamData.Read("schema.json").ReplaceLineEndings("\n").TrimEnd('\n')+"\n";
    public static string ConfigurationSchema()
    {
        var props=new JsonObject { ["$schema"]=new JsonObject { ["type"]="string" } };
        JsonObject Group(string name,string flags="",string lists="",string strings="")
        {
            var fields=new JsonObject();
            props[name]=new JsonObject { ["type"]="object",["properties"]=fields };
            foreach(var (keys,type) in new[]{(flags,"boolean"),(lists,"array"),(strings,"string")})
                foreach(var key in keys.Split(' ',StringSplitOptions.RemoveEmptyEntries))
                {
                    var field=new JsonObject { ["type"]=type };
                    if(type=="array") field["items"]=new JsonObject { ["type"]="string" };
                    fields[key]=field;
                }
            return fields;
        }
        var runtime=Group("runtime",lists:"requirePattern requireLikeFunction extensions nonstandardSymbol",strings:"version");
        runtime["version"]["default"]="LuaLatest";
        Group("strict", "requirePath")["requirePath"]["default"] = false;
        runtime["requirePattern"]["default"]=JsonSerializer.SerializeToNode(Emmyrc.Default.RequirePattern);
        runtime["special"]=new JsonObject { ["type"]="object",["additionalProperties"]=new JsonObject { ["type"]="string" } };
        var diag=Group("diagnostics","enable","disable enables globals globalsRegex");
        diag["diagnosticInterval"]=new JsonObject { ["type"]="integer", ["minimum"]=0, ["default"]=500 };
        diag["severity"]=new JsonObject { ["type"]="object",["additionalProperties"]=new JsonObject { ["enum"]=JsonSerializer.SerializeToNode(Enum.GetNames<DiagnosticSeverity>()) } };
        diag["enable"]["default"]=true;
        var hints=Group("hint","enable paramHint localHint indexHint metaCallHint enumParamHint overrideHint");
        foreach(var (key,value) in hints) value["default"]=key!="enumParamHint";
        Group("semanticTokens","renderDocumentationMarkup")["renderDocumentationMarkup"]["default"]=true;
        Group("doc",lists:"knownTags");
        var completion=Group("completion","enable callSnippet baseFunctionIncludesName autoRequire",strings:"postfix autoRequireNamingConvention autoRequireFunction autoRequireSeparator");
        foreach(var flag in new[]{"enable","baseFunctionIncludesName","autoRequire"}) completion[flag]["default"]=true;
        completion["callSnippet"]["default"]=false;
        completion["postfix"]["default"]="@";
        completion["autoRequireNamingConvention"]["default"]="keep";
        completion["autoRequireFunction"]["default"]="require";
        completion["autoRequireSeparator"]["default"]=".";
        var ws=Group("workspace",lists:"workspaceRoots ignoreDir ignoreGlobs",strings:"encoding");
        ws["encoding"]["default"]="utf-8";
        var defaults=ProjectConfig.Parse("{}");
        ws["ignoreDir"]["default"]=JsonSerializer.SerializeToNode(defaults.IgnoreDir);
        ws["ignoreGlobs"]["default"]=JsonSerializer.SerializeToNode(defaults.IgnoreGlobs);
        ws["enableReindex"]=new JsonObject { ["type"]="boolean", ["default"]=false };
        ws["reindexDuration"]=new JsonObject { ["type"]="integer", ["minimum"]=0, ["default"]=5000 };
        foreach(var key in new[]{"library","packages"}) ws[key]=JsonNode.Parse("""{"type":"array","items":{"oneOf":[{"type":"string"},{"type":"object","required":["path"],"properties":{"path":{"type":"string"},"ignoreDir":{"type":"array","items":{"type":"string"}},"ignoreGlobs":{"type":"array","items":{"type":"string"}}}}]}}""");
        ws["moduleMap"]=JsonNode.Parse("""{"type":"array","items":{"type":"object","required":["pattern","replace"],"properties":{"pattern":{"type":"string"},"replace":{"type":"string"}}}}""");
        var upstream=JsonNode.Parse(UpstreamData.Read("schema.json"));
        var defs=upstream["$defs"].AsObject();
        foreach(var (section,spec) in upstream["properties"].AsObject())
        {
            if(section.Contains('.') || spec["$ref"]?.ToString() is not string reference || !reference.StartsWith("#/$defs/")) continue;
            if(defs[reference[8..]]?["properties"] is not JsonObject source) continue;
            props[section] ??= new JsonObject { ["type"]="object",["properties"]=new JsonObject() };
            var fields=props[section]["properties"].AsObject();
            foreach(var (key,value) in source)
            {
                if(fields.ContainsKey(key)) continue;
                fields[key]=value.DeepClone();
                if(spec["default"] is JsonObject defaultsBySection && defaultsBySection[key]!=null)
                    fields[key]["default"]=defaultsBySection[key].DeepClone();
            }
        }
        foreach(var (section,node) in props.ToArray())
            if(node["properties"] is JsonObject fields)
                foreach(var (name,field) in fields) props[section+"."+name]=new JsonObject { ["$ref"]=$"#/properties/{section}/properties/{name}" };
        return new JsonObject { ["$schema"]="https://json-schema.org/draft/2020-12/schema",["title"]="Emmyrc",["type"]="object",["properties"]=props,["$defs"]=defs.DeepClone() }.ToJsonString(new JsonSerializerOptions { WriteIndented=true })+"\n";
    }

    private static void VersionFiles(string path,string version,bool apply,TextWriter log)
    {
        if(version.StartsWith("refs/tags/",StringComparison.Ordinal)) version=version[10..];
        if(!Regex.IsMatch(version,@"\A(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(?:-[a-zA-Z0-9-]+(?:\.[a-zA-Z0-9-]+)*)?(?:\+[a-zA-Z0-9-]+(?:\.[a-zA-Z0-9-]+)*)?\z")) throw new ArgumentException("Invalid release version");
        var root=new DirectoryInfo(path);
        if(!root.Exists) throw new DirectoryNotFoundException(path);
        while(root!=null && !Directory.Exists(Path.Combine(root.FullName,"crates"))) root=root.Parent;
        if(root==null) throw new DirectoryNotFoundException("Missing crates directory");
        var plan=new List<(string File,byte[] Before,byte[] After)>();
        foreach(var name in new[]{"emmylua_code_analysis","emmylua_doc_cli","emmylua_ls","emmylua_check","emmylua_formatter",""})
        {
            bool workspace=name.Length==0;
            var file=Path.Combine(root.FullName,workspace ? "" : Path.Combine("crates",name),"Cargo.toml");
            for(FileSystemInfo f=new FileInfo(file);f!=null && f.FullName!=root.FullName;f=f is FileInfo info ? info.Directory : ((DirectoryInfo)f).Parent)
                if((f.Attributes & FileAttributes.ReparsePoint)!=0) throw new IOException("Linked path: "+f.FullName);
            var bytes=File.ReadAllBytes(file);
            var utf8=new System.Text.UTF8Encoding(false,true);
            var raw=utf8.GetString(bytes);
            string bom=raw.StartsWith('\ufeff') ? "\ufeff" : "";
            var text=raw[bom.Length..];
            TomlTable Parse(string s)
            {
                var doc=Toml.Parse(s);
                if(doc.HasErrors) throw new FormatException("Invalid TOML: "+file);
                return doc.ToModel();
            }
            var model=Parse(text);
            TomlTable Table(TomlTable t,string key)=>t.TryGetValue(key,out var item) && item is TomlTable child ? child : throw new FormatException($"Missing table {key} in {file}");
            var expected=workspace ? Table(Table(model,"workspace"),"dependencies") : Table(model,"package");
            if(!workspace && (!expected.TryGetValue("name",out var id) || !Equals(id,name))) throw new FormatException("Unexpected package: "+file);
            string[] keys=workspace ? ["emmylua_code_analysis","emmylua_formatter"] : ["package"];
            foreach(var key in keys)
            {
                if(workspace && !expected.ContainsKey(key)) continue;
                var table=workspace ? Table(expected,key) : expected;
                if(!table.TryGetValue("version",out var previous) || previous is not string old) throw new FormatException("Missing version: "+key);
                if(old==version) continue;
                string section="";
                int hits=0;
                text=Regex.Replace(text,@"(?m)^[^\r\n]+",m=>{
                    var heading=Regex.Match(m.Value,@"^\s*\[([^\]]+)\]");
                    if(heading.Success) section=heading.Groups[1].Value.Trim();
                    bool inline=workspace && section=="workspace.dependencies";
                    if(!inline && section!=(workspace ? "workspace.dependencies."+key : "package")) return m.Value;
                    var prefix=inline ? @"^\s*"+key+@"\s*=\s*\{[^#}]*?\b" : @"^\s*";
                    var match=Regex.Match(m.Value,prefix+"version\\s*=\\s*['\"](?<v>[^'\"]*)['\"]");
                    var group=match.Groups["v"];
                    if(!match.Success || group.Value!=old) return m.Value;
                    hits++;
                    return m.Value[..group.Index]+version+m.Value[(group.Index+group.Length)..];
                });
                if(hits!=1) throw new FormatException("Unsupported version declaration: "+file);
                table["version"]=version;
            }
            if(!JsonNode.DeepEquals(JsonSerializer.SerializeToNode(model),JsonSerializer.SerializeToNode(Parse(text)))) throw new FormatException("Unexpected TOML changes: "+file);
            if(raw!=bom+text) plan.Add((file,bytes,utf8.GetBytes(bom+text)));
        }
        foreach(var item in plan) log.WriteLine($"{item.File} -> {version}");
        if(!apply) return;
        var written=new Stack<(string File,byte[] Bytes)>();
        try
        {
            foreach(var item in plan)
            {
                if(!File.ReadAllBytes(item.File).SequenceEqual(item.Before)) throw new IOException("Concurrent edit: "+item.File);
                written.Push((item.File,item.Before));
                File.WriteAllBytes(item.File,item.After);
            }
        }
        catch { foreach(var item in written) File.WriteAllBytes(item.File,item.Bytes); throw; }
    }
}
