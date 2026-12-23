using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Lsp;

public sealed class LspServer
{
    private LanguageService _service;
    private readonly Dictionary<string, string> _openDocs = new(StringComparer.OrdinalIgnoreCase);
    private bool _shutdown;
    private Stream _output;

    public static readonly string[] TokenTypes =
    [
        "namespace", "class", "enum", "interface", "type", "parameter", "variable",
        "property", "function", "keyword", "comment", "string", "number", "operator", "macro",
    ];

    public async Task RunAsync(Stream input, Stream output, CancellationToken ct = default)
    {
        _output = output;
        while (!ct.IsCancellationRequested)
        {
            var raw = await LspIo.ReadMessageAsync(input, ct).ConfigureAwait(false);
            if (raw is null)
            {
                break;
            }

            RpcMessage msg;
            try
            {
                msg = JsonSerializer.Deserialize<RpcMessage>(raw, LspJson.Options);
            }
            catch (Exception)
            {
                continue;
            }

            if (msg?.Method is null)
            {
                continue;
            }

            if (msg.Id is null)
            {
                HandleNotification(msg);
                continue;
            }

            var response = HandleRequest(msg);
            await LspIo.WriteMessageAsync(output, response, ct).ConfigureAwait(false);
            if (_shutdown && msg.Method == "exit")
            {
                break;
            }
        }
    }

    private RpcMessage HandleRequest(RpcMessage msg)
    {
        try
        {
            JsonNode result = msg.Method switch
            {
                "initialize" => Initialize(msg.Params),
                "textDocument/completion" => Completion(msg.Params),
                "textDocument/definition" => Definition(msg.Params),
                "textDocument/hover" => Hover(msg.Params),
                "textDocument/signatureHelp" => Signature(msg.Params),
                "textDocument/references" => References(msg.Params),
                "textDocument/rename" => Rename(msg.Params),
                "textDocument/semanticTokens/full" => SemanticTokens(msg.Params),
                "textDocument/documentSymbol" => DocumentSymbol(msg.Params),
                "textDocument/inlayHint" => InlayHint(msg.Params),
                "textDocument/codeAction" => CodeAction(msg.Params),
                "textDocument/prepareRename" => PrepareRename(msg.Params),
                "shutdown" => Shutdown(),
                _ => null,
            };
            return Ok(msg.Id, result);
        }
        catch (Exception ex)
        {
            return new()
            {
                JsonRpc = "2.0",
                Id      = msg.Id,
                Error   = new() { Code = -32603, Message = ex.Message },
            };
        }
    }

    private void HandleNotification(RpcMessage msg)
    {
        switch (msg.Method)
        {
            case "initialized":
                break;
            case "textDocument/didOpen":
                DidOpen(msg.Params);
                break;
            case "textDocument/didChange":
                DidChange(msg.Params);
                break;
            case "textDocument/didClose":
                DidClose(msg.Params);
                break;
            case "exit":
                _shutdown = true;
                break;
        }
    }

    private JsonNode Initialize(JsonNode @params)
    {
        var init = @params.Deserialize<InitializeParams>(LspJson.Options) ?? new InitializeParams();
        var folderUri = init.WorkspaceFolders?.FirstOrDefault()?.Uri;
        var root = UriToPath(init.RootUri)
                   ?? init.RootPath
                   ?? UriToPath(folderUri)
                   ?? Directory.GetCurrentDirectory();
        var luaRoot = GuessLuaRoot(root);
        try
        {
            _service = LanguageService.FromProject(luaRoot);
        }
        catch (Exception)
        {
            var ws = new Workspace([luaRoot]);
            if (Directory.Exists(luaRoot))
            {
                ws.AddDirectory(luaRoot);
            }

            ws.Analyze();
            _service = new(ws);
        }

        return JsonNode.Parse("""
            {
              "capabilities": {
                "textDocumentSync": { "openClose": true, "change": 2 },
                "completionProvider": { "triggerCharacters": [".", ":", "@", "\""] },
                "hoverProvider": true,
                "definitionProvider": true,
                "referencesProvider": true,
                "renameProvider": { "prepareProvider": true },
                "documentSymbolProvider": true,
                "codeActionProvider": true,
                "inlayHintProvider": true,
                "signatureHelpProvider": { "triggerCharacters": ["(", ","] },
                "semanticTokensProvider": {
                  "legend": {
                    "tokenTypes": ["namespace","class","enum","interface","type","parameter","variable","property","function","keyword","comment","string","number","operator","macro"],
                    "tokenModifiers": ["declaration","definition","readonly","static","deprecated","defaultLibrary"]
                  },
                  "full": true,
                  "range": false
                }
              },
              "serverInfo": { "name": "emmylua-cs", "version": "0.2.0" }
            }
            """)!;
    }

