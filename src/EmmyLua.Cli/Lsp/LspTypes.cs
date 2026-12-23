using System.Text.Json.Serialization;

namespace EmmyLua.Lsp;

internal sealed class Position
{
    [JsonPropertyName("line")]
    public int Line { get; set; }

    [JsonPropertyName("character")]
    public int Character { get; set; }
}

internal sealed class Range
{
    [JsonPropertyName("start")]
    public Position Start { get; set; } = new();

    [JsonPropertyName("end")]
    public Position End { get; set; } = new();
}

internal class TextDocumentIdentifier
{
    [JsonPropertyName("uri")]
    public string Uri { get; set; } = "";
}

internal sealed class TextDocumentItem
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

internal sealed class VersionedTextDocumentIdentifier : TextDocumentIdentifier
{
    [JsonPropertyName("version")]
    public int Version { get; set; }
}

internal class TextDocumentPositionParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentIdentifier TextDocument { get; set; } = new();

    [JsonPropertyName("position")]
    public Position Position { get; set; } = new();
}

internal sealed class InitializeParams
{
    [JsonPropertyName("rootUri")]
    public string? RootUri { get; set; }

    [JsonPropertyName("rootPath")]
    public string? RootPath { get; set; }

    [JsonPropertyName("workspaceFolders")]
    public List<WorkspaceFolder>? WorkspaceFolders { get; set; }
}

internal sealed class WorkspaceFolder
{
    [JsonPropertyName("uri")]
    public string Uri { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";
}

internal sealed class CompletionContextDto
{
    [JsonPropertyName("triggerKind")]
    public int TriggerKind { get; set; }

    [JsonPropertyName("triggerCharacter")]
    public string? TriggerCharacter { get; set; }
}

internal sealed class CompletionParams : TextDocumentPositionParams
{
    [JsonPropertyName("context")]
    public CompletionContextDto? Context { get; set; }
}

internal sealed class DidOpenTextDocumentParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentItem TextDocument { get; set; } = new();
}

internal sealed class DidChangeTextDocumentParams
{
    [JsonPropertyName("textDocument")]
    public VersionedTextDocumentIdentifier TextDocument { get; set; } = new();

    [JsonPropertyName("contentChanges")]
    public List<TextDocumentContentChangeEvent> ContentChanges { get; set; } = [];
}

internal sealed class TextDocumentContentChangeEvent
{
    [JsonPropertyName("range")]
    public Range? Range { get; set; }

    [JsonPropertyName("text")]
    public string Text { get; set; } = "";
}

internal sealed class RenameParams : TextDocumentPositionParams
{
    [JsonPropertyName("newName")]
    public string NewName { get; set; } = "";
}

internal sealed class SemanticTokensParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentIdentifier TextDocument { get; set; } = new();
}

internal sealed class DocumentSymbolDto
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
    public List<DocumentSymbolDto>? Children { get; set; }
}

internal sealed class InlayHintDto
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

internal sealed class InlayHintParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentIdentifier TextDocument { get; set; } = new();

    [JsonPropertyName("range")]
    public Range Range { get; set; } = new();
}

internal sealed class CodeActionParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentIdentifier TextDocument { get; set; } = new();

    [JsonPropertyName("range")]
    public Range Range { get; set; } = new();

    [JsonPropertyName("context")]
    public CodeActionContextDto Context { get; set; } = new();
}

internal sealed class CodeActionContextDto
{
    [JsonPropertyName("diagnostics")]
    public List<DiagnosticDto> Diagnostics { get; set; } = [];
}

internal sealed class CodeActionDto
{
    [JsonPropertyName("title")]
    public string Title { get; set; } = "";

    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "quickfix";

    [JsonPropertyName("edit")]
    public WorkspaceEditDto? Edit { get; set; }
}

internal sealed class PrepareRenameParams : TextDocumentPositionParams;

internal sealed class SemanticTokensDto
{
    [JsonPropertyName("data")]
    public List<int> Data { get; set; } = [];
}

internal sealed class TextEditDto
{
    [JsonPropertyName("range")]
    public Range Range { get; set; } = new();

    [JsonPropertyName("newText")]
    public string NewText { get; set; } = "";
}

internal sealed class WorkspaceEditDto
{
    [JsonPropertyName("changes")]
    public Dictionary<string, List<TextEditDto>> Changes { get; set; } = new();
}

internal sealed class DidCloseTextDocumentParams
{
    [JsonPropertyName("textDocument")]
    public TextDocumentIdentifier TextDocument { get; set; } = new();
}

internal sealed class LocationDto
{
    [JsonPropertyName("uri")]
    public string Uri { get; set; } = "";

    [JsonPropertyName("range")]
    public Range Range { get; set; } = new();
}

internal sealed class MarkupContent
{
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "markdown";

    [JsonPropertyName("value")]
    public string Value { get; set; } = "";
}

internal sealed class HoverDto
{
    [JsonPropertyName("contents")]
    public MarkupContent Contents { get; set; } = new();

    [JsonPropertyName("range")]
    public Range? Range { get; set; }
}

internal sealed class CompletionItemDto
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("kind")]
    public int Kind { get; set; }

    [JsonPropertyName("detail")]
    public string? Detail { get; set; }

    [JsonPropertyName("insertText")]
    public string? InsertText { get; set; }
}

internal sealed class CompletionListDto
{
    [JsonPropertyName("isIncomplete")]
    public bool IsIncomplete { get; set; }

    [JsonPropertyName("items")]
    public List<CompletionItemDto> Items { get; set; } = [];
}

internal sealed class ParameterInformationDto
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("documentation")]
    public string? Documentation { get; set; }
}

internal sealed class SignatureInformationDto
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = "";

    [JsonPropertyName("parameters")]
    public List<ParameterInformationDto> Parameters { get; set; } = [];
}

internal sealed class SignatureHelpDto
{
    [JsonPropertyName("signatures")]
    public List<SignatureInformationDto> Signatures { get; set; } = [];

    [JsonPropertyName("activeSignature")]
    public int ActiveSignature { get; set; }

    [JsonPropertyName("activeParameter")]
    public int ActiveParameter { get; set; }
}

internal sealed class DiagnosticDto
{
    [JsonPropertyName("range")]
    public Range Range { get; set; } = new();

    [JsonPropertyName("severity")]
    public int Severity { get; set; } = 2;

    [JsonPropertyName("code")]
    public string? Code { get; set; }

    [JsonPropertyName("source")]
    public string Source { get; set; } = "emmylua";

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";
}

internal sealed class PublishDiagnosticsParams
{
    [JsonPropertyName("uri")]
    public string Uri { get; set; } = "";

    [JsonPropertyName("diagnostics")]
    public List<DiagnosticDto> Diagnostics { get; set; } = [];
}
