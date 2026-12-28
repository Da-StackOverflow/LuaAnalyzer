using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
    private static IEnumerable<Symbol> Declarations(Scope scope) => scope.Symbols.Concat(scope.Children.SelectMany(Declarations));

    private JsonNode FormatDocument(JsonNode request,bool onType=false)
    {
        if (_service == null || request?["textDocument"]?["uri"]?.GetValue<string>() is not string uri) return new JsonArray();
        var (text, path) = Doc(uri);
        FormatterSettings settings;
        try { settings=FormatterSettings.ForFile(path); }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException) { return new JsonArray(); }
        var options = request["options"];
        SourceRange? selection = null;
        if(onType)
        {
            if(!IsString(request["ch"],out var trigger) || request["position"]?.Deserialize<Position>(LspJson.Options) is not { } cursor)
                throw new JsonException();
            if(trigger!="\n" || cursor.Line<=0) return new JsonArray();
            var lines=LineIndex.Parse(text);
            int next=lines.GetOffset(cursor.Line,0,text);
            if(next<=0 || next>text.Length || text[next-1]!='\n') return new JsonArray();
            int start=lines.GetOffset(cursor.Line-1,0,text);
            int end=next-1;
            if(end>start && text[end-1]=='\r') end--;
            if(end<=start) return new JsonArray();
            selection=SourceRange.FromStartEnd(start,end);
        }
        else if (request["range"]?.Deserialize<Range>(LspJson.Options) is { } range)
        {
            var start = ToOffset(text,range.Start);
            var end = ToOffset(text,range.End);
            if (end <= start) return new JsonArray();
            selection = SourceRange.FromStartEnd(start,end);
        }
        int Number(string key,int fallback) => options?[key] is JsonValue v && v.TryGetValue<int>(out var n) && n>=0 ? n : fallback;
        LuaFormatter.Expansion Mode(string key,LuaFormatter.Expansion fallback) => options?[key] is JsonValue v && v.TryGetValue<string>(out var s) &&
            Enum.TryParse<LuaFormatter.Expansion>(s,true,out var mode) && Enum.IsDefined(mode) ? mode : fallback;
        bool Flag(string key,bool fallback) => options?[key] is JsonValue value && value.TryGetValue<bool>(out var result) ? result : fallback;
        var defaults=settings.Layout;
        var layout = defaults with {
            ReflowMultiline=Flag("reflowMultiline",defaults.ReflowMultiline),
            PreferCallArgsLayoutFromSource=Flag("preferCallArgsLayoutFromSource",defaults.PreferCallArgsLayoutFromSource),
            PreferTableLayoutFromSource=Flag("preferTableLayoutFromSource",defaults.PreferTableLayoutFromSource),
            PreferChainBreakOnStatementTail=Flag("preferChainBreakOnStatementTail",defaults.PreferChainBreakOnStatementTail),
            MaxBlankLines=Number("maxBlankLines",defaults.MaxBlankLines),
            PreferBinaryChainOperandPerLine=options?["preferBinaryChainOperandPerLine"] is JsonValue flag && flag.TryGetValue<bool>(out var enabled) ? enabled : defaults.PreferBinaryChainOperandPerLine,
            TableExpand=Mode("tableExpand",defaults.TableExpand),CallArgsExpand=Mode("callArgsExpand",defaults.CallArgsExpand),
            FuncParamsExpand=Mode("funcParamsExpand",defaults.FuncParamsExpand) };
        var edits = LuaFormatter.Edits(text,settings.ResolveParser(ServiceFor(uri)?.Workspace.ParserConfig),Number("tabSize",settings.Width),
            options?["insertSpaces"]?.GetValue<bool>() ?? settings.Spaces,selection,Number("maxLineWidth",settings.MaxLineWidth),layout);
        return JsonSerializer.SerializeToNode(edits.Select(e => new { range=ToRange(text,e.Range),newText=e.Text }),LspJson.Options);
    }

    private JsonNode InlineValues(JsonNode request)
    {
        var values = new JsonArray();
        if (_service == null || request?["textDocument"]?["uri"]?.GetValue<string>() is not string uri ||
            request["context"]?["stoppedLocation"]?["start"]?.Deserialize<Position>(LspJson.Options) is not { } stop) return values;
        var (text, _) = Doc(uri);
        var offset = ToOffset(text, stop);
        var root = LuaParser.Parse(text, _service.Workspace.ParserConfig).Root;
        var block = root.DescendantsAndSelf().Where(n => n.SyntaxKind == Block && n.Start <= offset && offset <= n.End).MinBy(n => n.Range.Length);
        if (block == null) return values;
        var owner = block.Parent?.SyntaxKind == ClosureExpr ? block.Parent : block;
        foreach (var node in owner.DescendantsAndSelf().Where(n => n.SyntaxKind is NameExpr or LocalName or ParamName))
        {
            var ancestor = node.Parent;
            while (ancestor != null && ancestor.Start != owner.Start && ancestor.SyntaxKind != ClosureExpr) ancestor = ancestor.Parent;
            if (ancestor?.SyntaxKind == ClosureExpr && ancestor.Start != owner.Start) continue;
            if (node.FirstToken(LuaTokenKind.TkName) is not { } token) continue;
            values.Add(JsonSerializer.SerializeToNode(new {range=ToRange(text,token.Range),variableName=token.Text,caseSensitiveLookup=true},LspJson.Options));
        }
        return values;
    }

    private JsonNode Implementations(JsonNode request)
    {
        var result = new JsonArray();
        var p = request?.Deserialize<TextDocumentPositionParams>(LspJson.Options);
        if (p == null || _service == null) return result;
        var (text,path) = Doc(p.TextDocument.Uri);
        var offset = ToOffset(text,p.Position);
        var workspace = _service.Workspace;
        if (workspace.FindFile(path)?.Model is not { } model) return result;
        var token = model.SyntaxTree.Root.DescendantsAndSelf().SelectMany(n => n.ChildTokens())
            .FirstOrDefault(t => t.TokenKind == LuaTokenKind.TkName && t.Start <= offset && offset < t.End);
        if (token == null) return result;
        static string Receiver(SemanticModel source,SyntaxNode index)
        {
            var node = index.ChildNodes().FirstOrDefault();
            if (node == null) return null;
            if (source.Builder.ReceiverClassName(node) is string declared) return declared;
            var type = node.SyntaxKind == NameExpr ? source.ResolveNameAt(node.Start)?.Type : null;
            type ??= source.InferExpression(node);
            return type switch { NamedType t => t.Name, GenericType { Base: NamedType t } => t.Name, _ => null };
        }
        var name = model.ResolveNameAt(token.Start)?.Type is NamedType typed ? typed.Name : token.Text;
        string member = null;
        var fieldOwner = model.Classes.FirstOrDefault(c => c.Fields.Any(f => f.Name == token.Text && f.Range.Start <= offset && offset < f.Range.End));
        if (fieldOwner != null) { name = fieldOwner.Name; member = token.Text; }
        else if (token.Parent is { SyntaxKind: IndexExpr } access && SemanticBuilder.NavigationKey(access)?.Start == token.Start)
        {
            name = Receiver(model,access);
            member = token.Text;
        }
        var classes = workspace.Files.Where(f => f.Model != null).SelectMany(f => f.Model.Classes.Select(c => (file:f,cls:c))).ToArray();
        if (!classes.Any(x => x.cls.Name == name)) return result;
        var derived = new HashSet<string> {name};
        bool changed;
        do
        {
            changed = false;
            foreach (var (_,cls) in classes)
                if (cls.Bases.Any(derived.Contains)) changed |= derived.Add(cls.Name);
        } while (changed);
        if (member != null)
        {
            foreach (var file in workspace.Files.Where(f => f.Model != null))
            {
                var root = file.Model.SyntaxTree.Root;
                foreach (var site in file.Model.Builder.MethodSites)
                {
                    if (site.Member != member || !derived.Contains(site.Class) || file.Model == model && site.Range.Start == token.Start) continue;
                    result.Add(JsonSerializer.SerializeToNode(new {uri=PathToUri(file.Path),range=ToRange(root.GetText(),site.Range)},LspJson.Options));
                }
            }
            return result;
        }
        foreach (var (file,cls) in classes.Where(x => x.cls.Name != name && derived.Contains(x.cls.Name)))
        {
            var root = file.Model.SyntaxTree.Root;
            var key = root.DescendantsAndSelf().SelectMany(n => n.ChildTokens()).FirstOrDefault(t => t.Start >= cls.Range.Start && t.End <= cls.Range.End && t.Text == cls.Name);
            result.Add(JsonSerializer.SerializeToNode(new {uri=PathToUri(file.Path),range=ToRange(root.GetText(),key?.Range ?? cls.Range)},LspJson.Options));
        }
        return result;
    }

    private JsonNode FunctionNavigation(string method, JsonNode request)
    {
        var result = new JsonArray();
        var uri = (request?["textDocument"] ?? request?["item"])?["uri"]?.GetValue<string>();
        if (uri == null) return result;
        var service = ServiceFor(uri);
        if (service == null) return result;
        var workspace = service.Workspace;
        var path = UriToPath(uri);
        if (path == null || workspace.FindFile(path)?.Model is not { } model) return result;
        var text = model.SyntaxTree.Root.GetText();
        var documents = workspace.Files.Where(f => f.Model != null).ToDictionary(f => f.Model,
            f => (Uri: PathToUri(f.Path), Text: f.Model.SyntaxTree.Root.GetText()));
        var functions = new Dictionary<(SemanticModel Model,int Start),(string Name,SourceRange Range,SourceRange Body)>();
        var uses = new List<((SemanticModel Model,int Start) Target,SemanticModel Source,SourceRange Range,int? Caller)>();
        foreach (var source in documents.Keys)
        {
            _requestToken.ThrowIfCancellationRequested();
            var symbols = Declarations(source.RootScope).Where(s => s.Syntax != null).ToArray();
            foreach (var node in source.SyntaxTree.Root.DescendantsAndSelf())
            {
                if (node.SyntaxKind == ClosureExpr)
                {
                    var owner = node.Parent;
                    var binding = SemanticBuilder.ClosureBinding(node);
                    var index = owner.SyntaxKind == FuncStat ? owner.FirstChild(IndexExpr) : binding;
                    var token = owner.SyntaxKind == TableFieldAssign ? SemanticBuilder.KeyToken(owner) :
                        index?.SyntaxKind == IndexExpr ? SemanticBuilder.NavigationKey(index) : binding?.FirstToken(LuaTokenKind.TkName);
                    var symbol = owner.SyntaxKind is LocalFuncStat or FuncStat ? symbols.FirstOrDefault(s => s.Syntax.Parent?.Range.Equals(owner.Range) == true) : null;
                    var selection = token?.Range ?? symbol?.Range ?? new SourceRange(node.Start,1);
                    functions[(source,node.Start)] = (token == null ? symbol?.Name ?? "<anonymous>" : SemanticModel.UnquoteLuaString(token.Text),selection,owner.Range);
                    continue;
                }
                if (node.SyntaxKind is not (NameExpr or IndexExpr) || node.Parent?.SyntaxKind == FuncStat) continue;
                var range = node.SyntaxKind == IndexExpr ? SemanticBuilder.NavigationKey(node)?.Range : node.Range;
                if (range == null || SemanticBuilder.FunctionTarget(workspace,source,node) is not { } target) continue;
                var parent = node.Parent;
                int? caller = null;
                if (parent?.SyntaxKind == CallExpr && parent.ChildNodes().FirstOrDefault()?.Start == node.Start)
                {
                    while (parent != null && parent.SyntaxKind != ClosureExpr) parent = parent.Parent;
                    caller = parent?.Start;
                }
                uses.Add((target,source,range.Value,caller));
            }
        }
        JsonNode Item((SemanticModel Model,int Start) id)
        {
            var f = functions[id];
            var doc = documents[id.Model];
            return JsonSerializer.SerializeToNode(new { name=f.Name,kind=12,uri=doc.Uri,
                range=ToRange(doc.Text,f.Body),selectionRange=ToRange(doc.Text,f.Range) },LspJson.Options);
        }
        if (method == "textDocument/codeLens")
        {
            foreach (var (id,f) in functions.Where(pair => pair.Key.Model == model && pair.Value.Name != "<anonymous>"))
            {
                var locations = uses.Where(u => u.Target == id && (u.Source != model || u.Range.Start != f.Range.Start))
                    .Select(u => new {uri=documents[u.Source].Uri,range=ToRange(documents[u.Source].Text,u.Range)}).ToArray();
                var range = ToRange(text,f.Range);
                var command = new {title=locations.Length == 1 ? "1 reference" : $"{locations.Length} references",command=_clientId == "vscode" ? "emmy.showReferences" : "editor.action.showReferences",arguments=new object[]{uri,range.Start,locations}};
                result.Add(JsonSerializer.SerializeToNode(new {range,command,data=new {uri,name=f.Name}},LspJson.Options));
            }
            return result;
        }
        var position = (request["position"] ?? request["item"]?["selectionRange"]?["start"])?.Deserialize<Position>(LspJson.Options);
        if (position == null) return result;
        int offset = ToOffset(text,position);
        bool Contains(SourceRange r) => r.Start <= offset && offset < r.End;
        var focus = functions.FirstOrDefault(p => p.Key.Model == model && Contains(p.Value.Range)).Key;
        if (focus.Model == null) focus = uses.FirstOrDefault(u => u.Source == model && Contains(u.Range)).Target;
        if (!functions.ContainsKey(focus)) return result;
        if (method == "textDocument/prepareCallHierarchy") { result.Add(Item(focus)); return result; }
        bool incoming = method == "callHierarchy/incomingCalls";
        var groups = new Dictionary<(SemanticModel,int),List<Range>>();
        foreach (var use in uses)
        {
            if (use.Caller is not int start) continue;
            var caller = (use.Source,start);
            if ((incoming ? use.Target : caller) != focus) continue;
            var other = incoming ? caller : use.Target;
            if (!functions.ContainsKey(other)) continue;
            if (!groups.TryGetValue(other,out var ranges)) groups[other]=ranges=[];
            ranges.Add(ToRange(documents[use.Source].Text,use.Range));
        }
        foreach (var (other,ranges) in groups)
            result.Add(new JsonObject { [incoming ? "from" : "to"]=Item(other), ["fromRanges"]=JsonSerializer.SerializeToNode(ranges,LspJson.Options) });
        return result;
    }
}
