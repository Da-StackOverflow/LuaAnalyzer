using System.Text.Json;

namespace LuaAnalyzer.Analysis;

// VS Code provides the folders. All analyzer settings are compiled into the server.
internal static class EditorConfig
{
	internal static IReadOnlyList<DiagnosticCode> DisabledDiagnostics { get; } = Array.AsReadOnly<DiagnosticCode>(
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
	]);

	internal static Emmyrc Create()
	{
		var settings = new
		{
			codeLens = new
			{
				enable = true
			},
			completion = new
			{
				enable                      = true,
				autoRequire                 = true,
				autoRequireFunction         = "require",
				autoRequireNamingConvention = "keep",
				autoRequireSeparator        = "/",
				callSnippet                 = false,
				postfix                     = "@",
				baseFunctionIncludesName    = true,
			},
			diagnostics = new
			{
				enable = true,
				disable = DisabledDiagnostics,
				globals = new[]
				{
					"CS",
					"typeof"
				},
				diagnosticInterval = 500,
			},
			doc = new
			{
				privateName = new[]
				{
					"m_*",
					"_*"
				},
				syntax = "md"
			},
			documentColor = new
			{
				enable = true
			},
			hint = new
			{
				enable        = true,
				paramHint     = true,
				indexHint     = true,
				localHint     = false,
				overrideHint  = true,
				metaCallHint  = true,
				enumParamHint = false,
			},
			hover = new
			{
				enable       = true,
				customDetail = 255
			},
			inlineValues = new
			{
				enable = true
			},
			references = new
			{
				enable            = true,
				fuzzySearch       = true,
				shortStringSearch = false
			},
			runtime = new
			{
				version = "Lua5.3",
				extensions = new[]
				{
					".lua"
				},
				requirePattern = new[]
				{
					"?.lua",
					"?/init.lua"
				},
				special = new
				{
					setmetatable = "setmetatable"
				},
			},
			semanticTokens = new
			{
				enable                    = true,
				renderDocumentationMarkup = true
			},
			signature = new
			{
				detailSignatureHelper = true
			},
			strict = new
			{
				requirePath               = false,
				typeCall                  = false,
				arrayIndex                = true,
				metaOverrideFileDefine    = true,
				docBaseConstMatchBaseType = false,
				requireExportGlobal       = false,
			},
			workspace = new
			{
				moduleMap = new[]
				{
					new
					{
						pattern = "^GameScripts/(.*)$", replace = "$1"
					},
					new
					{
						pattern = "^Protos/(.*)$",
						replace = "$1"
					},
					new
					{
						pattern = "^Editor/(.*)$",
						replace = "$1"
					},
				},
				ignoreDir = new[]
				{
					".svn",
					".idea",
					"_tmp_req",
					"Configs_CN",
					".git"
				},
				ignoreGlobs = new[]
				{
					"**/*.meta",
					"**/.svn/**",
					"**/GameDataManager.lua",
					"**/Cfg.lua",
					"**/GameUIConfigs.lua"
				},
				preloadFileSize = 0,
				encoding        = "utf-8",
				reindexDuration = 5000,
				enableReindex   = false,
			},
		};

		return ProjectConfig.Parse(JsonSerializer.Serialize(settings));
	}
}
