using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public enum CompletionItemKind
{
    Variable,
    Function,
    Field,
    Class,
    Interface,
    Enum,
    Alias,
    Keyword,
    Module,
}

public sealed class CompletionItem
{
    public required string Label { get; init; }
    public CompletionItemKind Kind { get; init; }
    public string Detail { get; init; }
    public string InsertText { get; init; } = "";
    public LuaType Type { get; init; }
    public string FilePath { get; init; }
    public SourceRange Range { get; init; }
}

public sealed class Location
{
    public required string FilePath { get; init; }
    public required SourceRange Range { get; init; }
    public string Name { get; init; }

    public override string ToString() => $"{FilePath} {Range} {Name}";
}

public sealed class SignatureParameter
{
    public required string Label { get; init; }
    public string Documentation { get; init; }
}

public sealed class SignatureHelp
{
    public required string Label { get; init; }
    public int ActiveParameter { get; init; }
    public IReadOnlyList<SignatureParameter> Parameters { get; init; } = [];
}

public sealed class HoverInfo
{
    public required string Name { get; init; }
    public required string Kind { get; init; }
    public required LuaType Type { get; init; }
    public required string Contents { get; init; }
    public Location Location { get; init; }
}

public sealed class TextEdit
{
    public required SourceRange Range { get; init; }
    public required string NewText { get; init; }
    public string FilePath { get; init; } = "";
}

public sealed class WorkspaceEdit
{
    public Dictionary<string, List<TextEdit>> Changes { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public enum SemanticTokenType
{
    Namespace,
    Class,
    Enum,
    Interface,
    Type,
    Parameter,
    Variable,
    Property,
    Function,
    Keyword,
    Comment,
    String,
    Number,
    Operator,
    Macro,
}

public enum SemanticTokenModifier
{
    None = 0,
    Declaration = 1,
    Definition = 2,
    Readonly = 4,
    Static = 8,
    Deprecated = 16,
    DefaultLibrary = 32,
}

public sealed class SemanticToken
{
    public required SourceRange Range { get; init; }
    public required SemanticTokenType Type { get; init; }
    public SemanticTokenModifier Modifier { get; init; }
}

public sealed class DocumentSymbol
{
    public required string Name { get; init; }
    public required int Kind { get; init; }
    public required SourceRange Range { get; init; }
    public required SourceRange SelectionRange { get; init; }
    public List<DocumentSymbol> Children { get; init; }
}

public sealed class InlayHint
{
    public required int Offset { get; init; }
    public required string Label { get; init; }
    public int Kind { get; init; }
}

public sealed class CodeAction
{
    public required string Title { get; init; }
    public string Kind { get; init; } = "quickfix";
    public IReadOnlyList<TextEdit> Edits { get; init; } = [];
}

public sealed class LanguageService
{
    private static readonly string[] Keywords =
    [
        "and", "break", "do", "else", "elseif", "end", "false", "for", "function",
        "goto", "if", "in", "local", "nil", "not", "or", "repeat", "return",
        "then", "true", "until", "while",
    ];

    public Workspace Workspace { get; }
    public GlobalSymbolTable Symbols { get; private set; } = new();

    public LanguageService(Workspace workspace)
    {
        Workspace = workspace;
        RebuildIndex();
    }

    public static LanguageService FromProject(string luaScriptsRoot)
    {
        var ws = Workspace.OpenProject(luaScriptsRoot);
        ws.Analyze();
        return new(ws);
    }

    public void RebuildIndex()
    {
        var table = new GlobalSymbolTable();
        StdLib.Register(table);
        foreach (var file in Workspace.Files)
        {
            table.AddFrom(file.Model, file.Path);
        }

        Symbols = table;
        foreach (var file in Workspace.Files)
        {
            file.Model.AttachWorkspace(Workspace, Symbols);
        }
    }

    public IReadOnlyList<CompletionItem> Complete(string filePath, int offset)
    {
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return [];
        }

        return CompleteInModel(file.Model, file.Text, offset, file.Path);
    }

    public IReadOnlyList<CompletionItem> CompleteInText(string text, int offset, string filePath = null)
    {
        var model = SemanticModel.Analyze(text, Workspace.ParserConfig, Workspace.Config);
        model.AttachWorkspace(Workspace, Symbols);
        return CompleteInModel(model, text, offset, filePath);
    }

    public Location GotoDefinition(string filePath, int offset)
    {
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return null;
        }

        return GotoInModel(file.Model, file.Text, offset, file.Path);
    }

    public IReadOnlyList<Location> FindReferences(string filePath, int offset)
    {
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return [];
        }