    private JsonNode Completion(JsonNode @params)
    {
        var p = @params.Deserialize<CompletionParams>(LspJson.Options);
        if (p is null || _service is null)
        {
            return EmptyCompletion();
        }

        var (text, path) = Doc(p.TextDocument.Uri);
        var offset = ToOffset(text, p.Position);
        var items = _service.CompleteInText(text, offset, path);
        var list = new CompletionListDto
        {
            Items = items.Select(ToDto).ToList(),
        };
        return JsonSerializer.SerializeToNode(list, LspJson.Options);
    }

    private JsonNode Definition(JsonNode @params)
    {
        var p = @params.Deserialize<TextDocumentPositionParams>(LspJson.Options);
        if (p is null || _service is null)
        {
            return null;
        }

        var (text, path) = Doc(p.TextDocument.Uri);
        var offset = ToOffset(text, p.Position);
        var loc = _service.GotoDefinitionInText(text, offset, path);
        if (loc is null || string.IsNullOrEmpty(loc.FilePath))
        {
            return null;
        }

        var locText = FileText(loc.FilePath, text, path);
        var dto = new LocationDto
        {
            Uri = PathToUri(loc.FilePath),
            Range = ToRange(locText, loc.Range),
        };
        return JsonSerializer.SerializeToNode(dto, LspJson.Options);
    }

    private JsonNode Hover(JsonNode @params)
    {
        var p = @params.Deserialize<TextDocumentPositionParams>(LspJson.Options);
        if (p is null || _service is null)
        {
            return null;
        }

        var (text, _) = Doc(p.TextDocument.Uri);
        var offset = ToOffset(text, p.Position);
        var hover = _service.HoverInText(text, offset);
        if (hover is null)
        {
            return null;
        }

        var dto = new HoverDto
        {
            Contents = new() { Kind = "markdown", Value = hover.Contents },
        };
        return JsonSerializer.SerializeToNode(dto, LspJson.Options);
    }

    private JsonNode Signature(JsonNode @params)
    {
        var p = @params.Deserialize<TextDocumentPositionParams>(LspJson.Options);
        if (p is null || _service is null)
        {
            return null;
        }

        var (text, _) = Doc(p.TextDocument.Uri);
        var offset = ToOffset(text, p.Position);
        var help = _service.SignatureHelpInText(text, offset);
        if (help is null)
        {
            return null;
        }

        var dto = new SignatureHelpDto
        {
            ActiveParameter = help.ActiveParameter,
            Signatures =
            [
                new SignatureInformationDto
                {
                    Label = help.Label,
                    Parameters = help.Parameters.Select(x => new ParameterInformationDto
                    {
                        Label = x.Label,
                        Documentation = x.Documentation,
                    }).ToList(),
                },
            ],
        };
        return JsonSerializer.SerializeToNode(dto, LspJson.Options);
    }

    private JsonNode References(JsonNode @params)
    {
        var p = @params.Deserialize<TextDocumentPositionParams>(LspJson.Options);
        if (p is null || _service is null)
        {
            return JsonSerializer.SerializeToNode(Array.Empty<LocationDto>(), LspJson.Options);
        }

        var (text, path) = Doc(p.TextDocument.Uri);
        var offset = ToOffset(text, p.Position);
        var refs = _service.FindReferencesInText(text, offset, path);
        var dtos = refs.Select(r =>
        {
            var locText = FileText(r.FilePath, text, path);
            return new LocationDto
            {
                Uri = PathToUri(string.IsNullOrEmpty(r.FilePath) ? path : r.FilePath),
                Range = ToRange(locText, r.Range),
            };
        }).ToList();
        return JsonSerializer.SerializeToNode(dtos, LspJson.Options);
    }

