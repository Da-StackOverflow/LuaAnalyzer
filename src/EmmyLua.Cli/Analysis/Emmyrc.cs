using System.Text.RegularExpressions;
using EmmyLua.Parser;

namespace EmmyLua.Analysis;

/// <summary>
/// Built-in defaults taken from SanGuo LuaScripts/.emmyrc.json so each project
/// does not need its own config file.
/// </summary>
public sealed class Emmyrc
{
    public static Emmyrc Default { get; } = CreateDefault();

    public LuaLanguageLevel RuntimeVersion { get; init; } = LuaLanguageLevel.Lua53;
    public IReadOnlyList<string> RequirePattern { get; init; } = ["?.lua", "?/init.lua"];
    public IReadOnlyList<string> Extensions { get; init; } = [".lua"];
    public IReadOnlyList<string> WorkspaceRoots { get; init; } = ["Editor", "GameScripts", "Protos", "Simulation", "Configs"];
    public IReadOnlyList<string> Library { get; init; } = ["../Packages/com.FantasyEngine.Unity/Lua"];
    public IReadOnlyList<ModuleMapRule> ModuleMap { get; init; } = [];
    public IReadOnlyList<string> IgnoreDir { get; init; } = [".svn", ".idea", "_tmp_req", "Configs_CN"];
    public IReadOnlyList<string> IgnoreGlobs { get; init; } = ["**/*.meta", "**/.svn/**", "**/GameDataManager.lua", "**/Cfg.lua", "**/GameUIConfigs.lua"];
    public IReadOnlySet<string> DisabledDiagnostics { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public IReadOnlySet<string> Globals { get; init; } = new HashSet<string>(StringComparer.Ordinal);
    public IReadOnlyList<string> PrivateName { get; init; } = ["m_*", "_*"];
    public string Encoding { get; init; } = "utf-8";

    public ParserConfig CreateParserConfig() => new(RuntimeVersion);

    public bool IsDiagnosticEnabled(string code) => !DisabledDiagnostics.Contains(code);

    public bool IsGlobal(string name) => Globals.Contains(name);

    public string ApplyModuleMap(string relativeModulePath)
    {
        var path = relativeModulePath.Replace('\\', '/').Trim('/');
        foreach (var rule in ModuleMap)
        {
            var match = rule.Pattern.Match(path);
            if (!match.Success)
                continue;
            return rule.Pattern.Replace(path, rule.Replace);
        }

        return path;
    }

    public bool ShouldIgnore(string fullPath)
    {
        var normalized = fullPath.Replace('\\', '/');
        foreach (var dir in IgnoreDir)
        {
            if (normalized.Contains("/" + dir + "/", StringComparison.OrdinalIgnoreCase)
                || normalized.EndsWith("/" + dir, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        foreach (var glob in IgnoreGlobs)
        {
            if (GlobMatch(normalized, glob))
                return true;
        }

        return false;
    }

    private static Emmyrc CreateDefault() => new()
    {
        RuntimeVersion = LuaLanguageLevel.Lua53,
        RequirePattern = ["?.lua", "?/init.lua"],
        Extensions = [".lua"],
        WorkspaceRoots = ["Editor", "GameScripts", "Protos", "Simulation", "Configs"],
        Library = ["../Packages/com.FantasyEngine.Unity/Lua"],
        ModuleMap =
        [
            new ModuleMapRule("^GameScripts/(.*)$", "$1"),
            new ModuleMapRule("^Protos/(.*)$", "$1"),
            new ModuleMapRule("^Editor/(.*)$", "$1"),
        ],
        IgnoreDir = [".svn", ".idea", "_tmp_req", "Configs_CN"],
        IgnoreGlobs = ["**/*.meta", "**/.svn/**", "**/GameDataManager.lua", "**/Cfg.lua", "**/GameUIConfigs.lua"],
        DisabledDiagnostics = new HashSet<string>(StringComparer.Ordinal)
        {
            "undefined-global",
            "undefined-field",
            "missing-parameter",
            "redundant-parameter",
            "param-type-mismatch",
            "assign-type-mismatch",
            "need-check-nil",
            "call-non-callable",
            "unnecessary-if",
            "unused",
            "deprecated",
            "inject-field",
            "missing-fields",
            "type-not-found",
            "doc-syntax-error",
            "undefined-doc-param",
            "annotation-usage-error",
            "duplicate-require",
            "unresolved-require",
            "await-in-sync",
        },
        Globals = new HashSet<string>(StringComparer.Ordinal) { "CS", "typeof" },
        PrivateName = ["m_*", "_*"],
        Encoding = "utf-8",
    };

    private static bool GlobMatch(string path, string glob)
    {
        var pattern = "^" + Regex.Escape(glob)
            .Replace(@"\*\*", "§DOUBLE§")
            .Replace(@"\*", "[^/]*")
            .Replace("§DOUBLE§", ".*")
            + "$";
        return Regex.IsMatch(path, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}

public sealed class ModuleMapRule
{
    public Regex Pattern { get; }
    public string Replace { get; }

    public ModuleMapRule(string pattern, string replace)
    {
        Pattern = new Regex(pattern, RegexOptions.CultureInvariant);
        Replace = replace;
    }
}
