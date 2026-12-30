using System.Text.Json.Serialization;

namespace LuaAnalyzer.Lsp;

public sealed class Position
{
    [JsonPropertyName("line")]
    public int Line { get; set; }

    [JsonPropertyName("character")]
    public int Character { get; set; }
}

public sealed class Range
{
    [JsonPropertyName("start")]
    public Position Start { get; set; } = new();

    [JsonPropertyName("end")]
    public Position End { get; set; } = new();
}

public class TextDocumentIdentifier
{
    [JsonPropertyName("uri")]
    public string Uri { get; set; } = "";
}

public sealed class TextDocumentItem
{
    [JsonPropertyName("uri")]
    public string Uri { get; set; } = "";

    [JsonPropertyName("languageId")]
    public string LanguageId { get; set; } = "";

    [JsonPropertyName("version")]
    public int Version { get; set; }

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";
}

public sealed class VersionedTextDocumentIdentifier : TextDocumentIdentifier
{
    [JsonPropertyName("version")]
    public int Version { get; set; }
}

public class TextDocumentPositionParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentIdentifier TextDocument { get; set; } = new();

    [JsonPropertyName("position")]
    public Position Position { get; set; } = new();
}

public sealed class InitializeParams
{
    [JsonPropertyName("rootUri")]
    public string RootUri { get; set; }

    [JsonPropertyName("rootPath")]
    public string RootPath { get; set; }

    [JsonPropertyName("workspaceFolders")]
    public List<WorkspaceFolder> WorkspaceFolders { get; set; }
}

public sealed class WorkspaceFolder
{
    [JsonPropertyName("uri")]
    public string Uri { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";
}

public sealed class CompletionContextDto
{
    [JsonPropertyName("triggerKind")]
    public int TriggerKind { get; set; }

    [JsonPropertyName("triggerCharacter")]
    public string TriggerCharacter { get; set; }
}

public sealed class CompletionParams : TextDocumentPositionParams
{
    [JsonPropertyName("context")]
    public CompletionContextDto Context { get; set; }
}

public sealed class DidOpenTextDocumentParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentItem TextDocument { get; set; } = new();
}

public sealed class DidChangeTextDocumentParams
{
    [JsonPropertyName("textDocument")]
    public VersionedTextDocumentIdentifier TextDocument { get; set; } = new();

    [JsonPropertyName("contentChanges")]
    public List<TextDocumentContentChangeEvent> ContentChanges { get; set; } = [];
}

public sealed class TextDocumentContentChangeEvent
{
    [JsonPropertyName("range")]
    public Range Range { get; set; }

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";
}

public sealed class RenameParams : TextDocumentPositionParams
{
    [JsonPropertyName("newName")]
    public string NewName { get; set; } = "";
}

public sealed class SemanticTokensParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentIdentifier TextDocument { get; set; } = new();
}

public sealed class DocumentSymbolDto
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("kind")]
    public int Kind { get; set; }

    [JsonPropertyName("range")]
    public Range Range { get; set; } = new();

    [JsonPropertyName("selectionRange")]
    public Range SelectionRange { get; set; } = new();

    [JsonPropertyName("children")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<DocumentSymbolDto> Children { get; set; }
}

public sealed class InlayHintDto
{
    [JsonPropertyName("position")]
    public Position Position { get; set; } = new();

    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("kind")]
    public int Kind { get; set; } = 1;

    [JsonPropertyName("paddingLeft")]
    public bool PaddingLeft { get; set; }

    [JsonPropertyName("paddingRight")]
    public bool PaddingRight { get; set; } = true;
}

public sealed class InlayHintParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentIdentifier TextDocument { get; set; } = new();

    [JsonPropertyName("range")]
    public Range Range { get; set; } = new();
}

public sealed class CodeActionParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentIdentifier TextDocument { get; set; } = new();

    [JsonPropertyName("range")]
    public Range Range { get; set; } = new();

    [JsonPropertyName("context")]
    public CodeActionContextDto Context { get; set; } = new();
}

public sealed class CodeActionContextDto
{
    [JsonPropertyName("diagnostics")]
    public List<DiagnosticDto> Diagnostics { get; set; } = [];
}

public sealed class CodeActionDto
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "quickfix";

    [JsonPropertyName("edit")]
    public WorkspaceEditDto Edit { get; set; }
}

public sealed class PrepareRenameParams : TextDocumentPositionParams;

public sealed class SemanticTokensDto
{
    [JsonPropertyName("data")]
    public List<int> Data { get; set; } = [];
}

public sealed class TextEditDto
{
    [JsonPropertyName("range")]
    public Range Range { get; set; } = new();

    [JsonPropertyName("newText")]
    public string NewText { get; set; } = "";
}

public sealed class WorkspaceEditDto
{
    [JsonPropertyName("changes")]
    public Dictionary<string, List<TextEditDto>> Changes { get; set; } = new();
}

public sealed class DidCloseTextDocumentParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentIdentifier TextDocument { get; set; } = new();
}

public sealed class LocationDto
{
    [JsonPropertyName("uri")]
    public string Uri { get; set; } = "";

    [JsonPropertyName("range")]
    public Range Range { get; set; } = new();
}

public sealed class MarkupContent
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "markdown";

    [JsonPropertyName("value")]
    public string Value { get; set; } = "";
}

public sealed class HoverDto
{
    [JsonPropertyName("contents")]
    public MarkupContent Contents { get; set; } = new();

    [JsonPropertyName("range")]
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Range Range { get; set; }
}

public sealed class CompletionItemDto
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("kind")]
    public int Kind { get; set; }

    [JsonPropertyName("detail")]
    public string Detail { get; set; }

    [JsonPropertyName("insertText")]
    public string InsertText { get; set; }
}

public sealed class CompletionListDto
{
    [JsonPropertyName("isIncomplete")]
    public bool IsIncomplete { get; set; }

    [JsonPropertyName("items")]
    public List<CompletionItemDto> Items { get; set; } = [];
}

public sealed class ParameterInformationDto
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("documentation")]
    public object Documentation { get; set; }
}

public sealed class SignatureInformationDto
{
    [JsonPropertyName("documentation")]
    public object Documentation { get; set; }

    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("parameters")]
    public List<ParameterInformationDto> Parameters { get; set; } = [];
}

public sealed class SignatureHelpDto
{
    [JsonPropertyName("signatures")]
    public List<SignatureInformationDto> Signatures { get; set; } = [];

    [JsonPropertyName("activeSignature")]
    public int ActiveSignature { get; set; }

    [JsonPropertyName("activeParameter")]
    public int ActiveParameter { get; set; }
}

public sealed class DiagnosticDto
{
    [JsonPropertyName("data"), JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.Nodes.JsonNode Data { get; set; }
    [JsonPropertyName("range")]
    public Range Range { get; set; } = new();

    [JsonPropertyName("severity")]
    public int Severity { get; set; } = 2;

    [JsonPropertyName("code")]
    public string Code { get; set; }

    [JsonPropertyName("source")]
    public string Source { get; set; } = "EmmyLua";

    [JsonPropertyName("tags")]
    public int[] Tags { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";
}

public sealed class PublishDiagnosticsParams
{
    [JsonPropertyName("version")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Version { get; set; }

    [JsonPropertyName("uri")]
    public string Uri { get; set; } = "";

    [JsonPropertyName("diagnostics")]
    public List<DiagnosticDto> Diagnostics { get; set; } = [];
}