    private JsonNode Rename(JsonNode @params)
    {
        var p = @params.Deserialize<RenameParams>(LspJson.Options);
        if (p is null || _service is null)
        {
            return null;
        }

        var (text, path) = Doc(p.TextDocument.Uri);
        var offset = ToOffset(text, p.Position);
        var edit = _service.RenameInText(text, offset, p.NewName, path);
        if (edit is null)
        {
            return null;
        }

        var dto = new WorkspaceEditDto();
        foreach (var (file, changes) in edit.Changes)
        {
            var uri = PathToUri(string.IsNullOrEmpty(file) ? path : file);
            var locText = FileText(string.IsNullOrEmpty(file) ? path : file, text, path);
            dto.Changes[uri] = changes.Select(c => new TextEditDto
            {
                Range = ToRange(locText, c.Range),
                NewText = c.NewText,
            }).ToList();
        }

        return JsonSerializer.SerializeToNode(dto, LspJson.Options);
    }

    private JsonNode SemanticTokens(JsonNode @params)
    {
        var p = @params.Deserialize<SemanticTokensParams>(LspJson.Options);
        if (p is null || _service is null)
        {
            return JsonSerializer.SerializeToNode(new SemanticTokensDto(), LspJson.Options);
        }

        var (text, _) = Doc(p.TextDocument.Uri);
        var tokens = _service.SemanticTokensInText(text);
        return JsonSerializer.SerializeToNode(new SemanticTokensDto { Data = EncodeTokens(text, tokens) }, LspJson.Options);
    }

    private JsonNode DocumentSymbol(JsonNode @params)
    {
        var p = @params.Deserialize<SemanticTokensParams>(LspJson.Options);
        if (p is null || _service is null)
        {
            return JsonSerializer.SerializeToNode(Array.Empty<DocumentSymbolDto>(), LspJson.Options);
        }

        var (text, _) = Doc(p.TextDocument.Uri);
        var symbols = _service.DocumentSymbolsInText(text);
        return JsonSerializer.SerializeToNode(symbols.Select(s => ToDto(s, text)).ToList(), LspJson.Options);
    }

    private JsonNode InlayHint(JsonNode @params)
    {
        var p = @params.Deserialize<InlayHintParams>(LspJson.Options);
        if (p is null || _service is null)
        {
            return JsonSerializer.SerializeToNode(Array.Empty<InlayHintDto>(), LspJson.Options);
        }

        var (text, _) = Doc(p.TextDocument.Uri);
        var hints = _service.InlayHintsInText(text);
        var dtos = hints.Select(h =>
        {
            var lc = LineIndex.Parse(text).GetLineCol(h.Offset, text) ?? (0, 0);
            return new InlayHintDto
            {
                Position = new Position { Line = lc.Item1, Character = lc.Item2 },
                Label = h.Label,
                Kind = h.Kind,
            };
        }).ToList();
        return JsonSerializer.SerializeToNode(dtos, LspJson.Options);
    }

    private JsonNode CodeAction(JsonNode @params)
    {
        var p = @params.Deserialize<CodeActionParams>(LspJson.Options);
        if (p is null || _service is null)
        {
            return JsonSerializer.SerializeToNode(Array.Empty<CodeActionDto>(), LspJson.Options);
        }

        var (text, _) = Doc(p.TextDocument.Uri);
        var start = ToOffset(text, p.Range.Start);
        var end = ToOffset(text, p.Range.End);
        var diags = p.Context.Diagnostics.Select(d => new SemanticDiagnostic
        {
            Code = d.Code ?? "unknown",
            Message = d.Message,
            Range = SourceRange.FromStartEnd(ToOffset(text, d.Range.Start), ToOffset(text, d.Range.End)),
        });
        var actions = _service.CodeActionsInText(text, SourceRange.FromStartEnd(start, end), diags);
        var dtos = actions.Select(a => new CodeActionDto
        {
            Title = a.Title,
            Kind = a.Kind,
            Edit = new()
            {
                Changes =
                {
                    [p.TextDocument.Uri] = a.Edits.Select(e => new TextEditDto
                    {
                        Range = ToRange(text, e.Range),
                        NewText = e.NewText,
                    }).ToList(),
                },
            },
        }).ToList();
        return JsonSerializer.SerializeToNode(dtos, LspJson.Options);
    }

