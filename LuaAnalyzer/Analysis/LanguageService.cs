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

    internal bool VariableKey { get; init; }
    internal bool IsDeclaration { get; init; }
    public override string ToString() => $"{FilePath} {Range} {Name}";
}

public sealed class SignatureParameter
{
    internal string Name { get; init; }
    public required string Label { get; init; }
    public string Documentation { get; init; }
}

public sealed class SignatureHelp
{
    internal (SemanticModel Model, int Start)? Definition { get; init; }
    internal string Callee { get; init; }
    internal FunctionType ProtectedCallback { get; init; }
    public int ActiveSignature { get; init; }
    public IReadOnlyList<SignatureHelp> Candidates { get; init; } = [];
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
    Method,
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
    Documentation = 64,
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
    public string Tooltip { get; init; }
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

public sealed partial class LanguageService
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

    public static LanguageService FromProject(string luaScriptsRoot, Emmyrc config = null)
    {
        var ws = Workspace.OpenProject(luaScriptsRoot, emmyrc: config);
        ws.Analyze();
        return new(ws);
    }

    private IEnumerable<FieldSymbol> StandardMembers(string name,LuaLanguageLevel version) =>
        Workspace.Config.LoadStandardLibrary ? StdLib.MembersOf(name,version) : [];

    public void RebuildIndex()
    {
        _factoryIndex=null;
        if(Workspace.LargeEditorWorkspace)
        {
            Symbols=Workspace.Symbols;
            _fileViews.Clear();
            return;
        }
        var table = new GlobalSymbolTable();
        if(Workspace.Config.LoadStandardLibrary) StdLib.Register(table, Workspace.Config.RuntimeVersion);
        foreach (var file in Workspace.Files)
        {
            table.AddFrom(file.Model, file.Path, Workspace.Config.MetaOverrideFileDefine);
        }

        Symbols = table;
        _fileViews.Clear();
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
        var model = new SemanticBuilder(LuaParser.Parse(text, Workspace.ParserConfig), Workspace.Config).Build(Workspace, Symbols);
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

    private SemanticModel NavigationModel(string text, ref string filePath)
    {
        if (!string.IsNullOrEmpty(filePath) && Workspace.FindFile(filePath) is { } file)
        {
            filePath = file.Path;
            if (file.Text == text && file.Model != null) return file.Model;
        }
        return new SemanticBuilder(LuaParser.Parse(text, Workspace.ParserConfig), Workspace.Config).Build(Workspace, Symbols);
    }

    public IReadOnlyList<Location> FindReferencesInText(string text, int offset, string filePath = null)
    {
        var model = NavigationModel(text, ref filePath);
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
        var model = NavigationModel(text, ref filePath);
        return RenameInModel(model, text, offset, filePath, newName);
    }

    public IReadOnlyList<SemanticToken> SemanticTokens(string filePath,CancellationToken cancellation=default)
    {
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return [];
        }

        return BuildSemanticTokens(file.Model,cancellation);
    }

    public IReadOnlyList<SemanticToken> SemanticTokensInText(string text,CancellationToken cancellation=default)
    {
        var model = new SemanticBuilder(LuaParser.Parse(text, Workspace.ParserConfig), Workspace.Config).Build(Workspace, Symbols);
        return BuildSemanticTokens(model,cancellation);
    }

    public IReadOnlyList<SemanticDiagnostic> DiagnosticsFor(string filePath)
    {
        var file = Workspace.FindFile(filePath);
        if (file is null)
        {
            return [];
        }

        return CollectDiagnostics(file.Model);
    }

