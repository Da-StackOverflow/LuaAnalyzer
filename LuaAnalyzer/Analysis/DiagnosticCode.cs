using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuaAnalyzer.Analysis;

[JsonConverter(typeof(DiagnosticCodeConverter))]
public enum DiagnosticCode
{
	SyntaxError,
	DocSyntaxError,
	TypeNotFound,
	MissingReturn,
	ParamTypeMismatch,
	MissingParameter,
	RedundantParameter,
	UnreachableCode,
	Unused,
	UndefinedGlobal,
	Deprecated,
	AccessInvisible,
	DiscardReturns,
	UndefinedField,
	LocalConstReassign,
	IterVariableReassign,
	DuplicateType,
	RedefinedLocal,
	RedefinedLabel,
	CodeStyleCheck,
	NeedCheckNil,
	AwaitInSync,
	AnnotationUsageError,
	ReturnTypeMismatch,
	MissingReturnValue,
	RedundantReturnValue,
	UndefinedDocParam,
	DuplicateDocField,
	UnknownDocTag,
	MissingFields,
	InjectField,
	CircleDocClass,
	IncompleteSignatureDoc,
	MissingGlobalDoc,
	AssignTypeMismatch,
	DuplicateRequire,
	NonLiteralExpressionsInAssert,
	UnbalancedAssignments,
	UnnecessaryAssert,
	UnnecessaryIf,
	DuplicateSetField,
	DuplicateIndex,
	GenericConstraintMismatch,
	CastTypeMismatch,
	UnresolvedRequire,
	RequireModuleNotVisible,
	EnumValueMismatch,
	PreferredLocalAlias,
	ReadOnly,
	GlobalInNonModule,
	AttributeParamTypeMismatch,
	AttributeMissingParameter,
	AttributeRedundantParameter,
	InvertIf,
	CallNonCallable,
	InconsistentTypeAccessModifier,
	MissingTypeArgument,
	None,
}

public static class DiagnosticCodes
{
	public static           IReadOnlyList<DiagnosticCode>      All { get; } = Array.AsReadOnly(Enum.GetValues<DiagnosticCode>());
	private static readonly string[]                           Names  = All.Select(c => JsonNamingPolicy.KebabCaseLower.ConvertName(c.ToString())).ToArray();
	private static readonly Dictionary<string, DiagnosticCode> ByName = All.ToDictionary(c => Names[(int)c], StringComparer.Ordinal);

	public static string GetName(this DiagnosticCode code)
	{
		return (uint)code < Names.Length ? Names[(int)code] : "none";
	}

	public static DiagnosticCode Parse(string name)
	{
		return name == null ? DiagnosticCode.None : ByName.GetValueOrDefault(name, DiagnosticCode.None);
	}
}

public sealed class DiagnosticCodeConverter : JsonConverter<DiagnosticCode>
{
	public override DiagnosticCode Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
	{
		return DiagnosticCodes.Parse(reader.GetString());
	}

	public override void Write(Utf8JsonWriter writer, DiagnosticCode value, JsonSerializerOptions options)
	{
		writer.WriteStringValue(value.GetName());
	}
}
