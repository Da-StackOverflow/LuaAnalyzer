using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public static class ProjectConfig
{
    public static string Find(string root) => new[] { ".emmyrc.json", ".emmyrc.jsonc", ".emmyrc" }
        .Select(name => Path.Combine(root, name)).FirstOrDefault(File.Exists);

    public static Emmyrc Load(string root) => Find(root) is string file ? Parse(File.ReadAllText(file)) : null;

    public static Emmyrc Load(string root, JsonObject settings)
    {
        var file = Find(root);
        var data = file == null ? new JsonObject() : JsonNode.Parse(File.ReadAllText(file),
            documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject
            ?? throw new JsonException("Expected a configuration object.");
        foreach (var (key, value) in settings)
        {
            if (value is JsonObject section && data[key] is JsonObject existing)
            {
                foreach (var (field, item) in section) existing[field] = item?.DeepClone();
            }
            else data[key] = value?.DeepClone();
        }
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
        disabled.UnionWith(List("diagnostics", "disable"));
        disabled.ExceptWith(List("diagnostics", "enables"));
        var severity = new Dictionary<string, DiagnosticSeverity>();
        foreach (var (key, node) in Get("diagnostics", "severity")?.AsObject() ?? new JsonObject())
        {
            if (!Enum.TryParse<DiagnosticSeverity>(node?.GetValue<string>(), true, out var value) || !Enum.IsDefined(value))
                throw new JsonException("Invalid severity for " + key);
            severity[key] = value;
        }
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
            RuntimeVersion = level,
            HintsEnabled = Get("hint","enable")?.GetValue<bool>() ?? true,
            ParamHint = Get("hint","paramHint")?.GetValue<bool>() ?? true,
            LocalHint = Get("hint","localHint")?.GetValue<bool>() ?? true,
            IndexHint = Get("hint","indexHint")?.GetValue<bool>() ?? true,
            MetaCallHint = Get("hint","metaCallHint")?.GetValue<bool>() ?? true,
            EnumParamHint = Get("hint","enumParamHint")?.GetValue<bool>() ?? false,
            OverrideHint = Get("hint","overrideHint")?.GetValue<bool>() ?? true,
            RenderDocumentationMarkup = Get("semanticTokens","renderDocumentationMarkup")?.GetValue<bool>() ?? true,
            AllowContinue = List("runtime", "nonstandardSymbol").Contains("continue"),
            RequirePattern = List("runtime", "requirePattern", defaults.RequirePattern.ToArray()),
            Extensions = List("runtime", "extensions").Select(s => "." + s.TrimStart('*', '.')).Append(".lua").Distinct().ToArray(),
            DiagnosticsEnabled = Get("diagnostics", "enable")?.GetValue<bool>() ?? true,
            DisabledDiagnostics = disabled, Severities = severity,
            Globals = List("diagnostics", "globals").ToHashSet(StringComparer.Ordinal),
            GlobalsRegex = List("diagnostics", "globalsRegex").ToArray(),
            KnownTags = List("doc", "knownTags").ToHashSet(StringComparer.Ordinal),
            WorkspaceRoots = List("workspace", "workspaceRoots"),
            Library = Get("workspace", "library")?.AsArray().Select(x => (x is JsonObject ? x["path"] : x)?.GetValue<string>() ?? throw new JsonException("library.path")).ToArray() ?? [],
            IgnoreDir = List("workspace", "ignoreDir", defaults.IgnoreDir.ToArray()),
            IgnoreGlobs = List("workspace", "ignoreGlobs", defaults.IgnoreGlobs.ToArray()),
            ModuleMap = Get("workspace", "moduleMap")?.AsArray().Select(x => new ModuleMapRule(
                x?["pattern"]?.GetValue<string>() ?? throw new JsonException("moduleMap.pattern"),
                x["replace"]?.GetValue<string>() ?? throw new JsonException("moduleMap.replace"))).ToArray() ?? []
        };
    }
}