    public IReadOnlyList<SemanticDiagnostic> DiagnosticsInText(string text, string filePath = null)
    {
        var model = new SemanticBuilder(LuaParser.Parse(text, Workspace.ParserConfig), Workspace.Config).Build(Workspace, Symbols, filePath);
        return CollectDiagnostics(model);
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
        var model = new SemanticBuilder(LuaParser.Parse(text, Workspace.ParserConfig), Workspace.Config).Build(Workspace, Symbols);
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

    internal IReadOnlyList<Location> MemberDefinitionsInText(string text,int offset,string filePath)
    {
        if (text.Length == 0) return [];
        var model = NavigationModel(text,ref filePath);
        if (NavigationIdentifier(model,text,Math.Clamp(offset,0,text.Length-1)) is not { } id) return [];
        if (DynamicMember(model,id.Start,id.Name) is { } dynamicField) return [dynamicField.Location];
        return FieldOrigins(model,id.Name,id.Start).Select(t=>FieldDestination(model,filePath,t))
            .Where(loc=>loc != null).ToArray();
    }

    public Location GotoDefinitionInText(string text, int offset, string filePath = null)
    {
        var model = NavigationModel(text, ref filePath);
        return GotoInModel(model, text, offset, filePath);
    }

    private IReadOnlyList<CompletionItem> CompleteInModel(SemanticModel model, string text, int offset, string filePath)
    {
        if (!Workspace.Config.CompletionEnabled) return [];
        offset = Math.Clamp(offset, 0, text.Length);
        var ctx = CompletionContext.Detect(text, offset);
        var items = new List<CompletionItem>();

        if (ctx.Kind == CompletionContextKind.Member)
        {
            var tableType = InferMemberTarget(model, text, ctx);
            var receiver = text.Substring(ctx.PrefixStart, ctx.PrefixLength).Trim();
            var colon = text[offset - ctx.Filter.Length - 1] == ':';
            foreach (var (name, type) in model.Builder.LocalMethods(receiver, ctx.PrefixStart))
                items.Add(new() { Label = name, Kind = CompletionItemKind.Function, Detail = type.DisplayName, InsertText = name, Type = type });
            AddMembers(items, tableType, model);
            if (!colon) return Dedup(items);
            return Dedup(items.Where(item => item.Type is FunctionType).Select(item =>
            {
                var fn = (FunctionType)item.Type;
                var detail = fn.Params.Count == 0 || fn.Params[0].Vararg ? fn.DisplayName :
                    new FunctionType(fn.Params.Skip(1).ToArray(), fn.Returns, fn.Async).DisplayName;
                return new CompletionItem { Label = item.Label, InsertText = item.InsertText, Kind = CompletionItemKind.Function, Detail = detail, Type = fn };
            }).ToList());
        }

        if (ctx.Kind == CompletionContextKind.TypeName)
        {
            return Dedup(FileSymbols(model).CompleteTypeName(ctx.Filter).ToList());
        }

        var scope = model.RootScope.InnermostAt(Math.Max(0, offset - 1));
        foreach (var symbol in CollectScopeSymbols(scope))
        {
            if (Matches(symbol.Name, ctx.Filter))
            {
                items.Add(ToItem(symbol, filePath));
            }
        }

        foreach (var external in Symbols.UniqueValues)
            if (Matches(external.Name,ctx.Filter) && scope.Lookup(external.Name)==null)
                items.Add(new() { Label=external.Name, InsertText=external.Name, Type=external.Type,
                    Detail=external.Type.DisplayName, FilePath=external.FilePath, Range=external.Range,
                    Kind=external.Type is FunctionType?CompletionItemKind.Function:CompletionItemKind.Variable });
        foreach (var (name, type) in Workspace.Config.LoadStandardLibrary ? StdLib.GlobalMembers(Workspace.Config.RuntimeVersion) : [])
            if (Matches(name, ctx.Filter) && !items.Any(item => item.Label == name))
                items.Add(new() { Label = name, InsertText = name, Detail = type.DisplayName, Type = type,
                    Kind = type is FunctionType ? CompletionItemKind.Function : CompletionItemKind.Variable });
        items.AddRange(FileSymbols(model).CompleteTypeName(ctx.Filter));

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

    private HoverInfo DynamicMember(SemanticModel model,int start,string name)
    {
        var imports=Workspace.DynamicImports;
        if(imports==null) return null;
        bool Shadowed(SyntaxNode n)=>model.ResolveNameAt(n.Start) is {Kind:SymbolKind.Local or SymbolKind.Param};
        static SyntaxToken StringKey(SyntaxNode n)
        {
            var key=n.FirstChild(LuaSyntaxKind.LiteralExpr);
            return key?.FirstToken(LuaTokenKind.TkString) ?? key?.FirstToken(LuaTokenKind.TkLongString);
        }
        var access=model.SyntaxTree.Root.DescendantsAndSelf().FirstOrDefault(n=>n.SyntaxKind==LuaSyntaxKind.IndexExpr &&
            (n.FirstToken(LuaTokenKind.TkName)?.Start==start || StringKey(n) is { } token && token.Start<start && start<token.Range.End));
        if(access==null) return null;
        if(StringKey(access) is { } literal) name=SemanticModel.UnquoteLuaString(literal.Text);
        var file=imports.Resolve(Workspace,access,Shadowed);
        if(file!=null)
        {
            var title=Path.GetFileNameWithoutExtension(file.Path);
            var description=file.Text.TrimStart().Split(['\r','\n'],2)[0];
            var note=description.StartsWith("--") ? "\n\n"+System.Text.RegularExpressions.Regex.Replace(description.TrimStart('-',' '),@"([\\`*_{}\[\]()<>#+.!|~-])",@"\$1") : "";
            return new HoverInfo { Name=name,Kind="field",Type=file.ExportType,Location=Loc(file.Path,SourceRange.Empty,name),
                Contents=$"```lua\n(field) {name}: {title}\n```"+note };
        }
        var prefix=access.FirstChild(LuaSyntaxKind.IndexExpr);
        if(prefix==null || imports.Resolve(Workspace,prefix,Shadowed) is not { } facade ||
           RequireIndex.ForwardedOwner(Workspace,facade) is not { } module) return null;
        var root=module.Model.SyntaxTree.Root;
        var exports=root.FirstChild(LuaSyntaxKind.Block)?.ChildrenOfKind(LuaSyntaxKind.ReturnStat)
            .Select(r=>r.FirstChild(LuaSyntaxKind.NameExpr)?.NameText()).Distinct().ToArray();
        if(exports is not [string owner]) return null;
        foreach(var fn in root.FirstChild(LuaSyntaxKind.Block).ChildrenOfKind(LuaSyntaxKind.FuncStat))
        {
            var method=fn.FirstChild(LuaSyntaxKind.IndexExpr);
            if(method?.FirstChild(LuaSyntaxKind.NameExpr)?.NameText()!=owner || method.FirstToken(LuaTokenKind.TkName) is not { } token || token.Text!=name) continue;
            var args=fn.FirstChild(LuaSyntaxKind.ClosureExpr)?.FirstChild(LuaSyntaxKind.ParamList);
            var parameters=args?.ChildrenOfKind(LuaSyntaxKind.ParamName).Select(p=>new FunctionParam(p.NameText(),LuaType.Unknown)).ToArray() ?? [];
            var type=module.Model.FindClass(owner)?.Fields.FirstOrDefault(f=>f.Name==name)?.Type ?? new FunctionType(parameters,[]);
            var separator=method.FirstToken(LuaTokenKind.TkColon)!=null ? ":" : ".";
            return new HoverInfo { Name=name,Kind="method",Type=type,Location=Loc(module.Path,token.Range,name),
                Contents=$"```lua\nfunction {owner}{separator}{name}{args?.GetText()}\n```" };
        }
        return null;
    }

    private Location DescriptionTarget(SemanticModel model,string text,int offset,string filePath)
    {
        int a=text.LastIndexOf('\n',offset)+1,b=text.IndexOf('\n',offset);if(b<0)b=text.Length;
        var line=text[a..b];if(!line.TrimStart().StartsWith("---",StringComparison.Ordinal))return null;
        var mode=line.Contains(":lua:")?DescriptionSyntax.Rst:DescriptionSyntax.Myst;
        var parts=new DescriptionParser(line,mode,searchOffset:offset-a).ReferenceAt(offset-a);
        if(parts==null || parts.Count==0)return null;
        var target=string.Join('.',parts.Select(p=>p.Value));
        var owner=parts.Count>1?string.Join('.',parts.SkipLast(1).Select(p=>p.Value)):null;
        Location Find(SemanticModel m,string path)
        {
            foreach(var cls in m.Classes)
            {
                if(cls.Name==target)return Loc(path,cls.Range,target);
                if(cls.Name==owner && cls.Fields.FirstOrDefault(f=>f.Name==parts[^1].Value)?.Definition is {} token)return Loc(path,token.Range,parts[^1].Value);
            }
            return null;
        }
        if(Find(model,filePath) is {} local)return local;
        foreach(var file in Workspace.Files)if(file.Model!=null && file.Model!=model && Find(file.Model,file.Path) is {} link)return link;
        return null;
    }

    private Location GotoInModel(SemanticModel model, string text, int offset, string filePath)
    {
        if (text.Length == 0)
        {
            return null;
        }

        offset = Math.Clamp(offset, 0, text.Length - 1);
        if(DescriptionTarget(model,text,offset,filePath) is {} referenceTarget)return referenceTarget;
        // A module path is a single literal, even when its leaf shadows a local.
        if (FindRequireAt(model.SyntaxTree.Root, offset) is { } call &&
            SemanticModel.RequireStringToken(call) is { } literal &&
            literal.Start <= offset && offset < literal.End)
        {
            var pathName = SemanticModel.UnquoteLuaString(literal.Text);
            return Workspace.FindModule(pathName) is { } targetFile
                ? Loc(targetFile.Path, SourceRange.Empty, pathName) : null;
        }
        var ident = NavigationIdentifier(model,text,offset);
        if (ident is null)
        {
            return null;
        }

        var (start, name) = ident.Value;

        if (LabelLocations(model,filePath,start,name) is { } labels) return labels.FirstOrDefault(l=>l.IsDeclaration);
        if (DynamicMember(model,start,name) is { } dynamicField) return dynamicField.Location;
        var origins = FieldOrigins(model,name,start);
        if (origins.Length > 0)
            return origins.Length == 1 ? FieldDestination(model,filePath,origins[0]) : null;
        if (FindFactoryMethod(model,filePath,start,name) is { } inherited) return inherited.Location;
        if (model.Builder.FieldAt(start) is { } member) return Loc(filePath, member.Definition, name);
        if (AssignedSelfField(model,filePath,start,name) is {} assigned) return assigned.Location;
        if (model.ResolveNameAt(start) is { } resolved)
        {
            return Loc(resolved.FilePath ?? filePath, resolved.Range, resolved.Name);
        }

        var scope = model.RootScope.InnermostAt(start);
        if (FileSymbols(model).FindValue(name) is { } external && model.SyntaxTree.Root.Descendants().Any(n=>
            n.Start==start && n.SyntaxKind==LuaSyntaxKind.NameExpr && n.NameText()==name))
            return Loc(external.FilePath,external.Range,name);
        if (scope.Lookup(name) is { } local && local.Kind!=SymbolKind.Label)
        {
            return Loc(local.FilePath ?? filePath, local.Range, local.Name);
        }

        if (IsMemberAccess(text, start, out var receiverStart, out var receiverLen))
        {
            var receiver = text.Substring(receiverStart, receiverLen);
            var recvIdent = TakeIdent(receiver);
            var recvType = TypeOfName(model, scope, recvIdent);
            var field = FindField(recvType, name, model);
            if (field is not null)
            {
                var cls = NamedName(recvType) is { } cn ? FileSymbols(model).FindClass(cn) : null;
                if (field.Definition is { } definition)
                {
                    var root = definition.Parent;
                    while (root.Parent != null) root = root.Parent;
                    var path = ReferenceEquals(root.Green,model.SyntaxTree.Root.Green) ? filePath :
                        Workspace.Files.FirstOrDefault(f=>ReferenceEquals(f.Model?.SyntaxTree.Root.Green,root.Green))?.Path;
                    return path == null && !ReferenceEquals(root.Green,model.SyntaxTree.Root.Green) ? null : Loc(path,definition.Range,field.Name);
                }
                if (field.DeclaringClass is { } declaring) cls = FileSymbols(model).FindClass(declaring) ?? cls;
                return Loc(cls?.FilePath ?? filePath, field.Range, field.Name);
            }
        }

        if (!IsMemberAccess(text,start,out _,out _) && FileSymbols(model).FindValue(name) is { } global)
            return Loc(global.FilePath,global.Range,global.Name);
        if (FileSymbols(model).FindClass(name) is { } clsHit)
        {
            return Loc(clsHit.FilePath ?? filePath, clsHit.Range, clsHit.Name);
        }

        if (FileSymbols(model).FindAlias(name) is { } alias)
        {
            return Loc(alias.FilePath ?? filePath, alias.Range, alias.Name);
        }

        if (FileSymbols(model).FindEnum(name) is { } en)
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
        var end = ctx.PrefixStart + ctx.PrefixLength;
        var nested = model.SyntaxTree.Root.Descendants().FirstOrDefault(n =>
            n.SyntaxKind == LuaSyntaxKind.IndexExpr && n.Start < ctx.PrefixStart && n.End == end);
        if (nested != null) return model.Builder.InferExpr(nested, model.RootScope.InnermostAt(nested.Start));
        var prefix = text.Substring(ctx.PrefixStart, ctx.PrefixLength).Trim();
        var ident = TakeIdent(prefix);
        if (ident.Length == 0)
        {
            return LuaType.Unknown;
        }

        var scope = model.RootScope.InnermostAt(ctx.PrefixStart);
        var flow = model.Builder.TableAt(ctx.PrefixStart);
        return flow ?? TypeOfName(model, scope, ident);
    }

    private LuaType TypeOfName(SemanticModel model, Scope scope, string name)
    {
        if (Workspace.Config.LoadStandardLibrary && StdLib.IsLibrary(name,Workspace.Config.RuntimeVersion) && scope.Lookup(name) == null)
        {
            return new NamedType(name);
        }

        if (name == "self")
        {
            var self = scope.Lookup("self") ?? model.RootScope.Lookup("self");
            if (self is not null)
            {
                return Unwrap(self.Type);
            }
        }

        var symbol = scope.Lookup(name) ?? FileSymbols(model).FindValue(name);
        if (symbol is not null)
        {
            return Unwrap(symbol.Type);
        }

        if (FileSymbols(model).FindClass(name) is not null || FileSymbols(model).FindEnum(name) is not null)
        {
            return LuaType.Named(name);
        }

        if (FileSymbols(model).FindAlias(name) is { } alias)
        {
            return alias.Type;
        }

        return LuaType.Unknown;
    }

    private static LuaType MemberView(LuaType type)
    {
        if (type is CSequence { Pointer: true } pointer) type = pointer.Element;
        if (type is FunctionType { IsCFunctionPointer:true }) return StdLib.CallbackMethods;
        return type is CRecord record ? new ObjectType(record.Members.ToArray()) : type;
    }

    private void AddMembers(List<CompletionItem> items, LuaType tableType, SemanticModel model)
    {
        tableType = MemberView(Unwrap(tableType));
        if (tableType is NullableType optional) tableType = optional.Inner;
        if (tableType is UnionType or IntersectionType)
        {
            var parts = tableType is UnionType union ? union.Types : ((IntersectionType)tableType).Types;
            var branches = new List<CompletionItem>();
            foreach (var part in parts)
            {
                var component = new List<CompletionItem>();
                AddMembers(component,part,model);
                branches.AddRange(component.DistinctBy(i => i.Label));
            }
            foreach (var group in branches.GroupBy(i=>i.Label))
            {
                var merged = ClassMembers.Combine(tableType,group.Select(i=>i.Type ?? LuaType.Unknown));
                items.Add(new CompletionItem { Label=group.Key, InsertText=group.Key, Type=merged,
                    Detail=merged.DisplayName, Kind=group.First().Kind });
            }
            return;
        }
        if (tableType is NamedType or GenericType)
        {
            var scoped=FileSymbols(model);
            foreach (var field in ClassMembers.Resolve(tableType, name => model.Classes.FirstOrDefault(c => c.Name == name) ?? scoped.FindClass(name), name => model.Aliases.FirstOrDefault(a=>a.Name==name) ?? scoped.FindAlias(name)).Concat(StandardMembers(ClassMembers.Name(tableType), Workspace.Config.RuntimeVersion)))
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
                    Kind = field.ValueType is FunctionType ? CompletionItemKind.Function : CompletionItemKind.Field,
                    Detail = field.ValueType.DisplayName,
                    InsertText = field.Name,
                    Type = field.ValueType,
                });
            }
        }
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SemanticModel,GlobalSymbolTable> _fileViews = new();
    private GlobalSymbolTable FileSymbols(SemanticModel model) =>
        _fileViews.GetValue(model, m => Symbols.ForFile(m.SyntaxTree.Root,Workspace.Files.FirstOrDefault(f=>f.Model==m)?.Path));