    private JsonNode PrepareRename(JsonNode @params)
    {
        var p = @params.Deserialize<TextDocumentPositionParams>(LspJson.Options);
        if (p is null || _service is null)
        {
            return null;
        }

        var (text, path) = Doc(p.TextDocument.Uri);
        var offset = ToOffset(text, p.Position);
        var loc = _service.GotoDefinitionInText(text, offset, path);
        if (loc is null)
        {
            return null;
        }

        return JsonSerializer.SerializeToNode(ToRange(text, loc.Range), LspJson.Options);
    }

    private static DocumentSymbolDto ToDto(DocumentSymbol symbol, string text) => new()
    {
        Name = symbol.Name,
        Kind = symbol.Kind,
        Range = ToRange(text, symbol.Range),
        SelectionRange = ToRange(text, symbol.SelectionRange),
        Children = symbol.Children?.Select(c => ToDto(c, text)).ToList(),
    };

    private static RpcMessage Ok(JsonNode id, JsonNode result) => new()
    {
        JsonRpc = "2.0",
        Id = id,
        Result = result ?? JsonValue.Create((object)null),
        HasResult = true,
    };

    private JsonNode Shutdown()
    {
        _shutdown = true;
        return JsonValue.Create((string)null);
    }

    private void DidOpen(JsonNode @params)
    {
        var p = @params.Deserialize<DidOpenTextDocumentParams>(LspJson.Options);
        if (p is null)
        {
            return;
        }

        _openDocs[p.TextDocument.Uri] = p.TextDocument.Text;
        var path = UriToPath(p.TextDocument.Uri);
        if (path is not null)
        {
            _service?.UpdateDocument(path, p.TextDocument.Text);
        }

        _ = PublishDiagnosticsAsync(p.TextDocument.Uri);
    }

    private void DidChange(JsonNode @params)
    {
        var p = @params.Deserialize<DidChangeTextDocumentParams>(LspJson.Options);
        if (p is null || p.ContentChanges.Count == 0)
        {
            return;
        }

        var uri = p.TextDocument.Uri;
        var current = _openDocs.TryGetValue(uri, out var existing) ? existing : Doc(uri).Text;
        foreach (var change in p.ContentChanges)
        {
            current = ApplyChange(current, change);
        }

        _openDocs[uri] = current;
        var path = UriToPath(uri);
        if (path is not null)
        {
            _service?.UpdateDocument(path, current);
        }

        _ = PublishDiagnosticsAsync(uri);
    }

    private void DidClose(JsonNode @params)
    {
        var p = @params.Deserialize<DidCloseTextDocumentParams>(LspJson.Options);
        if (p is null)
        {
            return;
        }

        _openDocs.Remove(p.TextDocument.Uri);
    }

    private (string Text, string Path) Doc(string uri)
    {
        var path = UriToPath(uri) ?? uri;
        if (_openDocs.TryGetValue(uri, out var text))
        {
            return (text, path);
        }

        if (File.Exists(path))
        {
            return (File.ReadAllText(path), path);
        }

        return ("", path);
    }

    private static string FileText(string path, string currentText, string currentPath)
    {
        if (string.Equals(path, currentPath, StringComparison.OrdinalIgnoreCase))
        {
            return currentText;
        }

        return File.Exists(path) ? File.ReadAllText(path) : currentText;
    }

