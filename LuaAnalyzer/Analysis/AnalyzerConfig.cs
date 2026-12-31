using System.Text.RegularExpressions;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public sealed class AnalyzerConfig
{
	// Lua 协议 ID 表名，留空关闭跨语言定义跳转。
	public string LuaJumpProtoId { get; init; } = "NetProtoID";

	private static readonly DiagnosticCode[] DisabledCodes =
	[
		DiagnosticCode.UndefinedGlobal,
		DiagnosticCode.UndefinedField,
		DiagnosticCode.MissingParameter,
		DiagnosticCode.RedundantParameter,
		DiagnosticCode.ParamTypeMismatch,
		DiagnosticCode.AssignTypeMismatch,
		DiagnosticCode.NeedCheckNil,
		DiagnosticCode.CallNonCallable,
		DiagnosticCode.UnnecessaryIf,
		DiagnosticCode.Unused,
		DiagnosticCode.Deprecated,
		DiagnosticCode.InjectField,
		DiagnosticCode.MissingFields,
		DiagnosticCode.TypeNotFound,
		DiagnosticCode.DocSyntaxError,
		DiagnosticCode.UndefinedDocParam,
		DiagnosticCode.AnnotationUsageError,
		DiagnosticCode.DuplicateRequire,
		DiagnosticCode.UnresolvedRequire,
		DiagnosticCode.AwaitInSync,
	];

	// VS Code 工作区直接使用强类型配置，未覆盖的选项沿用属性初始值。
	private const LuaLanguageLevel EditorLevel = LuaLanguageLevel.Lua53;

	public static AnalyzerConfig Editor { get; } = new()
	{
		RuntimeVersion         = EditorLevel,
		ReadOnlyImportedTables = false,
		StrictArrayIndex       = true,
		LocalHint              = false,
		AutoRequireSeparator   = "/",
		Extensions             = [".lua", ".lua.txt"],
		DisabledDiagnostics = AnalyzerDefaults(EditorLevel).DisabledDiagnostics
														   .Concat(DisabledCodes.Select(code => code.GetName())).ToHashSet(StringComparer.Ordinal),
		Globals     = new HashSet<string>(StringComparer.Ordinal) { "CS", "typeof" },
		IgnoreDir   = [".svn", ".idea", "_tmp_req", ".git"],
		IgnoreGlobs = ["**/*.meta", "**/.svn/**"],
	};

	internal System.Text.Json.Nodes.JsonObject SourceSettings { get; init; }

	// The original standalone API treated imported tables as read-only. Project analysis checks only new fields.
	public bool  ReadOnlyImportedTables    { get; init; } = true;
	public bool  StrictTypeCall            { get; init; }
	public bool  MetaOverrideFileDefine    { get; init; } = true;
	public bool  DocBaseConstMatchBaseType { get; init; }
	public bool  StrictArrayIndex          { get; init; }
	public bool? FormatUseDiff             { get; init; }
	public bool  HoverEnabled              { get; init; } = true;
	public bool  ReferencesEnabled         { get; init; } = true;
	public bool  DocumentColorEnabled      { get; init; } = true;
	public bool  InlineValuesEnabled       { get; init; } = true;
	public bool  CodeLensEnabled           { get; init; } = true;
	public bool  SemanticTokensEnabled     { get; init; } = true;
	public bool  HintsEnabled              { get; init; } = true;
	public bool  ParamHint                 { get; init; } = true;
	public bool  LocalHint                 { get; init; } = true;
	public bool  IndexHint                 { get; init; } = true;
	public bool  MetaCallHint              { get; init; } = true;
	public bool  EnumParamHint             { get; init; }
	public bool  OverrideHint              { get; init; } = true;
	public bool  RenderDocumentationMarkup { get; init; } = true;

	public IReadOnlyDictionary<string, DiagnosticSeverity> Severities { get; init; }
		= new Dictionary<string, DiagnosticSeverity>(StringComparer.Ordinal);

	public DiagnosticSeverity GetSeverity(DiagnosticCode code)
	{
		return GetSeverity(code.GetName());
	}

	public DiagnosticSeverity GetSeverity(string code)
	{
		if (Severities.TryGetValue(code, out var severity) && Enum.IsDefined(severity))
		{
			return severity;
		}

		return DiagnosticCodes.Parse(code) switch
		{
			DiagnosticCode.SyntaxError or DiagnosticCode.DocSyntaxError or DiagnosticCode.UndefinedGlobal or DiagnosticCode.LocalConstReassign
				or DiagnosticCode.AnnotationUsageError or DiagnosticCode.IterVariableReassign => DiagnosticSeverity.Error,
			DiagnosticCode.UnreachableCode or DiagnosticCode.Unused or DiagnosticCode.Deprecated or DiagnosticCode.RedefinedLocal
				or DiagnosticCode.DuplicateRequire or DiagnosticCode.PreferredLocalAlias => DiagnosticSeverity.Hint,
			_ => DiagnosticSeverity.Warning,
		};
	}

	public static AnalyzerConfig AnalyzerDefaults(LuaLanguageLevel level)
	{
		var disabled = new HashSet<DiagnosticCode>()
		{
			DiagnosticCode.CodeStyleCheck, DiagnosticCode.IncompleteSignatureDoc, DiagnosticCode.MissingGlobalDoc,
			DiagnosticCode.UnknownDocTag, DiagnosticCode.NonLiteralExpressionsInAssert,
		};
		if (level < LuaLanguageLevel.Lua55)
		{
			disabled.Add(DiagnosticCode.IterVariableReassign);
		}

		return new() { RuntimeVersion = level, ReadOnlyImportedTables = false, DisabledDiagnostics = disabled.Select(code => code.GetName()).ToHashSet(StringComparer.Ordinal), StrictArrayIndex = true, };
	}

	public        IReadOnlySet<string> KnownTags { get; init; } = new HashSet<string>(StringComparer.Ordinal);
	public static AnalyzerConfig       Default   { get; }       = CreateDefault();

	private LuaLanguageLevel _version = LuaLanguageLevel.Lua53;

	public LuaLanguageLevel RuntimeVersion
	{
		get => _version;
		init => _version = value;
	}

	public bool LoadStandardLibrary { get; private set; } = true;

	public AnalyzerConfig WithStandardLibrary(bool enabled)
	{
		var copy = (AnalyzerConfig)MemberwiseClone();
		copy.LoadStandardLibrary = enabled;
		return copy;
	}

	internal AnalyzerConfig WithVersion(LuaLanguageLevel version)
	{
		var copy = (AnalyzerConfig)MemberwiseClone();
		copy._version = version;
		return copy;
	}

	public IReadOnlyList<string>        RequirePattern      { get; init; } = ["?.lua", "?/init.lua",];
	public IReadOnlyList<string>        Extensions          { get; init; } = [".lua", ".lua.txt",];
	public IReadOnlyList<string>        WorkspaceRoots      { get; init; } = [];
	public IReadOnlyList<string>        Library             { get; init; } = [];
	public IReadOnlyList<ModuleMapRule> ModuleMap           { get; init; } = [];
	public IReadOnlyList<string>        IgnoreDir           { get; init; } = [".svn", ".idea", ".vscode", ".vs",];
	public IReadOnlyList<string>        IgnoreGlobs         { get; init; } = ["**/*.meta", "**/.svn/**",];
	public IReadOnlySet<string>         DisabledDiagnostics { get; init; } = new HashSet<string>(StringComparer.Ordinal);
	public IReadOnlySet<string>         Globals             { get; init; } = new HashSet<string>(StringComparer.Ordinal);
	public IReadOnlyList<string>        PrivateName         { get; init; } = ["m_*", "_*",];
	public string                       Encoding            { get; init; } = "utf-8";

	public bool                                         StrictRequirePath   { get; init; }
	public bool                                         AllowContinue       { get; init; }
	public bool                                         DiagnosticsEnabled  { get; init; } = true;
	public IReadOnlyList<string>                        RequireLikeFunction { get; init; } = [];
	public IReadOnlyDictionary<string, SpecialFunction> Special             { get; init; } = new Dictionary<string, SpecialFunction>();
	public LuaFeaturesSet                               ExtraFeatures       { get; init; }

	public string WorkspaceEncoding
	{
		get => Encoding;
		init => Encoding = value;
	}

	public sealed record PathEntry(string Path, string[] IgnoreDir, string[] IgnoreGlobs);

	public IReadOnlyList<PathEntry> LibraryEntries              { get; init; } = [];
	public IReadOnlyList<PathEntry> Packages                    { get; init; } = [];
	public string                   Postfix                     { get; init; } = "@";
	public bool                     CallSnippet                 { get; init; }
	public bool                     BaseFunctionIncludesName    { get; init; } = true;
	public bool                     CompletionEnabled           { get; init; } = true;
	public bool                     AutoRequire                 { get; init; } = true;
	public string                   AutoRequireNamingConvention { get; init; } = "keep";
	public string                   AutoRequireFunction         { get; init; } = "require";
	public string                   AutoRequireSeparator        { get; init; } = ".";

	public ParserConfig CreateParserConfig()
	{
		var aliases = new Dictionary<string, SpecialFunction>(StringComparer.Ordinal);
		foreach (var (name, kind) in Special)

		{
			if (kind != SpecialFunction.None)
			{
				aliases[name] = kind;
			}
		}

		foreach (var name in RequireLikeFunction)
		{
			aliases[name] = SpecialFunction.Require;
		}

		return new(RuntimeVersion, AllowContinue ? ExtraFeatures.With(LuaFeatures.Continue) : ExtraFeatures,
			specialLike: aliases);
	}

	private IReadOnlySet<string> _fileEnabled, _fileDisabled;

	public  bool  EnableReindex      { get; init; }
	public  ulong ReindexDuration    { get; init; } = 5000;
	public  ulong DiagnosticInterval { get; init; } = 500;
	private bool  _metaFile;

	internal AnalyzerConfig ForDiagnosticFile(IReadOnlySet<string> enabled, IReadOnlySet<string> disabled, bool metaFile)
	{
		if (!metaFile && enabled.Count == 0 && disabled.Count == 0)
		{
			return this;
		}

		var copy = (AnalyzerConfig)MemberwiseClone();
		copy._metaFile     = metaFile;
		copy._fileEnabled  = enabled;
		copy._fileDisabled = disabled;
		return copy;
	}

	private string _onlyDiagnostic;

	public AnalyzerConfig WithOnlyDiagnostic(DiagnosticCode code)
	{
		var copy = (AnalyzerConfig)MemberwiseClone();
		copy._onlyDiagnostic = code.GetName();
		return copy;
	}

	public bool IsDiagnosticEnabled(DiagnosticCode code)
	{
		return IsDiagnosticEnabled(code.GetName());
	}

	public bool IsDiagnosticEnabled(string code)
	{
		return DiagnosticsEnabled && (_onlyDiagnostic == null || _onlyDiagnostic == code) && (_fileEnabled?.Contains(code) == true ||
			(!_metaFile && _fileDisabled?.Contains(code) != true && (_onlyDiagnostic == code || !DisabledDiagnostics.Contains(code))));
	}

	private readonly List<Regex> _globalPatterns = [];
	private readonly string[]    _globalSources  = [];

	public IReadOnlyList<string> GlobalsRegex
	{
		get => _globalSources;
		init
		{
			_globalSources = value?.ToArray() ?? [];
			foreach (var pattern in _globalSources)
			{
				try
				{
					_globalPatterns.Add(new(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant));
				}
				catch (ArgumentException)
				{
					/* Ignore malformed expressions independently. */
				}
				catch (NotSupportedException)
				{
					/* Unsupported by the non-backtracking engine. */
				}
			}
		}
	}

	public bool IsGlobal(string name)
	{
		return Globals.Contains(name) || _globalPatterns.Any(re => re.IsMatch(name));
	}

	public string ApplyModuleMap(string relativeModulePath)
	{
		var path = relativeModulePath.Replace('\\', '/').Trim('/');
		foreach (var rule in ModuleMap)
		{
			var match = rule.Pattern.Match(path);
			if (!match.Success)
			{
				continue;
			}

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
			{
				return true;
			}
		}

		foreach (var glob in IgnoreGlobs)
		{
			if (GlobMatch(normalized, glob))
			{
				return true;
			}
		}

		return false;
	}

	private static AnalyzerConfig CreateDefault()
	{
		return new()
		{
			RuntimeVersion = LuaLanguageLevel.Lua53,
			RequirePattern = ["?.lua", "?/init.lua",],
			Extensions     = [".lua", ".lua.txt",],
			WorkspaceRoots = [],
			Library        = [],
			ModuleMap      = [],
			IgnoreDir      = [".svn", ".idea", ".vscode", ".vs",],
			IgnoreGlobs    = [],
			DisabledDiagnostics = DisabledCodes.Concat([
				DiagnosticCode.InvertIf,
				DiagnosticCode.PreferredLocalAlias,
				DiagnosticCode.NonLiteralExpressionsInAssert,
			]).Select(code => code.GetName()).ToHashSet(StringComparer.Ordinal),
			Globals     = new HashSet<string>(StringComparer.Ordinal) { "CS", "typeof", },
			PrivateName = ["m_*", "_*",],
			Encoding    = "utf-8",
		};
	}

	internal static bool GlobMatch(string path, string glob)
	{
		var pattern = "^" + Regex.Escape(glob)
								 .Replace(@"\*\*",    "§DOUBLE§")
								 .Replace(@"\*",      "[^/]*")
								 .Replace("§DOUBLE§", ".*")
			+ "$";
		return Regex.IsMatch(path, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
	}
}

public sealed class ModuleMapRule
{
	public Regex  Pattern { get; }
	public string Replace { get; }

	public ModuleMapRule(string pattern, string replace)
	{
		Pattern = new(pattern, RegexOptions.CultureInvariant);
		Replace = replace;
	}
}