    private FieldSymbol FindField(LuaType type, string name, SemanticModel model)
    {
        type = MemberView(Unwrap(type));
        if (type is NamedType or GenericType)
        {
            return ClassMembers.Resolve(type, FileSymbols(model).FindClass, FileSymbols(model).FindAlias).FirstOrDefault(f => f.Name == name)
                ?? StandardMembers(ClassMembers.Name(type), Workspace.Config.RuntimeVersion).FirstOrDefault(f => f.Name == name);
        }

        if (type is ObjectType obj)
        {
            var f = obj.Fields.FirstOrDefault(x => x.Name == name);
            if (f?.Name is not null)
            {
                return new() { Name = f.Name, Type = f.ValueType, Definition=f.Definition, Range = f.Definition?.Range ?? default, Optional = f.Optional };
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
        var model = new SemanticBuilder(LuaParser.Parse(text, Workspace.ParserConfig), Workspace.Config).Build(Workspace, Symbols);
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
        var model = new SemanticBuilder(LuaParser.Parse(text, Workspace.ParserConfig), Workspace.Config).Build(Workspace, Symbols);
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

        var args = model.SyntaxTree.Root.DescendantsAndSelf().FirstOrDefault(n =>
            n.SyntaxKind == LuaSyntaxKind.CallArgList && n.FirstToken(LuaTokenKind.TkLeftParen)?.Start == calleeEnd);
        if (args?.Parent is { } call && call.ChildNodes().FirstOrDefault() is { } target)
        {
            var scope = model.RootScope.InnermostAt(target.Start);
            var targetType = Unwrap(model.Builder.InferExpr(target, scope));
            if (model.Builder.CallTarget(targetType,target) is { } signature)
            {
                var choices = new List<FunctionType>();
                var selected = model.Builder.Instantiate(signature, call, scope, choices);
                var active = choices.FindIndex(f => ReferenceEquals(f, selected));
                var colon = target.FirstToken(LuaTokenKind.TkColon) != null;
                var index = args.ChildTokens().Count(t => t.TokenKind == LuaTokenKind.TkComma && t.Start < offset);
                var candidates = choices.Select(f => DescribeSignature(
                    colon && f.Params.Count > 0 && !f.Params[0].Vararg
                        ? new FunctionType(f.Params.Skip(1).ToArray(), f.Returns, f.Async) : f, index)).ToArray();
                if (active<0 || active>=candidates.Length) return DescribeSignature(selected,index);
                var current = candidates[active];
                var callee=target.GetText().Trim();
                var callback=callee=="pcall" && scope.Lookup(callee)==null && Workspace.Config.LoadStandardLibrary &&
                    args.ChildNodes().FirstOrDefault() is {} argument ? model.InferExpression(argument) as FunctionType : null;
                return new SignatureHelp { Callee=callee,ProtectedCallback=callback, Definition = SemanticBuilder.FunctionTarget(Workspace,model,target),
                    Label = current.Label, Parameters = current.Parameters,
                    ActiveParameter = current.ActiveParameter, ActiveSignature = active, Candidates = candidates };
            }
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

            fn = FindField(recvType, name, model)?.Type as FunctionType;
        }
        else
        {
            var symbol = model.RootScope.InnermostAt(start).Lookup(name);
            var callee = Unwrap(symbol?.Type ?? FileSymbols(model).FindValue(name)?.Type ?? (Workspace.Config.LoadStandardLibrary ? StdLib.FindGlobal(name, Workspace.Config.RuntimeVersion) : null) ?? LuaType.Unknown);
            fn = callee as FunctionType ?? StdLib.ConstructorOf(callee);
        }

        if (fn is null)
        {
            return null;
        }

        return DescribeSignature(fn, activeParam);
    }

    private static SignatureHelp DescribeSignature(FunctionType fn, int activeParam)
    {
        return new()
        {
            Label = fn.DisplayName,
            ActiveParameter = Math.Clamp(activeParam, 0, Math.Max(0, fn.Params.Count - 1)),
            Parameters = fn.Params.Select(p => new SignatureParameter
            {
                Name = p.Vararg && string.IsNullOrEmpty(p.Name) ? "..." : p.Name,
                Label = p.ToString(),
                Documentation = p.Type.DisplayName,
            }).ToArray(),
        };
    }

    private HoverInfo HoverInModel(SemanticModel model, string text, int offset, Location loc)
    {
        var ident = text.Length == 0 ? null : NavigationIdentifier(model,text, Math.Clamp(offset, 0, text.Length - 1));
        if (ident is null)
        {
            return null;
        }

        var (start, name) = ident.Value;
        var scope = model.RootScope.InnermostAt(start);
        if (DynamicMember(model,start,name) is { } dynamicField) return dynamicField;
        LuaType type = null;
        string kind = "variable";
        if (model.Builder.DeclaredFields(name,start:start).FirstOrDefault() is { Definition:not null } declared)
        {
            type = declared.Type;
            kind = "field";
        }
        else if (model.Builder.FieldAt(start) is { } member)
        {
            type = member.Type;
            kind = "field";
        }
        else if (scope.Lookup(name) is { } symbol)
        {
            type = Unwrap(symbol.Type);
            kind = symbol.Kind.ToString().ToLowerInvariant();
        }
        else if (IsMemberAccess(text, start, out var rs, out var rl))
        {
            var recv = TakeIdent(text.Substring(rs, rl));
            var recvType = TypeOfName(model, scope, recv);
            var field = FindField(recvType, name, model);
            if (field is not null)
            {
                type = field.Type;
                kind = "field";
            }
        }
        else if (FileSymbols(model).FindValue(name) is { } external)
        {
            type=Unwrap(external.Type);
            kind=type is FunctionType ? "function" : "global";
        }
        else if (FileSymbols(model).FindAlias(name) is { } alias)
        {
            type=alias.Type;
            kind="alias";
        }
        else if (FileSymbols(model).FindEnum(name) is { } enumeration)
        {
            type=LuaType.Named(enumeration.Name);
            kind="enum";
        }
        else if (FileSymbols(model).FindClass(name) is { } cls)
        {
            type = LuaType.Named(cls.Name);
            kind = "class";
        }

        else if ((Workspace.Config.LoadStandardLibrary ? StdLib.FindGlobal(name, Workspace.Config.RuntimeVersion) : null) is { } builtin)
        {
            type = builtin;
            kind = builtin is FunctionType ? "function" : "variable";
        }

        if ((type==null || type==LuaType.Unknown) && FindFactoryMethod(model,Workspace.Files.FirstOrDefault(f=>f.Model==model)?.Path,start,name) is { } inherited)
            return new HoverInfo { Name=name,Kind="method",Type=inherited.Type,Location=inherited.Location,
                Contents=$"```lua\nfunction {inherited.Signature}\n```" };
        if ((type==null || type==LuaType.Unknown) && AssignedSelfField(model,loc?.FilePath,start,name) is {} assigned) return assigned;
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

        return MatchesCompletionWord(prefix,name);
    }

    public static bool MatchesCompletionWord(string key,string candidate)
    {
        if (key.Length==0) return true;
        if (candidate.Length==0) return false;
        if (key[0]=='_' && candidate[0]=='_') return true;
        var first=System.Text.Rune.ToLowerInvariant(System.Text.Rune.GetRuneAt(key,0));
        System.Text.Rune previous=default;
        static bool Latin(System.Text.Rune c)=>c.IsAscii && char.IsAsciiLetter((char)c.Value);
        foreach(var current in candidate.EnumerateRunes())
        {
            bool boundary=previous.Value is 0 or '_' || Latin(current)!=Latin(previous) ||
                System.Text.Rune.IsUpper(current) && System.Text.Rune.IsLower(previous);
            if (boundary && System.Text.Rune.ToLowerInvariant(current)==first)
            {
                var letters=candidate.ToLowerInvariant().EnumerateRunes().ToHashSet();
                return key.ToLowerInvariant().EnumerateRunes().All(letters.Contains);
            }
            previous=current;
        }
        return false;
    }

    private static (int Start, string Name)? NavigationIdentifier(SemanticModel model,string text,int offset)
    {
        var field = model.Builder.DeclaredFields(null,start:offset).FirstOrDefault();
        return field.Definition != null ? (field.Site.Start,SemanticBuilder.MemberToken(field.Definition).Name) : IdentifierAt(text,offset);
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

    private static GreenElement DefinitionTree(SyntaxToken token)
    {
        var node=token.Parent;
        while (node.Parent!=null) node=node.Parent;
        return node.Green;
    }

    // A re-export has two identities: navigation follows the module, edits keep the field.
    private Location FieldDestination(SemanticModel model,string filePath,SyntaxToken token)
    {
        var declaration=DeclaredLocation(model,filePath,token);
        if(declaration==null || token.Parent is not { SyntaxKind: LuaSyntaxKind.TableFieldAssign } field ||
           field.ChildNodes().LastOrDefault(n=>SemanticModel.IsExpression(n.SyntaxKind)) is not { SyntaxKind: LuaSyntaxKind.CallExpr or LuaSyntaxKind.RequireCallExpr } call ||
           call.ChildNodes().FirstOrDefault(n=>SemanticModel.IsExpression(n.SyntaxKind)) is not { SyntaxKind: LuaSyntaxKind.NameExpr } callee ||
           callee.GetText().Trim()!="require" || SemanticModel.ReadRequireModule(call) is not { } module)
            return declaration;
        var owner=ReferenceEquals(DefinitionTree(token),model.SyntaxTree.Root.Green) ? model : Workspace.FindFile(declaration.FilePath)?.Model;
        if(owner==null || owner.ResolveNameAt(callee.Start) is { Kind: SymbolKind.Local or SymbolKind.Param } ||
           owner.InferExpression(call) is not ModuleType imported || imported.ModuleName!=module)
            return declaration;
        return Workspace.FindModule(module) is { } target ? Loc(target.Path,SourceRange.Empty,module) : declaration;
    }

    private Location DeclaredLocation(SemanticModel model,string filePath,SyntaxToken token)
    {
        var tree=DefinitionTree(token);
        var (name,range) = SemanticBuilder.MemberToken(token);
        if (ReferenceEquals(tree,model.SyntaxTree.Root.Green)) return Loc(filePath,range,name);
        var file=Workspace.Files.FirstOrDefault(f=>ReferenceEquals(f.Model?.SyntaxTree.Root.Green,tree));
        return file==null ? null : Loc(file.Path,range,name);
    }

    private static SyntaxToken[] FieldOrigins(SemanticModel model,string name,int start) =>
        model.Builder.DeclaredFields(name,start:start).Select(f=>f.Definition)
            .DistinctBy(t=>(DefinitionTree(t),t.Start)).ToArray();

    private IReadOnlyList<Location> DeclaredReferences(SemanticModel model,string filePath,int start,string name,string replacement)
    {
        var origins=FieldOrigins(model,name,start);
        if (origins.Length==0) return null;
        if (replacement!=null && origins.Length!=1) return [];
        var targets=origins.Select(t=>(DefinitionTree(t),t.Start)).ToHashSet();
        var result=new List<Location>();
        foreach (var origin in origins)
        {
            var declaration=DeclaredLocation(model,filePath,origin);
            if (declaration==null) return [];
            result.Add(new Location { FilePath=declaration.FilePath, Range=declaration.Range, Name=name, IsDeclaration=true });
        }
        var models=Workspace.Files.Where(f=>f.Model!=null && !string.Equals(f.Path,filePath,StringComparison.OrdinalIgnoreCase))
            .Select(f=>(Model:f.Model,Path:f.Path)).Prepend((Model:model,Path:filePath));
        foreach (var doc in models)
        foreach (var item in doc.Model.Builder.DeclaredFields(name,replacement))
        {
            if (!targets.Contains((DefinitionTree(item.Definition),item.Definition.Start))) continue;
            if (item.Conflict) return [];
            if (result.Any(r=>r.FilePath==(doc.Path ?? "") && r.Range.Equals(item.Site))) continue;
            result.Add(new Location { FilePath=doc.Path ?? "", Range=item.Site, Name=name, VariableKey=item.VariableKey });
        }
        return result;
    }

    private IReadOnlyList<Location> FindReferencesInModel(SemanticModel model, string text, int offset, string filePath,string replacement=null)
    {
        var ident = text.Length == 0 ? null : NavigationIdentifier(model,text, Math.Clamp(offset, 0, text.Length - 1));
        if (ident is null)
        {
            return [];
        }

        var (start, name) = ident.Value;
        if (LabelLocations(model,filePath,start,name,replacement) is { } labels) return labels;
        if (DeclaredReferences(model,filePath,start,name,replacement) is { } declared) return declared;
        if (model.Builder.FieldAt(start) is { } member)
            return member.Uses.Select(range => Loc(filePath, range, name)).ToArray();
        var decl = model.ResolveNameAt(start) ?? model.RootScope.InnermostAt(start).Lookup(name);
        if (Symbols.FindValue(name) is { } provider && Workspace.FindFile(filePath ?? "")?.Model == model)
        {
            var site = model.SyntaxTree.Root.Descendants().FirstOrDefault(n =>
                n.Start == start && n.SyntaxKind == LuaSyntaxKind.NameExpr && n.NameText() == name);
            if (site != null)
            {
                decl = model.ResolveNameAt(site.Start);
                if (decl == null || decl.Kind == SymbolKind.Global)
                {
                    var matches = new List<Location> { Loc(provider.FilePath, provider.Range, name) };
                    foreach (var file in Workspace.Files)
                    foreach (var use in file.Model.SyntaxTree.Root.Descendants())
                    {
                        if (use.SyntaxKind != LuaSyntaxKind.NameExpr || use.NameText() != name) continue;
                        if (file.Path == provider.FilePath && use.Start == provider.Range.Start) continue;
                        var bound = file.Model.ResolveNameAt(use.Start);
                        if (bound != null && bound.Kind != SymbolKind.Global) continue;
                        matches.Add(Loc(file.Path, new SourceRange(use.Start, name.Length), name));
                    }
                    return matches;
                }
            }
        }
        var results = new List<Location>();
        if (decl is not null)
        {
            results.Add(new() { FilePath = filePath ?? decl.FilePath ?? "", Range = decl.Range, Name = name });
        }

        if (decl?.Kind is SymbolKind.Local or SymbolKind.Param)
        {
            foreach (var (position, target) in model.NameRefs)
                if (ReferenceEquals(target, decl) && position != decl.Range.Start)
                    results.Add(Loc(filePath, new SourceRange(position, name.Length), name));
            return results;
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

        if (model.Builder.CBindingAt(offset) is { } c && (c.IsType && (!c.RenameType || c.Ambiguous || new CDeclarations().Resolve(newName)!=LuaType.Unknown) || c.Names.Contains(newName) ||
            !char.IsAsciiLetter(newName[0]) && newName[0] != '_' || newName.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch != '_') ||
            Keywords.Contains(newName) || newName is "struct" or "typedef" or "union" or "enum" or "int" or "double" or "float" or "void" or
            "auto" or "case" or "char" or "const" or "continue" or "default" or "extern" or "inline" or "long" or "register" or "restrict" or
            "short" or "signed" or "sizeof" or "static" or "switch" or "unsigned" or "volatile" or "_Bool" or "_Complex" or "_Imaginary")) return null;
        if (Keywords.Contains(newName)) return null;
        if (char.IsDigit(newName[0])) return RenameIntegerIndex(model,text,offset,filePath,newName);
        if (RenameAnnotatedSymbol(model,text,offset,filePath,newName) is {} annotated) return annotated;
        var refs = FindReferencesInModel(model, text, offset, filePath,newName);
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
                : Workspace.FindFile(path)?.Text ?? (File.Exists(path) ? Workspace.ReadSource(path) : text);
            var changes = group
                .OrderByDescending(r => r.Range.Start)
                .Select(r => new TextEdit { Range = r.Range, NewText = r.VariableKey ? $"'{newName}'" : newName, FilePath = path })
                .ToList();
            edit.Changes[path] = changes;
            _ = docText;
        }

        return edit;
    }

    private IReadOnlyList<SemanticToken> BuildSemanticTokens(SemanticModel model,CancellationToken cancellation)
    {
        var tokens = new List<SemanticToken>();
        foreach (var node in model.SyntaxTree.Root.DescendantsAndSelf())
        {
            foreach (var token in node.ChildTokens())
            {
                cancellation.ThrowIfCancellationRequested();
                var type = ClassifyToken(model,node,token);
                var modifier=token.TokenKind.IsKeyword()?SemanticTokenModifier.DefaultLibrary:SemanticTokenModifier.None;
                if(node.SyntaxKind==LuaSyntaxKind.DocTagReturnOverload && token.Text=="return_overload")
                {type=SemanticTokenType.Keyword;modifier=SemanticTokenModifier.Documentation;}
                else if(node.SyntaxKind is LuaSyntaxKind.TypeName or LuaSyntaxKind.DocMappedKey && token.TokenKind==LuaTokenKind.TkName)
                {
                    type=SemanticTokenType.Type;
                    modifier=node.SyntaxKind==LuaSyntaxKind.DocMappedKey ? SemanticTokenModifier.Declaration : token.Text is "string" or "number" or "boolean" or "integer" or "thread" or "table" or "function" or "any"?SemanticTokenModifier.DefaultLibrary:SemanticTokenModifier.None;
                }
                else if(token.Text is "true" or "false" && node.SyntaxKind.ToString().StartsWith("Type",StringComparison.Ordinal)){type=SemanticTokenType.Type;modifier=SemanticTokenModifier.None;}
                else if(token.TokenKind==LuaTokenKind.TkName)
                {
                    if(node.SyntaxKind==LuaSyntaxKind.DocGenericParameter && node.Parent?.SyntaxKind==LuaSyntaxKind.DocMappedKey){type=SemanticTokenType.Type;modifier=SemanticTokenModifier.Declaration;}
                    else if(node.SyntaxKind==LuaSyntaxKind.LocalFuncStat || node.Parent?.SyntaxKind==LuaSyntaxKind.LocalFuncStat && node.SyntaxKind==LuaSyntaxKind.LocalName){type=SemanticTokenType.Function;modifier=SemanticTokenModifier.Declaration;}
                    else if(node.SyntaxKind==LuaSyntaxKind.LocalName && node.Parent?.FirstChild(LuaSyntaxKind.RequireCallExpr)!=null){type=SemanticTokenType.Class;modifier=SemanticTokenModifier.Readonly;}
                    else if(node.SyntaxKind==LuaSyntaxKind.NameExpr && node.Parent?.SyntaxKind==LuaSyntaxKind.IndexExpr && model.ResolveNameAt(token.Start)?.Syntax?.Parent?.FirstChild(LuaSyntaxKind.RequireCallExpr)!=null)type=SemanticTokenType.Namespace;
                    else if(node.SyntaxKind==LuaSyntaxKind.IndexExpr && node.Parent?.SyntaxKind==LuaSyntaxKind.CallExpr)type=SemanticTokenType.Method;
                }
                if(type!=null)tokens.Add(new(){Range=token.Range,Type=type.Value,Modifier=modifier});
            }
        }

        if (Workspace.Config.RenderDocumentationMarkup)
            HighlightExamples(model.SyntaxTree.Root,tokens,cancellation);
        tokens.Sort((a, b) => a.Range.Start.CompareTo(b.Range.Start));
        return tokens;
    }

    private void HighlightExamples(SyntaxNode root,List<SemanticToken> tokens,CancellationToken cancellation)
    {
        var text=root.GetText();
        var markup=new DocumentationMarkup(text,cancellation);
        if (markup.Examples.Count==0) return;
        var descriptions=root.DescendantsAndSelf().Where(n=>n.SyntaxKind==LuaSyntaxKind.DocDescription).ToArray();
        foreach (var (opening,language,lines) in markup.Examples)
        {
            cancellation.ThrowIfCancellationRequested();
            if (lines.Count==0 || !descriptions.Any(n=>n.Start<=opening && opening<n.End)) continue;
            // Remove only shared container indentation, keeping relative Lua indentation and UTF-16 offsets.
            int margin=lines.Select(l=>text.Substring(l.Start,l.Length)).Where(s=>!string.IsNullOrWhiteSpace(s))
                .Select(s=>s.Length-s.TrimStart().Length).DefaultIfEmpty(0).Min();
            for (int i=0;i<lines.Count && margin>0;i++)
            {
                var original=lines[i];
                int skip=Math.Min(margin,original.Length);
                lines[i]=new SourceRange(original.Start+skip,original.Length-skip);
            }
            var code=new System.Text.StringBuilder();
            var starts=new List<int>();
            foreach (var line in lines)
            {
                starts.Add(code.Length);
                code.Append(text,line.Start,line.Length).Append('\n');
            }
            var source=code.ToString();
            IEnumerable<(SourceRange Range,SemanticTokenType Type)> LuaTokens()
            {
            var lexed=new LuaLexer(source,Workspace.ParserConfig.LexerConfig).Tokenize()
                .Where(t=>t.Range.Length>0 && t.Kind is not (LuaTokenKind.TkWhitespace or LuaTokenKind.TkEndOfLine)).ToArray();
            for (int i=0;i<lexed.Length;i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var token=lexed[i];
                var kind=token.Kind;
                var type=kind switch
                {
                    LuaTokenKind.TkShortComment or LuaTokenKind.TkLongComment => SemanticTokenType.Comment,
                    LuaTokenKind.TkString or LuaTokenKind.TkLongString => SemanticTokenType.String,
                    LuaTokenKind.TkInt or LuaTokenKind.TkFloat or LuaTokenKind.TkComplex => SemanticTokenType.Number,
                    LuaTokenKind.TkName when i+1<lexed.Length && lexed[i+1].Kind==LuaTokenKind.TkLeftParen => SemanticTokenType.Function,
                    LuaTokenKind.TkName when i>0 && lexed[i-1].Kind is LuaTokenKind.TkDot or LuaTokenKind.TkColon => SemanticTokenType.Property,
                    LuaTokenKind.TkName => SemanticTokenType.Variable,
                    _ when kind.IsKeyword() => SemanticTokenType.Keyword,
                    _ => SemanticTokenType.Operator
                };
                yield return (token.Range,type);
            }
            }
            var overlay=new List<SemanticToken>();
            int row=0;
            var spans=language=="lua" ? LuaTokens() : ExampleLexer.Scan(source,language,cancellation);
            foreach (var token in spans)
            {
                var type=token.Type;
                while (row+1<starts.Count && starts[row+1]<=token.Range.Start) row++;
                for (int j=row;j<lines.Count && starts[j]<token.Range.End;j++)
                {
                    int from=Math.Max(0,token.Range.Start-starts[j]);
                    int to=Math.Min(lines[j].Length,token.Range.End-starts[j]);
                    if (from<to) overlay.Add(new SemanticToken {Range=new SourceRange(lines[j].Start+from,to-from),Type=type});
                }
            }
            if (overlay.Count==0) continue;
            tokens.RemoveAll(t=>t.Range.Start<lines[^1].End && t.Range.End>lines[0].Start &&
                lines.Any(l=>l.Start<t.Range.End && l.End>t.Range.Start));
            tokens.AddRange(overlay);
        }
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

        if (FileSymbols(model).FindClass(name) is not null)
        {
            return SemanticTokenType.Class;
        }

        if (FileSymbols(model).FindEnum(name) is not null)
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

    private IReadOnlyList<SemanticDiagnostic> CollectDiagnostics(SemanticModel model)
    {
        return model.Diagnostics;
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

    private IReadOnlyList<InlayHint> BuildInlayHints(SemanticModel model)
    {
        var config=Workspace.Config;
        if(!config.HintsEnabled) return [];
        var hints = new List<InlayHint>();
        if(config.IndexHint) hints.AddRange(model.Builder.IndexHints());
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

            var type = Unwrap(model.InferExpression(callee));
            var signature=type as FunctionType ?? (type as ObjectType)?.CallSignature;
            if(signature==null) continue;
            var fn=model.Builder.Instantiate(signature,node,model.RootScope.InnermostAt(callee.Start));
            if(fn.Async || signature.Async)
                hints.Add(new InlayHint { Offset=node.Start,Label="await",Kind=1,Tooltip=fn.DisplayName });
            if(config.MetaCallHint && type is ObjectType {Metatable:not null})
            {
                bool constructor=fn.Returns.FirstOrDefault() is ObjectType result && ReferenceEquals(result.Metatable,((ObjectType)type).Metatable)
                    && node.Parent?.SyntaxKind is LuaSyntaxKind.LocalStat or LuaSyntaxKind.AssignStat or LuaSyntaxKind.ReturnStat;
                hints.Add(new InlayHint { Offset=constructor?node.Start:callee.End, Label=constructor?"new":":call", Kind=1, Tooltip="__call: "+fn.DisplayName });
            }
            var i = callee.FirstToken(LuaTokenKind.TkColon)!=null && fn.Params.Count>0 && !fn.Params[0].Vararg ? 1 : 0;
            foreach (var arg in args.ChildNodes().Where(n => SemanticModel.IsExpression(n.SyntaxKind)))
            {
                if(fn.Params.Count==0 || i>=fn.Params.Count && !fn.Params[^1].Vararg && fn.Params[^1].Name!="...") break;
                var slot=Math.Min(i,fn.Params.Count-1);
                var p=fn.Params[slot];
                var name=p.Name=="..." || p.Vararg && string.IsNullOrEmpty(p.Name) ? $"var{i-slot}" : p.Name;
                if(config.EnumParamHint && model.Builder.EnumHint(p.Type,arg) is { } enumHint) hints.Add(enumHint);
                if (config.ParamHint && !string.IsNullOrEmpty(name) &&
                    !(arg.SyntaxKind==LuaSyntaxKind.NameExpr && arg.NameText()==p.Name))
                {
                    hints.Add(new InlayHint
                    {
                        Offset = arg.Range.Start,
                        Label = $"{name}:",
                        Tooltip = $"{name}: {p.Type.DisplayName}\n{fn.DisplayName}",
                        Kind = 2,
                    });
                }
                i++;
            }
        }

        static IEnumerable<Symbol> Scoped(Scope scope) => scope.Symbols.Concat(scope.Children.SelectMany(Scoped));
        foreach (var local in Scoped(model.RootScope))
        {
            if(local.Kind==SymbolKind.Param ? !config.ParamHint : local.Kind!=SymbolKind.Local || !config.LocalHint) continue;
            if(local.Syntax==null || local.Range.Length==0 || local.Name=="...") continue;
            if (local.Type.Equals(LuaType.Unknown) || local.Type.Equals(LuaType.Nil))
            {
                continue;
            }

            hints.Add(new()
            {
                Offset = local.Range.End,
                Label = $": {local.Type.DisplayName}",
                Tooltip = $"{local.Name}: {local.Type.DisplayName}",
                Kind = 1,
            });
        }

        return hints;
    }

    private static SyntaxNode FindRequireAt(SyntaxNode root, int offset)
    {
        SyntaxNode result = null;
        for (var node = root; node != null; node = node.ChildNodes().FirstOrDefault(n => n.Start <= offset && offset < n.End))
        {
            if (node.SyntaxKind == LuaSyntaxKind.RequireCallExpr) result = node;
        }
        return result;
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