    private static CompletionItemDto ToDto(CompletionItem item) => new()
    {
        Label = item.Label,
        Kind = item.Kind switch
        {
            CompletionItemKind.Function => 3,
            CompletionItemKind.Field => 5,
            CompletionItemKind.Variable => 6,
            CompletionItemKind.Class => 7,
            CompletionItemKind.Interface => 8,
            CompletionItemKind.Module => 9,
            CompletionItemKind.Enum => 13,
            CompletionItemKind.Keyword => 14,
            CompletionItemKind.Alias => 25,
            _ => 1,
        },
        Detail = item.Detail,
        InsertText = item.InsertText,
    };

    private static JsonNode EmptyCompletion() =>
        JsonSerializer.SerializeToNode(new CompletionListDto(), LspJson.Options)!;

    private static int ToOffset(string text, Position position)
    {
        var index = LineIndex.Parse(text);
        return index.GetOffset(position.Line, position.Character, text);
    }

    private static Range ToRange(string text, SourceRange range)
    {
        var index = LineIndex.Parse(text);
        var start = index.GetLineCol(range.Start, text) ?? (0, 0);
        var endOff = Math.Min(range.End, text.Length);
        var end = index.GetLineCol(endOff, text) ?? start;
        return new()
        {
            Start = new() { Line = start.Line, Character = start.Col },
            End   = new() { Line = end.Line, Character   = end.Col },
        };
    }

    private static string UriToPath(string uri)
    {
        if (string.IsNullOrEmpty(uri))
        {
            return null;
        }

        if (uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
        {
            return parsed.LocalPath;
        }

        return uri;
    }

    private static string PathToUri(string path)
    {
        if (path.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        return new Uri(Path.GetFullPath(path)).AbsoluteUri;
    }

    private async Task PublishDiagnosticsAsync(string uri)
    {
        if (_service is null || _output is null)
        {
            return;
        }

        var (text, path) = Doc(uri);
        var diags = _service.DiagnosticsInText(text, path);
        var dto = new PublishDiagnosticsParams
        {
            Uri = uri,
            Diagnostics = diags.Select(d => new DiagnosticDto
            {
                Range = ToRange(text, d.Range),
                Code = d.Code,
                Message = d.Message,
                Severity = d.Code.Contains("error", StringComparison.OrdinalIgnoreCase) ? 1 : 2,
            }).ToList(),
        };
        var msg = new RpcMessage
        {
            JsonRpc = "2.0",
            Method = "textDocument/publishDiagnostics",
            Params = JsonSerializer.SerializeToNode(dto, LspJson.Options),
        };
        await LspIo.WriteMessageAsync(_output, msg, CancellationToken.None).ConfigureAwait(false);
    }

    public static string ApplyChange(string text, TextDocumentContentChangeEvent change)
    {
        if (change.Range is null)
        {
            return change.Text;
        }

        var index = LineIndex.Parse(text);
        var start = index.GetOffset(change.Range.Start.Line, change.Range.Start.Character, text);
        var end = index.GetOffset(change.Range.End.Line, change.Range.End.Character, text);
        return TextEditUtil.ApplyIncrementalChange(text, SourceRange.FromStartEnd(start, end), change.Text);
    }

    public static List<int> EncodeTokens(string text, IReadOnlyList<SemanticToken> tokens)
    {
        var index = LineIndex.Parse(text);
        var data = new List<int>(tokens.Count * 5);
        var lastLine = 0;
        var lastChar = 0;
        foreach (var token in tokens)
        {
            var lc = index.GetLineCol(token.Range.Start, text);
            if (lc is null)
            {
                continue;
            }

            var (line, col) = lc.Value;
            var deltaLine = line - lastLine;
            var deltaStart = deltaLine == 0 ? col - lastChar : col;
            data.Add(deltaLine);
            data.Add(deltaStart);
            data.Add(token.Range.Length);
            data.Add((int)token.Type);
            data.Add((int)token.Modifier);
            lastLine = line;
            lastChar = col;
        }

        return data;
    }

    private static string GuessLuaRoot(string root)
    {
        var luaScripts = Path.Combine(root, "LuaScripts");
        if (Directory.Exists(luaScripts))
        {
            return luaScripts;
        }

        return root;
    }
}