        return FindReferencesInModel(file.Model, file.Text, offset, file.Path);
    }

    public IReadOnlyList<Location> FindReferencesInText(string text, int offset, string filePath = null)
    {
        var model = SemanticModel.Analyze(text, Workspace.ParserConfig, Workspace.Config);
        model.AttachWorkspace(Workspace, Symbols);
        return FindReferencesInModel(model, text, offset, filePath);
    }

    public WorkspaceEdit Rename(string filePath, int offset, string newName)
    {
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return null;
        }

        return RenameInModel(file.Model, file.Text, offset, file.Path, newName);
    }

    public WorkspaceEdit RenameInText(string text, int offset, string newName, string filePath = null)
    {
        var model = SemanticModel.Analyze(text, Workspace.ParserConfig, Workspace.Config);
        model.AttachWorkspace(Workspace, Symbols);
        return RenameInModel(model, text, offset, filePath, newName);
    }

    public IReadOnlyList<SemanticToken> SemanticTokens(string filePath)
    {
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return [];
        }

        return BuildSemanticTokens(file.Model);
    }

    public IReadOnlyList<SemanticToken> SemanticTokensInText(string text)
    {
        var model = SemanticModel.Analyze(text, Workspace.ParserConfig, Workspace.Config);
        model.AttachWorkspace(Workspace, Symbols);
        return BuildSemanticTokens(model);
    }

    public IReadOnlyList<SemanticDiagnostic> DiagnosticsFor(string filePath)
    {
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return [];
        }

        return CollectDiagnostics(file.Model, file.Path);
    }

    public IReadOnlyList<SemanticDiagnostic> DiagnosticsInText(string text, string filePath = null)
    {
        var model = SemanticModel.Analyze(text, Workspace.ParserConfig, Workspace.Config);
        model.AttachWorkspace(Workspace, Symbols);
        return CollectDiagnostics(model, filePath);
    }

    public IReadOnlyList<DocumentSymbol> DocumentSymbols(string filePath)
    {
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return [];
        }

        return BuildDocumentSymbols(file.Model);
    }

    public IReadOnlyList<DocumentSymbol> DocumentSymbolsInText(string text)
    {
        var model = SemanticModel.Analyze(text, Workspace.ParserConfig, Workspace.Config);
        return BuildDocumentSymbols(model);
    }

    public IReadOnlyList<InlayHint> InlayHints(string filePath)
    {
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return [];
        }

        return BuildInlayHints(file.Model);
    }

    public IReadOnlyList<InlayHint> InlayHintsInText(string text)
    {
        var model = SemanticModel.Analyze(text, Workspace.ParserConfig, Workspace.Config);
        model.AttachWorkspace(Workspace, Symbols);
        return BuildInlayHints(model);
    }

    public IReadOnlyList<CodeAction> CodeActionsInText(string text, SourceRange range, IEnumerable<SemanticDiagnostic> diagnostics)
    {
        var actions = new List<CodeAction>();
        foreach (var diag in diagnostics)
        {
            if (diag.Range.End < range.Start || diag.Range.Start > range.End)
            {
                continue;
            }

            var lineStart = text.LastIndexOf('\n', Math.Max(0, diag.Range.Start - 1));
            lineStart = lineStart < 0 ? 0 : lineStart + 1;
            var insert = new SourceRange(lineStart, 0);
            actions.Add(new()
            {
                Title = $"Disable '{diag.Code}' for this line",
                Kind = "quickfix",
                Edits =
                [
                    new()
                    {
                        Range = insert,
                        NewText = $"---@diagnostic disable-next-line: {diag.Code}\n",
                    },
                ],
            });
        }

        return actions;
    }

    public void UpdateDocument(string filePath, string text)
    {
        Workspace.AddFile(filePath, text);
        Workspace.AnalyzeFile(filePath);
        RebuildIndex();
    }

    public Location GotoDefinitionInText(string text, int offset, string filePath = null)
    {
        var model = SemanticModel.Analyze(text, Workspace.ParserConfig, Workspace.Config);
        model.AttachWorkspace(Workspace, Symbols);
        return GotoInModel(model, text, offset, filePath);
    }

    private IReadOnlyList<CompletionItem> CompleteInModel(SemanticModel model, string text, int offset, string filePath)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var ctx = CompletionContext.Detect(text, offset);
        var items = new List<CompletionItem>();

        if (ctx.Kind == CompletionContextKind.Member)
        {
            var tableType = InferMemberTarget(model, text, ctx);
            AddMembers(items, tableType);
            return Dedup(items);
        }

        if (ctx.Kind == CompletionContextKind.TypeName)
        {
            return Dedup(Symbols.CompleteTypeName(ctx.Filter).ToList());
        }

        var scope = model.RootScope.InnermostAt(Math.Max(0, offset - 1));
        foreach (var symbol in CollectScopeSymbols(scope))
        {
            if (Matches(symbol.Name, ctx.Filter))
            {
                items.Add(ToItem(symbol, filePath));
            }
        }

        items.AddRange(Symbols.CompleteTypeName(ctx.Filter));

        foreach (var file in Workspace.Files)
        {
            if (!Matches(file.ModuleName, ctx.Filter))
            {
                continue;
            }

            items.Add(new()
            {
                Label = file.ModuleName,
                Kind = CompletionItemKind.Module,
                Detail = file.ExportType.DisplayName,
                InsertText = file.ModuleName,
                Type = file.ExportType,
                FilePath = file.Path,
            });
        }

        foreach (var kw in Keywords)
        {
            if (!Matches(kw, ctx.Filter))
            {
                continue;
            }

            items.Add(new()
            {
                Label = kw,
                Kind = CompletionItemKind.Keyword,
                InsertText = kw,
            });
        }

        return Dedup(items);
    }

    private Location GotoInModel(SemanticModel model, string text, int offset, string filePath)
    {
        if (text.Length == 0)
        {
            return null;
        }

        offset = Math.Clamp(offset, 0, text.Length - 1);
        var ident = IdentifierAt(text, offset);
        if (ident is null)
        {
            return null;
        }

        var (start, name) = ident.Value;

        if (model.ResolveNameAt(start) is { } resolved)
        {
            return Loc(resolved.FilePath ?? filePath, resolved.Range, resolved.Name);
        }

        var scope = model.RootScope.InnermostAt(start);
        if (scope.Lookup(name) is { } local)
        {
            return Loc(local.FilePath ?? filePath, local.Range, local.Name);
        }

        if (IsMemberAccess(text, start, out var receiverStart, out var receiverLen))
        {
            var receiver = text.Substring(receiverStart, receiverLen);
            var recvIdent = TakeIdent(receiver);
            var recvType = TypeOfName(model, scope, recvIdent);
            var field = FindField(recvType, name);
            if (field is not null)
            {
                var cls = NamedName(recvType) is { } cn ? Symbols.FindClass(cn) : null;
                return Loc(cls?.FilePath ?? filePath, field.Range, field.Name);
            }
        }

        if (Symbols.FindClass(name) is { } clsHit)
        {
            return Loc(clsHit.FilePath ?? filePath, clsHit.Range, clsHit.Name);
        }

        if (Symbols.FindAlias(name) is { } alias)
        {
            return Loc(alias.FilePath ?? filePath, alias.Range, alias.Name);
        }

        if (Symbols.FindEnum(name) is { } en)
        {
            return Loc(en.FilePath ?? filePath, en.Range, en.Name);
        }

        var require = FindRequireAt(model.SyntaxTree.Root, start);
        if (require is not null)
        {
            var module = SemanticModel.ReadRequireModule(require);
            var modFile = module is null ? null : Workspace.FindModule(module);
            if (modFile is not null)
            {
                return Loc(modFile.Path, SourceRange.Empty, module);
            }
        }

        return null;
    }

    private LuaType InferMemberTarget(SemanticModel model, string text, CompletionContext ctx)
    {
        var prefix = text.Substring(ctx.PrefixStart, ctx.PrefixLength).Trim();
        var ident = TakeIdent(prefix);
        if (ident.Length == 0)
        {
            return LuaType.Unknown;
        }

        if (StdLib.IsLibrary(ident))
        {
            return LuaType.Named(ident);
        }

        var scope = model.RootScope.InnermostAt(ctx.PrefixStart);
        return TypeOfName(model, scope, ident);
    }

    private LuaType TypeOfName(SemanticModel model, Scope scope, string name)
    {
        if (StdLib.IsLibrary(name))
        {
            return LuaType.Named(name);
        }

        if (name == "self")
        {
            var self = scope.Lookup("self") ?? model.RootScope.Lookup("self");
            if (self is not null)
            {
                return Unwrap(self.Type);
            }
        }

        var symbol = model.RootScope.Lookup(name) ?? scope.Lookup(name);
        if (symbol is not null)
        {
            return Unwrap(symbol.Type);
        }

        if (Symbols.FindClass(name) is not null || Symbols.FindEnum(name) is not null)
        {
            return LuaType.Named(name);
        }

        if (Symbols.FindAlias(name) is { } alias)
        {
            return alias.Type;
        }

        return LuaType.Unknown;
    }

    private void AddMembers(List<CompletionItem> items, LuaType tableType)
    {
        tableType = Unwrap(tableType);
        if (tableType is NamedType named)
        {
            foreach (var field in Symbols.GetFields(named.Name).Concat(StdLib.MembersOf(named.Name)))
            {
                items.Add(new()
                {
                    Label = field.Name,
                    Kind = field.Type is FunctionType ? CompletionItemKind.Function : CompletionItemKind.Field,
                    Detail = field.Type.DisplayName,
                    InsertText = field.Name,
                    Type = field.Type,
                });
            }
        }
        else if (tableType is ObjectType obj)
        {
            foreach (var field in obj.Fields)
            {
                if (field.Name is null)
                {
                    continue;
                }

                items.Add(new()
                {
                    Label = field.Name,
                    Kind = CompletionItemKind.Field,
                    Detail = field.ValueType.DisplayName,
                    InsertText = field.Name,
                    Type = field.ValueType,
                });
            }
        }
    }

    private FieldSymbol FindField(LuaType type, string name)
    {
        type = Unwrap(type);
        if (type is NamedType named)
        {
            return Symbols.FindField(named.Name, name);
        }

        if (type is ObjectType obj)
        {
            var f = obj.Fields.FirstOrDefault(x => x.Name == name);
            if (f?.Name is not null)
            {
                return new() { Name = f.Name, Type = f.ValueType, Range = default, Optional = f.Optional };
            }
        }

        return null;
    }

    private static LuaType Unwrap(LuaType type) => type is ModuleType m ? Unwrap(m.ExportType) : type;

    private static string NamedName(LuaType type) => Unwrap(type) is NamedType n ? n.Name : null;

    private static Location Loc(string path, SourceRange range, string name) => new()
    {
        FilePath = path ?? "",
        Range = range,
        Name = name,
    };

    private static IEnumerable<Symbol> CollectScopeSymbols(Scope scope)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var s = scope; s is not null; s = s.Parent)
        {
            for (var i = s.Symbols.Count - 1; i >= 0; i--)
            {
                if (seen.Add(s.Symbols[i].Name))
                {
                    yield return s.Symbols[i];
                }
            }
        }
    }

    private static CompletionItem ToItem(Symbol symbol, string filePath) => new()
    {
        Label = symbol.Name,
        Kind = symbol.Kind switch
        {
            SymbolKind.Class => CompletionItemKind.Class,
            SymbolKind.Interface => CompletionItemKind.Interface,
            SymbolKind.Enum => CompletionItemKind.Enum,
            SymbolKind.Alias => CompletionItemKind.Alias,
            SymbolKind.Field => CompletionItemKind.Field,
            _ when symbol.Type is FunctionType => CompletionItemKind.Function,
            _ => CompletionItemKind.Variable,
        },
        Detail = symbol.Type.DisplayName,
        InsertText = symbol.Name,
        Type = symbol.Type,
        FilePath = symbol.FilePath ?? filePath,
        Range = symbol.Range,
    };

    private static List<CompletionItem> Dedup(List<CompletionItem> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<CompletionItem>();
        foreach (var item in items)
        {
            if (seen.Add(item.Kind + ":" + item.Label))
            {
                result.Add(item);
            }
        }

        result.Sort((a, b) => string.CompareOrdinal(a.Label, b.Label));
        return result;
    }

    public SignatureHelp SignatureHelp(string filePath, int offset)
    {
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return null;
        }

        return SignatureInModel(file.Model, file.Text, offset);
    }

    public SignatureHelp SignatureHelpInText(string text, int offset)
    {
        var model = SemanticModel.Analyze(text, Workspace.ParserConfig, Workspace.Config);
        model.AttachWorkspace(Workspace, Symbols);
        return SignatureInModel(model, text, offset);
    }

    public HoverInfo Hover(string filePath, int offset)
    {
        var loc = GotoDefinition(filePath, offset);
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return null;
        }

        return HoverInModel(file.Model, file.Text, offset, loc);
    }

    public HoverInfo HoverInText(string text, int offset)
    {
        var model = SemanticModel.Analyze(text, Workspace.ParserConfig, Workspace.Config);
        model.AttachWorkspace(Workspace, Symbols);
        var loc = GotoInModel(model, text, offset, null);
        return HoverInModel(model, text, offset, loc);
    }

    private SignatureHelp SignatureInModel(SemanticModel model, string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        if (!FindCallSite(text, offset, out var calleeEnd, out var activeParam))
        {
            return null;
        }

        var ident = IdentifierAt(text, Math.Max(0, calleeEnd - 1));
        if (ident is null)
        {
            return null;
        }

        var (start, name) = ident.Value;
        FunctionType fn;
        if (IsMemberAccess(text, start, out var receiverStart, out var receiverLen))
        {
            var recv = TakeIdent(text.Substring(receiverStart, receiverLen));
            var recvType = TypeOfName(model, model.RootScope.InnermostAt(start), recv);
            var between = text.Substring(receiverStart + receiverLen, Math.Max(0, start - (receiverStart + receiverLen)));
            if (between.Contains(':') || ColonBefore(text, start))
            {
                recvType = Unwrap(recvType);
            }

            fn = FindField(recvType, name)?.Type as FunctionType;
        }
        else
        {
            var symbol = model.RootScope.InnermostAt(start).Lookup(name);
            fn = Unwrap(symbol?.Type ?? LuaType.Unknown) as FunctionType;
        }

        if (fn is null)
        {
            return null;
        }

        return new()
        {
            Label = fn.DisplayName,
            ActiveParameter = Math.Clamp(activeParam, 0, Math.Max(0, fn.Params.Count - 1)),
            Parameters = fn.Params.Select(p => new SignatureParameter
            {
                Label = p.ToString(),
                Documentation = p.Type.DisplayName,
            }).ToArray(),
        };
    }

    private HoverInfo HoverInModel(SemanticModel model, string text, int offset, Location loc)
    {
        var ident = text.Length == 0 ? null : IdentifierAt(text, Math.Clamp(offset, 0, text.Length - 1));
        if (ident is null)
        {
            return null;
        }

        var (start, name) = ident.Value;
        var scope = model.RootScope.InnermostAt(start);
        LuaType type = null;
        string kind = "variable";
        if (scope.Lookup(name) is { } symbol)
        {
            type = Unwrap(symbol.Type);
            kind = symbol.Kind.ToString().ToLowerInvariant();
        }
        else if (IsMemberAccess(text, start, out var rs, out var rl))
        {
            var recv = TakeIdent(text.Substring(rs, rl));
            var recvType = TypeOfName(model, scope, recv);
            var field = FindField(recvType, name);
            if (field is not null)
            {
                type = field.Type;
                kind = "field";
            }
        }
        else if (Symbols.FindClass(name) is { } cls)
        {
            type = LuaType.Named(cls.Name);
            kind = "class";
        }

        type ??= LuaType.Unknown;
        return new HoverInfo
        {
            Name = name,
            Kind = kind,
            Type = type,
            Contents = $"```lua\n{kind} {name}: {type.DisplayName}\n```",
            Location = loc,
        };
    }

    private static bool FindCallSite(string text, int offset, out int calleeEnd, out int activeParam)
    {
        calleeEnd = 0;
        activeParam = 0;
        var depth = 0;
        var i = Math.Min(offset, text.Length) - 1;
        var param = 0;
        while (i >= 0)
        {
            var ch = text[i];
            if (ch == ')')
            {
                depth++;
            }
            else if (ch == '(')
            {
                if (depth == 0)
                {
                    calleeEnd = i;
                    activeParam = param;
                    return true;
                }

                depth--;
            }
            else if (ch == ',' && depth == 0)
            {
                param++;
            }

            i--;
        }

        return false;
    }

    private static bool ColonBefore(string text, int identStart)
    {
        var i = identStart - 1;
        while (i >= 0 && char.IsWhiteSpace(text[i]))
        {
            i--;
        }

        return i >= 0 && text[i] == ':';
    }

    private static bool Matches(string name, string prefix)
    {
        if (prefix.Length == 0)
        {
            return true;
        }

        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (name.Contains(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return CamelMatch(name, prefix);
    }

    private static bool CamelMatch(string name, string prefix)
    {
        var pi = 0;
        foreach (var ch in name)
        {
            if (pi >= prefix.Length)
            {
                return true;
            }

            if (char.ToLowerInvariant(ch) == char.ToLowerInvariant(prefix[pi])
                && (pi == 0 || char.IsUpper(ch) || ch == '_' || ch == '.'))
            {
                pi++;
            }
            else if (char.ToLowerInvariant(ch) == char.ToLowerInvariant(prefix[pi]) && char.IsLower(prefix[pi]))
            {
                pi++;
            }
        }

        return pi >= prefix.Length;
    }

    private static (int Start, string Name)? IdentifierAt(string text, int offset)
    {
        if (!IsIdent(text[offset]) && offset > 0)
        {
            offset--;
        }

        if (!IsIdent(text[offset]))
        {
            return null;
        }

        var start = offset;
        while (start > 0 && IsIdent(text[start - 1]))
        {
            start--;
        }

        var end = offset;
        while (end + 1 < text.Length && IsIdent(text[end + 1]))
        {
            end++;
        }

        return (start, text[start..(end + 1)]);
    }

    private static bool IsMemberAccess(string text, int identStart, out int receiverStart, out int receiverLen)
    {
        receiverStart = 0;
        receiverLen = 0;
        var i = identStart;
        if (i == 0)
        {
            return false;
        }

        i--;
        while (i >= 0 && char.IsWhiteSpace(text[i]))
        {
            i--;
        }

        if (i < 0 || text[i] is not ('.' or ':'))
        {
            return false;
        }

        i--;
        while (i >= 0 && char.IsWhiteSpace(text[i]))
        {
            i--;
        }

        if (i < 0 || !IsIdent(text[i]))
        {
            return false;
        }

        var end = i;
        while (i > 0 && IsIdent(text[i - 1]))
        {
            i--;
        }

        receiverStart = i;
        receiverLen = end - i + 1;
        return true;
    }

    private static bool IsIdent(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

    private static string TakeIdent(string text)
    {
        var i = 0;
        while (i < text.Length && IsIdent(text[i]))
        {
            i++;
        }

        return text[..i];
    }

    private IReadOnlyList<Location> FindReferencesInModel(SemanticModel model, string text, int offset, string filePath)
    {
        var ident = text.Length == 0 ? null : IdentifierAt(text, Math.Clamp(offset, 0, text.Length - 1));
        if (ident is null)
        {
            return [];
        }

        var (start, name) = ident.Value;
        var decl = model.ResolveNameAt(start) ?? model.RootScope.InnermostAt(start).Lookup(name);
        var results = new List<Location>();
        if (decl is not null)
        {
            results.Add(new() { FilePath = filePath ?? decl.FilePath ?? "", Range = decl.Range, Name = name });
        }

        CollectNameOccurrences(model, text, filePath ?? "", name, results, decl);

        foreach (var file in Workspace.Files)
        {
            if (filePath is not null && string.Equals(file.Path, filePath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CollectNameOccurrences(file.Model, file.Text, file.Path, name, results, decl);
        }

        return results
            .GroupBy(r => (r.FilePath, r.Range.Start, r.Range.Length))
            .Select(g => g.First())
            .ToList();
    }

    private static void CollectNameOccurrences(SemanticModel model, string text, string path, string name, List<Location> results, Symbol decl)
    {
        foreach (var node in model.SyntaxTree.Root.DescendantsAndSelf())
        {
            if (node.SyntaxKind is not (LuaSyntaxKind.NameExpr or LuaSyntaxKind.LocalName or LuaSyntaxKind.ParamName
                or LuaSyntaxKind.IndexExpr or LuaSyntaxKind.SafeIndexExpr))
            {
                continue;
            }

            var token = node.ChildTokens().LastOrDefault(t => t.TokenKind == LuaTokenKind.TkName);
            if (token is null || token.Text != name)
            {
                continue;
            }

            if (decl is not null && node.SyntaxKind == LuaSyntaxKind.NameExpr)
            {
                var resolved = model.ResolveNameAt(node.Range.Start);
                if (resolved is not null && resolved.Range.Start != decl.Range.Start)
                {
                    continue;
                }
            }
            results.Add(new() { FilePath = path, Range = token.Range, Name = name });
        }

        if (results.Count == 0)
        {
            var start = 0;
            while (true)
            {
                var idx = text.IndexOf(name, start, StringComparison.Ordinal);
                if (idx < 0)
                {
                    break;
                }

                if (IsStandaloneIdent(text, idx, name.Length))
                {
                    results.Add(new() { FilePath = path, Range = new(idx, name.Length), Name = name });
                }

                start = idx + name.Length;
            }
        }
    }

    private static bool IsStandaloneIdent(string text, int idx, int length)
    {
        if (idx > 0 && IsIdent(text[idx - 1]))
        {
            return false;
        }

        var end = idx + length;
        return end >= text.Length || !IsIdent(text[end]);
    }

    private WorkspaceEdit RenameInModel(SemanticModel model, string text, int offset, string filePath, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName) || !newName.All(IsIdent))
        {
            return null;
        }

        var refs = FindReferencesInModel(model, text, offset, filePath);
        if (refs.Count == 0)
        {
            return null;
        }

        var edit = new WorkspaceEdit();
        foreach (var group in refs.GroupBy(r => r.FilePath, StringComparer.OrdinalIgnoreCase))
        {
            var path = group.Key;
            var docText = path.Length == 0 || string.Equals(path, filePath, StringComparison.OrdinalIgnoreCase)
                ? text
                : File.Exists(path) ? File.ReadAllText(path) : text;
            var changes = group
                .OrderByDescending(r => r.Range.Start)
                .Select(r => new TextEdit { Range = r.Range, NewText = newName, FilePath = path })
                .ToList();
            edit.Changes[path] = changes;
            _ = docText;
        }

        return edit;
    }

    private IReadOnlyList<SemanticToken> BuildSemanticTokens(SemanticModel model)
    {
        var tokens = new List<SemanticToken>();
        foreach (var node in model.SyntaxTree.Root.DescendantsAndSelf())
        {
            foreach (var token in node.ChildTokens())
            {
                var type = ClassifyToken(model, node, token);
                if (type is null)
                {
                    continue;
                }

                tokens.Add(new()
                {
                    Range = token.Range,
                    Type = type.Value,
                    Modifier = token.TokenKind.IsKeyword() ? SemanticTokenModifier.DefaultLibrary : SemanticTokenModifier.None,
                });
            }
        }

        tokens.Sort((a, b) => a.Range.Start.CompareTo(b.Range.Start));
        return tokens;
    }

    private SemanticTokenType? ClassifyToken(SemanticModel model, SyntaxNode parent, SyntaxToken token)
    {
        if (token.TokenKind.IsKeyword())
        {
            return SemanticTokenType.Keyword;
        }

        if (token.TokenKind is LuaTokenKind.TkString or LuaTokenKind.TkLongString)
        {
            return SemanticTokenType.String;
        }

        if (token.TokenKind is LuaTokenKind.TkInt or LuaTokenKind.TkFloat or LuaTokenKind.TkComplex)
        {
            return SemanticTokenType.Number;
        }

        if (token.TokenKind is LuaTokenKind.TkShortComment or LuaTokenKind.TkLongComment
                                                           or LuaTokenKind.TkDocStart or LuaTokenKind.TkDocDetail or LuaTokenKind.TkNormalStart)
        {
            return SemanticTokenType.Comment;
        }

        if (token.TokenKind.ToString().StartsWith("TkTag", StringComparison.Ordinal)
            || token.TokenKind is LuaTokenKind.TkDocStart)
        {
            return SemanticTokenType.Macro;
        }

        if (token.TokenKind != LuaTokenKind.TkName)
        {
            return null;
        }

        var name = token.Text;
        if (parent.SyntaxKind is LuaSyntaxKind.ParamName)
        {
            return SemanticTokenType.Parameter;
        }

        if (parent.SyntaxKind is LuaSyntaxKind.LocalName)
        {
            return SemanticTokenType.Variable;
        }

        if (Symbols.FindClass(name) is not null)
        {
            return SemanticTokenType.Class;
        }

        if (Symbols.FindEnum(name) is not null)
        {
            return SemanticTokenType.Enum;
        }

        if (parent.SyntaxKind is LuaSyntaxKind.IndexExpr or LuaSyntaxKind.SafeIndexExpr)
        {
            return SemanticTokenType.Property;
        }

        var symbol = model.ResolveNameAt(token.Range.Start) ?? model.RootScope.Lookup(name);
        if (symbol?.Type is FunctionType)
        {
            return SemanticTokenType.Function;
        }

        if (symbol?.Kind == SymbolKind.Param)
        {
            return SemanticTokenType.Parameter;
        }

        return SemanticTokenType.Variable;
    }

    private IReadOnlyList<SemanticDiagnostic> CollectDiagnostics(SemanticModel model, string filePath)
    {
        var list = new List<SemanticDiagnostic>();
        foreach (var error in model.SyntaxTree.Errors)
        {
            list.Add(new SemanticDiagnostic
            {
                Code = error.Kind == LuaParseErrorKind.DocError ? "doc-syntax-error" : "syntax-error",
                Message = error.Message,
                Range = error.Range,
            });
        }

        foreach (var diag in model.Diagnostics)
        {
            list.Add(diag);
        }

        if (filePath is not null)
        {
            var file = Workspace.FindFile(filePath);
            if (file is not null)
            {
                foreach (var diag in Workspace.Diagnostics)
                {
                    if (file.Model.SyntaxTree.Root.Range.ContainsInclusive(diag.Range.Start))
                    {
                        list.Add(diag);
                    }
                }
            }
        }

        return list.Where(d => Workspace.Config.IsDiagnosticEnabled(d.Code)).ToArray();
    }

    private static IReadOnlyList<DocumentSymbol> BuildDocumentSymbols(SemanticModel model)
    {
        var list = new List<DocumentSymbol>();
        foreach (var symbol in model.RootScope.Symbols)
        {
            list.Add(new DocumentSymbol
            {
                Name = symbol.Name,
                Kind = symbol.Kind switch
                {
                    SymbolKind.Class => 5,
                    SymbolKind.Interface => 11,
                    _ when symbol.Type is FunctionType => 12,
                    SymbolKind.Field => 8,
                    _ => 13,
                },
                Range = symbol.Range,
                SelectionRange = symbol.Range,
            });
        }

        foreach (var cls in model.Classes)
        {
            list.Add(new DocumentSymbol
            {
                Name = cls.Name,
                Kind = 5,
                Range = cls.Range,
                SelectionRange = cls.Range,
                Children = cls.Fields.Select(f => new DocumentSymbol
                {
                    Name = f.Name,
                    Kind = 8,
                    Range = f.Range,
                    SelectionRange = f.Range,
                }).ToList(),
            });
        }

        return list;
    }

    private static IReadOnlyList<InlayHint> BuildInlayHints(SemanticModel model)
    {
        var hints = new List<InlayHint>();
        foreach (var node in model.SyntaxTree.Root.DescendantsAndSelf())
        {
            if (node.SyntaxKind != LuaSyntaxKind.CallExpr && node.SyntaxKind != LuaSyntaxKind.RequireCallExpr)
            {
                continue;
            }

            var args = node.FirstChild(LuaSyntaxKind.CallArgList);
            if (args is null)
            {
                continue;
            }

            var callee = node.ChildNodes().FirstOrDefault(n => n.SyntaxKind != LuaSyntaxKind.CallArgList);
            if (callee is null)
            {
                continue;
            }

            var type = model.InferExpression(callee);
            if (type is not FunctionType fn)
            {
                continue;
            }

            var i = 0;
            foreach (var arg in args.ChildNodes().Where(n => SemanticModel.IsExpression(n.SyntaxKind)))
            {
                if (i >= fn.Params.Count)
                {
                    break;
                }

                var p = fn.Params[i];
                if (!string.IsNullOrEmpty(p.Name) && p.Name != "...")
                {
                    hints.Add(new InlayHint
                    {
                        Offset = arg.Range.Start,
                        Label = $"{p.Name}:",
                        Kind = 2,
                    });
                }
                i++;
            }
        }

        foreach (var local in model.RootScope.Symbols.Where(s => s.Kind == SymbolKind.Local))
        {
            if (local.Type.Equals(LuaType.Unknown) || local.Type.Equals(LuaType.Nil))
            {
                continue;
            }

            hints.Add(new()
            {
                Offset = local.Range.End,
                Label = $": {local.Type.DisplayName}",
                Kind = 1,
            });
        }

        return hints;
    }

    private static SyntaxNode FindRequireAt(SyntaxNode root, int offset)
    {
        foreach (var node in root.DescendantsAndSelf())
        {
            if (node.SyntaxKind == LuaSyntaxKind.RequireCallExpr && node.Range.ContainsInclusive(offset))
            {
                return node;
            }
        }

        return null;
    }
}

public enum CompletionContextKind
{
    Name,
    Member,
    TypeName,
}

public readonly struct CompletionContext
{
    public CompletionContextKind Kind { get; init; }
    public string Filter { get; init; }
    public int PrefixStart { get; init; }
    public int PrefixLength { get; init; }

    public static CompletionContext Detect(string text, int offset)
    {
        offset = Math.Clamp(offset, 0, text.Length);
        var i = offset;
        while (i > 0 && IsIdent(text[i - 1]))
        {
            i--;
        }

        var filter = text[i..offset];

        if (i > 0 && text[i - 1] is '.' or ':')
        {
            var prefixEnd = i - 1;
            var prefixStart = prefixEnd;
            while (prefixStart > 0 && char.IsWhiteSpace(text[prefixStart - 1]))
            {
                prefixStart--;
            }

            var identEnd = prefixStart;
            while (prefixStart > 0 && IsIdent(text[prefixStart - 1]))
            {
                prefixStart--;
            }

            return new()
            {
                Kind = CompletionContextKind.Member,
                Filter = filter,
                PrefixStart = prefixStart,
                PrefixLength = identEnd - prefixStart,
            };
        }

        if (LooksLikeDocType(text, i))
        {
            return new()
            {
                Kind = CompletionContextKind.TypeName,
                Filter = filter,
            };
        }

        return new()
        {
            Kind = CompletionContextKind.Name,
            Filter = filter,
        };
    }

    private static bool IsIdent(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

    private static bool LooksLikeDocType(string text, int identStart)
    {
        var lineStart = text.LastIndexOf('\n', Math.Max(0, identStart - 1));
        lineStart = lineStart < 0 ? 0 : lineStart + 1;
        var line = text[lineStart..identStart];
        return line.Contains("---@", StringComparison.Ordinal)
               && (line.Contains("@type", StringComparison.Ordinal)
                   || line.Contains("@param", StringComparison.Ordinal)
                   || line.Contains("@return", StringComparison.Ordinal)
                   || line.Contains("@field", StringComparison.Ordinal)
                   || line.Contains("@class", StringComparison.Ordinal)
                   || line.Contains("@alias", StringComparison.Ordinal));
    }
}
