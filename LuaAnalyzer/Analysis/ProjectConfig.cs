using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public static class ProjectConfig
{
    public static string Find(string root) => new[] { ".emmyrc.json", ".emmyrc.jsonc", ".emmyrc", ".emmyrc.lua", ".luarc.json" }
        .Select(name => Path.Combine(root, name)).FirstOrDefault(File.Exists);

    private static IEnumerable<JsonObject> Layers(string root)
    {
        var legacy=Path.Combine(root,".luarc.json");
        if(File.Exists(legacy)) yield return ReadLayer(legacy);
        var lua=Path.Combine(root,".emmyrc.lua");
        if(Find(root) is string file && file!=legacy && file!=lua) yield return ReadLayer(file);
        if(File.Exists(lua)) yield return ReadLayer(lua);
    }

    public static Emmyrc Load(string root)
    {
        var layers=Layers(root).ToArray();
        return layers.Length==0 ? null : Combine(layers);
    }

    public static Emmyrc Load(string root, JsonObject settings, bool editorRoots=false) =>
        Combine(Layers(root).Append(settings ?? new JsonObject()),editorRoots);
    internal static Emmyrc LoadFiles(IEnumerable<string> paths) => Combine(paths.Select(ReadLayer));
    private static JsonObject ReadLayer(string path) => path.EndsWith(".lua",StringComparison.OrdinalIgnoreCase)
        ? LuaConfigReader.Parse(File.ReadAllText(path)) :
        JsonNode.Parse(File.ReadAllText(path),documentOptions:new JsonDocumentOptions {AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip}) as JsonObject
        ?? throw new JsonException("Expected configuration object: "+path);

    public static JsonObject Expand(JsonObject source)
    {
        var result=new JsonObject();
        void Add(JsonObject target,JsonObject obj,int depth)
        {
            foreach(var (key,value) in obj.OrderBy(p=>p.Key.Contains('.')).ThenBy(p=>p.Key,StringComparer.Ordinal))
            {
                var segments=key.Split('.');
                if(depth+segments.Length>64)throw new JsonException("Excessive configuration nesting.");
                var parent=target;
                foreach(var segment in segments[..^1])
                {
                    parent[segment]??=new JsonObject();
                    parent=parent[segment] as JsonObject??throw new JsonException("Conflicting configuration key: "+key);
                }
                var field=segments[^1];
                if(value is JsonObject child)
                {
                    parent[field]??=new JsonObject();
                    Add(parent[field] as JsonObject??throw new JsonException("Conflicting configuration key: "+key),child,depth+segments.Length);
                }
                else parent[field]??=value?.DeepClone();
            }
        }
        // Sort the expanded keys, not their original dotted spellings.
        static void Sort(JsonObject obj)
        {
            var fields=obj.OrderBy(pair=>pair.Key,StringComparer.Ordinal).ToArray();
            obj.Clear();
            foreach(var (key,value) in fields)
            {
                if(value is JsonObject child) Sort(child);
                obj.Add(key,value);
            }
        }
        Add(result,source,0);
        Sort(result);
        return result;
    }

    private static Emmyrc Combine(IEnumerable<JsonObject> layers,bool editorRoots=false)
    {
        static void Merge(JsonObject target, JsonObject updates)
        {
            foreach (var (key, value) in updates)
            {
                if (value is JsonObject section && target[key] is JsonObject existing)
                    Merge(existing, section);
                else target[key] = value?.DeepClone();
            }
        }
        var data=new JsonObject();
        foreach(var layer in layers)
        {
            var expanded=Expand(layer);
            if(editorRoots && expanded["workspace"] is JsonObject incoming && incoming["ignoreGlobs"] is JsonArray filters &&
                data["workspace"] is JsonObject prior && prior["ignoreGlobs"] is JsonArray projectFilters)
                foreach(var filter in projectFilters)
                    if(!filters.Any(item=>JsonNode.DeepEquals(item,filter))) filters.Add(filter?.DeepClone());
            Merge(data,expanded);
        }
        if(editorRoots && data["workspace"] is JsonObject workspace)
            foreach(var key in new[]{"workspaceRoots","library","packages"}) workspace.Remove(key);
        return Parse(data.ToJsonString());
    }

    public static Emmyrc Parse(string json)
    {
        var root = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions
        { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
            ?? throw new JsonException("Expected a configuration object.");
        JsonNode Get(string section, string field) => root[section]?[field] ?? root[section + "." + field];
        string[] List(string section, string field, params string[] fallback) => Get(section, field)?.AsArray()
            .Select(x => x?.GetValue<string>() ?? throw new JsonException(field)).ToArray() ?? fallback;
        var version = Get("runtime", "version")?.GetValue<string>()?.Replace(" ", "").Replace(".", "") ?? "LuaLatest";
        if (version == "LuaLatest") version = "Lua55";
        if (!Enum.TryParse<LuaLanguageLevel>(version, true, out var level) || !Enum.IsDefined(level))
            throw new JsonException("Invalid runtime.version: " + version);
        var defaults = Emmyrc.AnalyzerDefaults(level);
        var disabled = defaults.DisabledDiagnostics.ToHashSet(StringComparer.Ordinal);
        disabled.ExceptWith(List("diagnostics", "enables"));
        disabled.UnionWith(List("diagnostics", "disable"));
        var severity = new Dictionary<string, DiagnosticSeverity>();
        foreach (var (key, node) in Get("diagnostics", "severity")?.AsObject() ?? new JsonObject())
        {
            if (node is not JsonValue scalar || !scalar.TryGetValue<string>(out var name) ||
                !Enum.TryParse<DiagnosticSeverity>(name, true, out var value) ||
                !string.Equals(name, value.ToString(), StringComparison.OrdinalIgnoreCase) || !Enum.IsDefined(value))
                throw new JsonException("Invalid severity for " + key);
            severity[key] = value;
        }
        Emmyrc.PathEntry[] Paths(string key)
        {
            var entries = new List<Emmyrc.PathEntry>();
            foreach (var node in Get("workspace", key)?.AsArray() ?? new JsonArray())
            {
                var obj = node as JsonObject;
                var path = (obj == null ? node : obj["path"])?.GetValue<string>();
                if (string.IsNullOrWhiteSpace(path)) throw new JsonException("workspace." + key + ".path");
                string[] Rules(string field) => obj?[field]?.AsArray().Select(s => s?.GetValue<string>()
                    ?? throw new JsonException(field)).ToArray() ?? [];
                entries.Add(new(path, Rules("ignoreDir"), Rules("ignoreGlobs")));
            }
            return entries.ToArray();
        }
        var libraries = Paths("library");
        var symbols = List("runtime", "nonstandardSymbol");
        var features = LuaFeaturesSet.Empty;
        foreach (var symbol in symbols)
        {
            LuaFeatures? feature = symbol switch
            {
                "//" => LuaFeatures.DoubleSlash, "/**/" => LuaFeatures.SlashStar,
                "`" => LuaFeatures.StringInterpolation, "continue" => LuaFeatures.Continue,
                "+=" => LuaFeatures.PlusAssign, "-=" => LuaFeatures.MinusAssign,
                "*=" => LuaFeatures.StarAssign, "/=" => LuaFeatures.SlashAssign,
                "%=" => LuaFeatures.PercentAssign, "^=" => LuaFeatures.CaretAssign,
                "//=" => LuaFeatures.DoubleSlashAssign, "|=" => LuaFeatures.PipeAssign,
                "&=" => LuaFeatures.AmpAssign, "<<=" => LuaFeatures.ShiftLeftAssign,
                ">>=" => LuaFeatures.ShiftRightAssign, "||" => LuaFeatures.DoublePipeOr,
                "&&" => LuaFeatures.DoubleAmpAnd, "!" => LuaFeatures.Exclamation,
                "?." => LuaFeatures.SafeNavigationOperator,
                "!=" => LuaFeatures.NotEqual, _ => null
            };
            if (feature.HasValue) features = features.With(feature.Value);
        }
        var special = new Dictionary<string, SpecialFunction>(StringComparer.Ordinal);
        if (Get("runtime", "special") is { } mappings)
            foreach (var (name, value) in mappings.AsObject())
                special[name] = value?.GetValue<string>() switch
                {
                    "require" => SpecialFunction.Require, "error" => SpecialFunction.Error,
                    "assert" => SpecialFunction.Assert, "type" => SpecialFunction.Type,
                    "setmetatable" => SpecialFunction.Setmetatable, _ => SpecialFunction.None
                };
        return new Emmyrc
        {
            SourceSettings=root,
            RuntimeVersion = level,
            ReadOnlyImportedTables = defaults.ReadOnlyImportedTables,
            FormatUseDiff = Get("format","useDiff")?.GetValue<bool>(),
            HoverEnabled = Get("hover","enable")?.GetValue<bool>() ?? true,
            ReferencesEnabled = Get("references","enable")?.GetValue<bool>() ?? true,
            DocumentColorEnabled = Get("documentColor","enable")?.GetValue<bool>() ?? true,
            InlineValuesEnabled = Get("inlineValues","enable")?.GetValue<bool>() ?? true,
            CodeLensEnabled = Get("codeLens","enable")?.GetValue<bool>() ?? true,
            SemanticTokensEnabled = Get("semanticTokens","enable")?.GetValue<bool>() ?? true,
            HintsEnabled = Get("hint","enable")?.GetValue<bool>() ?? true,
            ParamHint = Get("hint","paramHint")?.GetValue<bool>() ?? true,
            LocalHint = Get("hint","localHint")?.GetValue<bool>() ?? true,
            IndexHint = Get("hint","indexHint")?.GetValue<bool>() ?? true,
            MetaCallHint = Get("hint","metaCallHint")?.GetValue<bool>() ?? true,
            EnumParamHint = Get("hint","enumParamHint")?.GetValue<bool>() ?? false,
            OverrideHint = Get("hint","overrideHint")?.GetValue<bool>() ?? true,
            RenderDocumentationMarkup = Get("semanticTokens","renderDocumentationMarkup")?.GetValue<bool>() ?? true,
            AllowContinue = symbols.Contains("continue"),
            ExtraFeatures = features,
            Special = special,
            RequireLikeFunction = List("runtime", "requireLikeFunction"),
            WorkspaceEncoding = Get("workspace", "encoding")?.GetValue<string>() ?? "utf-8",
            Postfix = Get("completion", "postfix")?.GetValue<string>() ?? "@",
            CallSnippet = Get("completion", "callSnippet") is JsonValue snippet && snippet.TryGetValue<bool>(out var enabledSnippet) && enabledSnippet,
            BaseFunctionIncludesName = Get("completion", "baseFunctionIncludesName")?.GetValue<bool>() ?? true,
            CompletionEnabled = Get("completion", "enable")?.GetValue<bool>() ?? true,
            AutoRequire = Get("completion", "autoRequire")?.GetValue<bool>() ?? true,
            AutoRequireNamingConvention = Get("completion", "autoRequireNamingConvention")?.GetValue<string>() ?? "keep",
            AutoRequireFunction = Get("completion", "autoRequireFunction")?.GetValue<string>() ?? "require",
            AutoRequireSeparator = Get("completion", "autoRequireSeparator")?.GetValue<string>() ?? ".",
            StrictTypeCall = Get("strict", "typeCall")?.GetValue<bool>() ?? false,
            MetaOverrideFileDefine = Get("strict", "metaOverrideFileDefine")?.GetValue<bool>() ?? true,
            DocBaseConstMatchBaseType = Get("strict", "docBaseConstMatchBaseType")?.GetValue<bool>() ?? false,
            StrictArrayIndex = Get("strict", "arrayIndex")?.GetValue<bool>() ?? true,
            StrictRequirePath = Get("strict", "requirePath")?.GetValue<bool>() ?? false,
            RequirePattern = List("runtime", "requirePattern", defaults.RequirePattern.ToArray()),
            Extensions = List("runtime", "extensions").Select(s => "." + s.TrimStart('*', '.')).Append(".lua").Distinct().ToArray(),
            DiagnosticsEnabled = Get("diagnostics", "enable")?.GetValue<bool>() ?? true,
            EnableReindex = Get("workspace", "enableReindex")?.GetValue<bool>() ?? false,
            ReindexDuration = Get("workspace", "reindexDuration")?.GetValue<ulong>() ?? 5000,
            DiagnosticInterval = Get("diagnostics", "diagnosticInterval")?.GetValue<ulong>() ?? 500,
            DisabledDiagnostics = disabled, Severities = severity,
            Globals = List("diagnostics", "globals").ToHashSet(StringComparer.Ordinal),
            GlobalsRegex = List("diagnostics", "globalsRegex").ToArray(),
            KnownTags = List("doc", "knownTags").ToHashSet(StringComparer.Ordinal),
            WorkspaceRoots = List("workspace", "workspaceRoots"),
            Library = libraries.Select(e => e.Path).ToArray(),
            LibraryEntries = libraries,
            Packages = Paths("packages"),
            IgnoreDir = List("workspace", "ignoreDir", defaults.IgnoreDir.ToArray()),
            IgnoreGlobs = List("workspace", "ignoreGlobs", defaults.IgnoreGlobs.ToArray()),
            ModuleMap = Get("workspace", "moduleMap")?.AsArray().Select(x => new ModuleMapRule(
                x?["pattern"]?.GetValue<string>() ?? throw new JsonException("moduleMap.pattern"),
                x["replace"]?.GetValue<string>() ?? throw new JsonException("moduleMap.replace"))).ToArray() ?? []
        };
    }
}
