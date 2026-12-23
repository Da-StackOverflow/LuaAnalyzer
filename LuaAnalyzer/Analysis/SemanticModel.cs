using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public sealed class SemanticModel
{
    public LuaSyntaxTree SyntaxTree { get; }
    public Scope RootScope { get; }
    public IReadOnlyList<ClassSymbol> Classes { get; }
    public IReadOnlyList<AliasSymbol> Aliases { get; }
    public IReadOnlyList<EnumSymbol> Enums { get; }
    public IReadOnlyList<SemanticDiagnostic> Diagnostics { get; }
    public IReadOnlyDictionary<int, Symbol> NameRefs { get; }
    public SemanticBuilder Builder { get; }

    public SemanticModel(
        LuaSyntaxTree tree,
        Scope rootScope,
        List<ClassSymbol> classes,
        List<AliasSymbol> aliases,
        List<EnumSymbol> enums,
        List<SemanticDiagnostic> diagnostics,
        Dictionary<int, Symbol> nameRefs,
        SemanticBuilder builder)
    {
        SyntaxTree = tree;
        RootScope = rootScope;
        Classes = classes;
        Aliases = aliases;
        Enums = enums;
        Diagnostics = diagnostics;
        NameRefs = nameRefs;
        Builder = builder;
    }

    public static SemanticModel Analyze(string text, ParserConfig config = null, Emmyrc emmyrc = null) =>
        Analyze(LuaParser.Parse(text, config), emmyrc);

    public static SemanticModel Analyze(LuaSyntaxTree tree, Emmyrc emmyrc = null)
    {
        var builder = new SemanticBuilder(tree, emmyrc ?? Emmyrc.Default);
        return builder.Build();
    }

    public Symbol FindSymbol(string name) => RootScope.Lookup(name);

    public ClassSymbol FindClass(string name) =>
        Classes.FirstOrDefault(c => c.Name == name);

    public LuaType InferAt(int offset)
    {
        foreach (var (start, symbol) in NameRefs)
        {
            if (start == offset)
            {
                return symbol.Type;
            }
        }

        return LuaType.Unknown;
    }

    public Symbol ResolveNameAt(int offset)
    {
        return NameRefs.GetValueOrDefault(offset);
    }

    public LuaType InferExpression(SyntaxNode expr) => Builder.InferExpr(expr, RootScope);

    public void RebindRequires(Workspace workspace) => Builder.RebindRequires(workspace);

    public void AttachWorkspace(Workspace workspace, GlobalSymbolTable globals = null) =>
        Builder.AttachWorkspace(workspace, globals);

    public static bool IsExpression(LuaSyntaxKind kind) => SemanticBuilder.IsExpr(kind);

    public static string ReadRequireModule(SyntaxNode call)
    {
        var argList = call.FirstChild(LuaSyntaxKind.CallArgList);
        SyntaxNode literal = argList?.FirstChild(LuaSyntaxKind.LiteralExpr)
                              ?? call.ChildNodes().FirstOrDefault(n => n.SyntaxKind == LuaSyntaxKind.LiteralExpr);
        var token = literal?.ChildTokens()
            .FirstOrDefault(t => t.TokenKind is LuaTokenKind.TkString or LuaTokenKind.TkLongString);
        if (token is null)
        {
            return null;
        }

        return UnquoteLuaString(token.Text);
    }

    public static string UnquoteLuaString(string text)
    {
        if (text.Length >= 2 && text[0] is '"' or '\'')
        {
            return text[1..^1];
        }

        if (text.StartsWith("[[", StringComparison.Ordinal) && text.EndsWith("]]", StringComparison.Ordinal))
        {
            return text[2..^2];
        }

        return text;
    }
}

public sealed class SemanticBuilder
{
    private readonly LuaSyntaxTree _tree;
    private readonly Emmyrc _emmyrc;
    private readonly Scope _root;
    private readonly List<ClassSymbol> _classes = [];
    private readonly List<AliasSymbol> _aliases = [];
    private readonly List<EnumSymbol> _enums = [];
    private readonly List<SemanticDiagnostic> _diagnostics = [];
    private readonly Dictionary<int, Symbol> _nameRefs = [];
    private readonly Dictionary<string, ClassSymbol> _classByName = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AliasSymbol> _aliasByName = new(StringComparer.Ordinal);
    private readonly List<PendingDoc> _pendingDocs = [];
    private Workspace _workspace;
    private GlobalSymbolTable _globals;

    private readonly record struct PendingDoc(SyntaxNode Comment, SourceRange OwnerRange, LuaSyntaxKind OwnerKind);

    public SemanticBuilder(LuaSyntaxTree tree, Emmyrc emmyrc = null)
    {
        _tree = tree;
        _emmyrc = emmyrc ?? Emmyrc.Default;
        _root = new Scope(null, tree.Root.Range);
    }

    public SemanticModel Build()
    {
        CollectDocsAndBindTypes(_tree.Root);
        BindLua(_tree.Root, _root);
        ResolveNameRefs(_tree.Root, _root);
        DiagnoseUndefinedGlobals(_tree.Root, _root);
        ApplyFlowNarrowing(_tree.Root, _root);
        DiagnoseTypeIssues(_tree.Root, _root);
        WalkCallsForDiagnostics(_tree.Root, _root);
        return new SemanticModel(_tree, _root, _classes, _aliases, _enums, _diagnostics, _nameRefs, this);
    }

    private void CollectDocsAndBindTypes(SyntaxNode root)
    {
        var comments = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.Comment).ToList();
        foreach (var comment in comments)
        {
            var owner = FindDocOwner(comment);
            _pendingDocs.Add(new(comment, owner.Range, owner.SyntaxKind));
            BindDocTags(comment, owner);
        }
    }

    private static SyntaxNode FindDocOwner(SyntaxNode comment)
    {
        var parent = comment.Parent;
        if (parent is null)
        {
            return null;
        }

        var following = NextNonTriviaNode(parent, comment);
        if (following is not null)
        {
            return following;
        }

        var preceding = PreviousInlineNode(parent, comment);
        if (preceding is not null)
        {
            return preceding;
        }

        return parent.SyntaxKind is LuaSyntaxKind.LocalStat or LuaSyntaxKind.LocalFuncStat
                                                            or LuaSyntaxKind.FuncStat or LuaSyntaxKind.AssignStat or LuaSyntaxKind.GlobalStat
            ? parent
            : null;
    }

    private static SyntaxNode NextNonTriviaNode(SyntaxNode parent, SyntaxNode comment)
    {
        var seen = false;
        foreach (var child in parent.Children)
        {
            if (ReferenceEquals(child, comment))
            {
                seen = true;
                continue;
            }

            if (!seen)
            {
                continue;
            }

            if (child is SyntaxToken)
            {
                continue;
            }

            if (child is SyntaxNode node)
            {
                if (node.SyntaxKind == LuaSyntaxKind.Comment)
                {
                    continue;
                }

                return node;
            }
        }

        return null;
    }

    private static SyntaxNode PreviousInlineNode(SyntaxNode parent, SyntaxNode comment)
    {
        SyntaxNode last = null;
        foreach (var child in parent.Children)
        {
            if (ReferenceEquals(child, comment))
            {
                return last;
            }

            if (child is SyntaxToken { TokenKind: LuaTokenKind.TkEndOfLine })
            {
                last = null;
                continue;
            }

            if (child is SyntaxNode node && node.SyntaxKind != LuaSyntaxKind.Comment)
            {
                last = node;
            }
        }

        return last;
    }

    private void BindDocTags(SyntaxNode comment, SyntaxNode owner)
    {
        ClassSymbol currentClass = null;
        foreach (var child in comment.ChildNodes())
        {
            switch (child.SyntaxKind)
            {
                case LuaSyntaxKind.DocTagClass:
                case LuaSyntaxKind.DocTagInterface:
                    currentClass = BindClass(child, isInterface: child.SyntaxKind == LuaSyntaxKind.DocTagInterface);
                    break;
                case LuaSyntaxKind.DocTagAlias:
                    BindAlias(child);
                    break;
                case LuaSyntaxKind.DocTagEnum:
                    BindEnum(child);
                    break;
                case LuaSyntaxKind.DocTagField:
                    BindField(child, currentClass);
                    break;
                case LuaSyntaxKind.DocTagParam:
                    BindParam(child, owner);
                    break;
                case LuaSyntaxKind.DocTagReturn:
                    BindReturn(child, owner);
                    break;
                case LuaSyntaxKind.DocTagType:
                    BindTypeTag(child, owner);
                    break;
            }
        }
    }

    private ClassSymbol BindClass(SyntaxNode tag, bool isInterface)
    {
        var name = tag.NameText() ?? "_";
        var symbol = new ClassSymbol
        {
            Name = name,
            Range = tag.Range,
            IsInterface = isInterface,
            Description = tag.Parent?.FirstChild(LuaSyntaxKind.DocDescription)?.GetText(),
        };

        var generics = tag.FirstChild(LuaSyntaxKind.DocGenericDeclareList);
        if (generics is not null)
        {
            foreach (var param in generics.ChildrenOfKind(LuaSyntaxKind.DocGenericParameter))
            {
                var n = param.NameText();
                if (n is not null)
                {
                    symbol.Generics.Add(n);
                }
            }
        }

        var bases = tag.FirstChild(LuaSyntaxKind.DocTypeList);
        if (bases is not null)
        {
            foreach (var t in bases.ChildNodes())
            {
                if (t.SyntaxKind == LuaSyntaxKind.TypeName)
                {
                    var n = t.NameText();
                    if (n is not null)
                    {
                        symbol.Bases.Add(n);
                    }
                }
            }
        }
        else
        {
            foreach (var t in tag.ChildNodes())
            {
                if (t.SyntaxKind == LuaSyntaxKind.TypeName && t.NameText() is { } n && n != name)
                {
                    symbol.Bases.Add(n);
                }
            }
        }

        _classes.Add(symbol);
        _classByName[name] = symbol;
        _root.Declare(new Symbol
        {
            Name = name,
            Kind = isInterface ? SymbolKind.Interface : SymbolKind.Class,
            Range = tag.Range,
            Type = LuaType.Named(name),
            Syntax = tag,
        });
        return symbol;
    }

    private void BindAlias(SyntaxNode tag)
    {
        var name = tag.NameText() ?? "_";
        var typeNode = tag.ChildNodes().FirstOrDefault(n => n.SyntaxKind != LuaSyntaxKind.DocGenericDeclareList
                                                            && n.SyntaxKind != LuaSyntaxKind.DocTypeFlag
                                                            && n.SyntaxKind != LuaSyntaxKind.DocDescription);
        var type = DocTypeBinder.Bind(typeNode);
        var alias = new AliasSymbol { Name = name, Type = type, Range = tag.Range };
        _aliases.Add(alias);
        _aliasByName[name] = alias;
        _root.Declare(new Symbol
        {
            Name = name,
            Kind = SymbolKind.Alias,
            Range = tag.Range,
            Type = type,
            Syntax = tag,
        });
    }

    private void BindEnum(SyntaxNode tag)
    {
        var name = tag.NameText() ?? "_";
        var typeNode = tag.ChildNodes().FirstOrDefault(n => n.SyntaxKind != LuaSyntaxKind.DocEnumFieldList
                                                            && n.SyntaxKind != LuaSyntaxKind.DocTypeFlag
                                                            && n.SyntaxKind != LuaSyntaxKind.DocDescription
                                                            && n.NameText() != name);
        var symbol = new EnumSymbol
        {
            Name = name,
            Range = tag.Range,
            BaseType = typeNode is null ? null : DocTypeBinder.Bind(typeNode),
        };
        var list = tag.FirstChild(LuaSyntaxKind.DocEnumFieldList);
        if (list is not null)
        {
            foreach (var field in list.ChildrenOfKind(LuaSyntaxKind.DocEnumField))
            {
                var n = field.FirstToken(LuaTokenKind.TkName)?.Text
                        ?? field.FirstToken(LuaTokenKind.TkString)?.Text
                        ?? field.FirstToken(LuaTokenKind.TkInt)?.Text;
                if (n is not null)
                {
                    symbol.Fields.Add((n, field.Range));
                }
            }
        }

        _enums.Add(symbol);
        _root.Declare(new()
        {
            Name = name,
            Kind = SymbolKind.Enum,
            Range = tag.Range,
            Type = LuaType.Named(name),
            Syntax = tag,
        });
    }

    private void BindField(SyntaxNode tag, ClassSymbol currentClass)
    {
        var name = tag.FirstToken(LuaTokenKind.TkName)?.Text;
        if (name is null)
        {
            return;
        }

        var optional = tag.FirstToken(LuaTokenKind.TkDocQuestion) is not null;
        var typeNode = tag.ChildNodes().LastOrDefault(n => n.SyntaxKind != LuaSyntaxKind.DocTypeFlag
                                                           && n.SyntaxKind != LuaSyntaxKind.DocDescription);
        var type = DocTypeBinder.Bind(typeNode);
        var field = new FieldSymbol { Name = name, Type = type, Range = tag.Range, Optional = optional };
        currentClass?.Fields.Add(field);
        if (currentClass is not null)
        {
            _root.Declare(new Symbol
            {
                Name = name,
                Kind = SymbolKind.Field,
                Range = tag.Range,
                Type = type,
                Syntax = tag,
                ContainerName = currentClass.Name,
            });
        }
    }

    private void BindParam(SyntaxNode tag, SyntaxNode owner)
    {
        var name = tag.FirstToken(LuaTokenKind.TkName)?.Text;
        if (name is null || owner is null)
        {
            return;
        }

        var typeNode = tag.ChildNodes().LastOrDefault(n => n.SyntaxKind != LuaSyntaxKind.DocDescription);
        var type = DocTypeBinder.Bind(typeNode);
        ApplyParamType(owner, name, type);
    }

    private static void BindReturn(SyntaxNode tag, SyntaxNode owner)
    {
        _ = tag;
        _ = owner;
    }

    private void BindTypeTag(SyntaxNode tag, SyntaxNode owner)
    {
        var typeNode = tag.ChildNodes().FirstOrDefault(n => n.SyntaxKind != LuaSyntaxKind.DocDescription);
        var type = DocTypeBinder.Bind(typeNode);
        if (owner is null)
        {
            return;
        }

        ApplyTypeToOwner(owner, type);
    }

    private void ApplyParamType(SyntaxNode owner, string name, LuaType type)
    {
        foreach (var param in owner.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.ParamName))
        {
            if (param.NameText() == name)
            {
                _pendingParamTypes[(owner, name)] = type;
                return;
            }
        }

        _pendingParamTypes[(owner, name)] = type;
    }

    private readonly Dictionary<(SyntaxNode Owner, string Name), LuaType> _pendingParamTypes = [];
    private readonly Dictionary<SyntaxNode, LuaType> _pendingOwnerTypes = [];

    private void ApplyTypeToOwner(SyntaxNode owner, LuaType type) => _pendingOwnerTypes[owner] = type;

    private void BindLua(SyntaxNode node, Scope scope)
    {
        switch (node.SyntaxKind)
        {
            case LuaSyntaxKind.Chunk:
            case LuaSyntaxKind.Block:
                foreach (var child in node.ChildNodes())
                {
                    BindLua(child, scope);
                }

                return;
            case LuaSyntaxKind.DoStat:
            case LuaSyntaxKind.WhileStat:
            case LuaSyntaxKind.RepeatStat:
            case LuaSyntaxKind.IfStat:
            case LuaSyntaxKind.ElseIfClauseStat:
            case LuaSyntaxKind.ElseClauseStat:
            case LuaSyntaxKind.ForStat:
            case LuaSyntaxKind.ForRangeStat:
            {
                var inner = new Scope(scope, node.Range);
                BindForHeader(node, inner);
                foreach (var child in node.ChildNodes())
                {
                    BindLua(child, child.SyntaxKind == LuaSyntaxKind.Block ? inner : scope);
                }

                return;
            }
            case LuaSyntaxKind.LocalStat:
                BindLocal(node, scope, FindLeadingDocs(node));
                break;
            case LuaSyntaxKind.LocalFuncStat:
                BindLocalFunc(node, scope);
                return;
            case LuaSyntaxKind.FuncStat:
                BindFunc(node, scope);
                return;
            case LuaSyntaxKind.AssignStat:
                BindAssign(node, scope);
                break;
            case LuaSyntaxKind.LabelStat:
            {
                var name = node.NameText();
                if (name is not null)
                {
                    scope.Declare(new Symbol
                    {
                        Name = name,
                        Kind = SymbolKind.Label,
                        Range = node.Range,
                        Type = LuaType.Never,
                        Syntax = node,
                    });
                }
                break;
            }
            case LuaSyntaxKind.ClosureExpr:
                BindClosure(node, scope);
                return;
        }

        foreach (var child in node.ChildNodes())
        {
            BindLua(child, scope);
        }
    }

    private void BindForHeader(SyntaxNode node, Scope scope)
    {
        if (node.SyntaxKind == LuaSyntaxKind.ForStat)
        {
            var name = node.FirstToken(LuaTokenKind.TkName);
            if (name is not null)
            {
                scope.Declare(new Symbol
                {
                    Name = name.Text,
                    Kind = SymbolKind.Local,
                    Range = name.Range,
                    Type = LuaType.Number,
                    Syntax = node,
                });
            }
        }
        else if (node.SyntaxKind == LuaSyntaxKind.ForRangeStat)
        {
            foreach (var token in node.ChildTokens().Where(t => t.TokenKind == LuaTokenKind.TkName))
            {
                if (token.Text is "in" or "do" or "for")
                {
                    continue;
                }

                scope.Declare(new()
                {
                    Name = token.Text,
                    Kind = SymbolKind.Local,
                    Range = token.Range,
                    Type = LuaType.Unknown,
                    Syntax = node,
                });
            }
        }
    }

    private IEnumerable<SyntaxNode> FindLeadingDocs(SyntaxNode node) =>
        _pendingDocs.Where(d => d.OwnerRange is { } range && range.Equals(node.Range) && d.OwnerKind == node.SyntaxKind)
            .Select(d => d.Comment);

    private LuaType TypeFromDocs(SyntaxNode node)
    {
        if (_pendingOwnerTypes.TryGetValue(node, out var tagged))
        {
            return tagged;
        }

        foreach (var comment in FindLeadingDocs(node))
        {
            var typeTag = comment.FirstChild(LuaSyntaxKind.DocTagType);
            var typeNode = typeTag?.ChildNodes().LastOrDefault(n => n.SyntaxKind != LuaSyntaxKind.DocDescription);
            if (typeNode is not null)
            {
                return DocTypeBinder.Bind(typeNode);
            }
        }

        return null;
    }

    private void BindLocal(SyntaxNode node, Scope scope, IEnumerable<SyntaxNode> _ = null)
    {
        var names = node.ChildrenOfKind(LuaSyntaxKind.LocalName).ToList();
        var values = CollectAssignValues(node);
        var tagged = TypeFromDocs(node);
        for (var i = 0; i < names.Count; i++)
        {
            var nameNode = names[i];
            var name = nameNode.NameText();
            if (name is null)
            {
                continue;
            }

            var type = tagged ?? (i < values.Count ? InferExpr(values[i], scope) : LuaType.Nil);
            scope.Declare(new Symbol
            {
                Name = name,
                Kind = SymbolKind.Local,
                Range = nameNode.Range,
                Type = type,
                Syntax = nameNode,
            });
        }
    }

    private void BindLocalFunc(SyntaxNode node, Scope scope)
    {
        var nameNode = node.FirstChild(LuaSyntaxKind.LocalName);
        var name = nameNode?.NameText();
        var closure = node.FirstChild(LuaSyntaxKind.ClosureExpr);
        CollectParamsFromDocs(node);
        var funcType = InferFunction(node, closure);
        if (name is not null && nameNode is not null)
        {
            scope.Declare(new Symbol
            {
                Name = name,
                Kind = SymbolKind.Local,
                Range = nameNode.Range,
                Type = funcType,
                Syntax = nameNode,
            });
        }

        if (closure is not null)
        {
            BindClosure(closure, scope, node);
        }
    }

    private void BindFunc(SyntaxNode node, Scope scope)
    {
        var nameExpr = node.FirstChild(LuaSyntaxKind.NameExpr) ?? node.FirstChild(LuaSyntaxKind.IndexExpr);
        var name = nameExpr?.NameText();
        var closure = node.FirstChild(LuaSyntaxKind.ClosureExpr);
        CollectParamsFromDocs(node);
        var funcType = InferFunction(node, closure);
        if (name is not null && nameExpr is not null && nameExpr.SyntaxKind == LuaSyntaxKind.NameExpr)
        {
            scope.Declare(new()
            {
                Name = name,
                Kind = SymbolKind.Global,
                Range = nameExpr.Range,
                Type = funcType,
                Syntax = nameExpr,
            });
        }

        if (closure is not null)
        {
            BindClosure(closure, scope, node, implicitSelf: IsMethodDefinition(node));
        }
    }

    private static bool IsMethodDefinition(SyntaxNode funcStat)
    {
        foreach (var child in funcStat.ChildNodes())
        {
            if (child.SyntaxKind != LuaSyntaxKind.IndexExpr)
            {
                continue;
            }

            if (child.FirstToken(LuaTokenKind.TkColon) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private LuaType InferSelfType(SyntaxNode owner)
    {
        if (owner is null)
        {
            return LuaType.Table;
        }

        foreach (var child in owner.ChildNodes())
        {
            if (child.SyntaxKind != LuaSyntaxKind.IndexExpr && child.SyntaxKind != LuaSyntaxKind.NameExpr)
            {
                continue;
            }

            var name = child.NameText();
            if (name is not null && (_classByName.ContainsKey(name) || _globals?.FindClass(name) is not null))
            {
                return LuaType.Named(name);
            }

            var nested = child.ChildNodes().FirstOrDefault();
            var nestedName = nested?.NameText() ?? name;
            if (nestedName is not null && (_classByName.ContainsKey(nestedName) || _globals?.FindClass(nestedName) is not null))
            {
                return LuaType.Named(nestedName);
            }

            if (nestedName is not null)
            {
                return LuaType.Named(nestedName);
            }
        }

        return LuaType.Table;
    }

    private void BindAssign(SyntaxNode node, Scope scope)
    {
        var names = node.ChildrenOfKind(LuaSyntaxKind.NameExpr).ToList();
        var values = CollectAssignValues(node);
        for (var i = 0; i < names.Count; i++)
        {
            var nameNode = names[i];
            var name = nameNode.NameText();
            if (name is null)
            {
                continue;
            }

            if (scope.Lookup(name) is not null)
            {
                continue;
            }

            var type = i < values.Count ? InferExpr(values[i], scope) : LuaType.Unknown;
            if (_pendingOwnerTypes.TryGetValue(node, out var tagged))
            {
                type = tagged;
            }

            _root.Declare(new()
            {
                Name = name,
                Kind = SymbolKind.Global,
                Range = nameNode.Range,
                Type = type,
                Syntax = nameNode,
            });
        }
    }

    private void BindClosure(SyntaxNode node, Scope parent, SyntaxNode owner = null, bool implicitSelf = false)
    {
        var inner = new Scope(parent, node.Range);
        if (implicitSelf)
        {
            inner.Declare(new Symbol
            {
                Name = "self",
                Kind = SymbolKind.Param,
                Range = node.Range,
                Type = InferSelfType(owner),
                Syntax = node,
            });
        }

        var paramList = node.FirstChild(LuaSyntaxKind.ParamList);
        if (paramList is not null)
        {
            foreach (var param in paramList.ChildrenOfKind(LuaSyntaxKind.ParamName))
            {
                var name = param.NameText() ?? (param.FirstToken(LuaTokenKind.TkDots) is not null ? "..." : null);
                if (name is null)
                {
                    continue;
                }

                var type = LuaType.Unknown;
                if (owner is not null && _pendingParamTypes.TryGetValue((owner, name), out var tagged))
                {
                    type = tagged;
                }

                inner.Declare(new()
                {
                    Name = name,
                    Kind = SymbolKind.Param,
                    Range = param.Range,
                    Type = type,
                    Syntax = param,
                });
            }
        }

        foreach (var child in node.ChildNodes())
        {
            BindLua(child, inner);
        }
    }

    private static List<SyntaxNode> CollectAssignValues(SyntaxNode node)
    {
        var values = new List<SyntaxNode>();
        var seenAssign = false;
        foreach (var child in node.Children)
        {
            if (child is SyntaxToken { TokenKind: LuaTokenKind.TkAssign })
            {
                seenAssign = true;
                continue;
            }

            if (!seenAssign)
            {
                continue;
            }

            if (child is SyntaxNode n && IsExpr(n.SyntaxKind))
            {
                values.Add(n);
            }
        }

        if (values.Count == 0)
        {
            foreach (var n in node.ChildNodes())
            {
                if (IsExpr(n.SyntaxKind) && n.SyntaxKind != LuaSyntaxKind.LocalName
                    && n.SyntaxKind != LuaSyntaxKind.NameExpr && n.SyntaxKind != LuaSyntaxKind.IndexExpr
                    && n.SyntaxKind != LuaSyntaxKind.SafeIndexExpr)
                {
                    values.Add(n);
                }
            }
        }

        return values;
    }

    public static bool IsExpr(LuaSyntaxKind kind) => kind is
        LuaSyntaxKind.LiteralExpr or LuaSyntaxKind.NameExpr or LuaSyntaxKind.BinaryExpr
        or LuaSyntaxKind.UnaryExpr or LuaSyntaxKind.CallExpr or LuaSyntaxKind.IndexExpr
        or LuaSyntaxKind.SafeIndexExpr or LuaSyntaxKind.ParenExpr or LuaSyntaxKind.ClosureExpr
        or LuaSyntaxKind.TableArrayExpr or LuaSyntaxKind.TableObjectExpr or LuaSyntaxKind.TableEmptyExpr
        or LuaSyntaxKind.TernaryExpr or LuaSyntaxKind.RequireCallExpr or LuaSyntaxKind.AssertCallExpr
        or LuaSyntaxKind.ErrorCallExpr or LuaSyntaxKind.TypeCallExpr or LuaSyntaxKind.SetmetatableCallExpr;

    private void CollectParamsFromDocs(SyntaxNode owner)
    {
        foreach (var comment in FindLeadingDocs(owner))
        {
            foreach (var tag in comment.ChildrenOfKind(LuaSyntaxKind.DocTagParam))
            {
                var name = tag.FirstToken(LuaTokenKind.TkName)?.Text;
                if (name is null)
                {
                    continue;
                }

                var typeNode = tag.ChildNodes().LastOrDefault(n => n.SyntaxKind != LuaSyntaxKind.DocDescription);
                _pendingParamTypes[(owner, name)] = DocTypeBinder.Bind(typeNode);
            }
        }
    }

    private LuaType InferFunction(SyntaxNode owner, SyntaxNode closure)
    {
        if (_pendingOwnerTypes.TryGetValue(owner, out var tagged))
        {
            return tagged;
        }

        var parameters = new List<FunctionParam>();
        if (closure is not null)
        {
            var paramList = closure.FirstChild(LuaSyntaxKind.ParamList);
            if (paramList is not null)
            {
                foreach (var param in paramList.ChildrenOfKind(LuaSyntaxKind.ParamName))
                {
                    var name = param.NameText();
                    var vararg = param.FirstToken(LuaTokenKind.TkDots) is not null;
                    var type = LuaType.Unknown;
                    if (name is not null && _pendingParamTypes.TryGetValue((owner, name), out var pType))
                    {
                        type = pType;
                    }

                    parameters.Add(new(name, type, vararg: vararg));
                }
            }
        }

        var returns = new List<LuaType>();
        foreach (var doc in _pendingDocs.Where(d =>
                     d.OwnerRange is { } range && range.Equals(owner.Range) && d.OwnerKind == owner.SyntaxKind))
        {
            foreach (var tag in doc.Comment.ChildrenOfKind(LuaSyntaxKind.DocTagReturn))
            {
                var t = tag.ChildNodes().LastOrDefault(n => n.SyntaxKind != LuaSyntaxKind.DocDescription);
                if (t is not null)
                {
                    returns.Add(DocTypeBinder.Bind(t));
                }
            }
        }

        return new FunctionType(parameters, returns);
    }

    public LuaType InferExpr(SyntaxNode expr, Scope scope)
    {
        return expr.SyntaxKind switch
        {
            LuaSyntaxKind.LiteralExpr => InferLiteral(expr),
            LuaSyntaxKind.NameExpr => InferName(expr, scope),
            LuaSyntaxKind.BinaryExpr => InferBinary(expr, scope),
            LuaSyntaxKind.UnaryExpr => InferUnary(expr, scope),
            LuaSyntaxKind.ParenExpr => expr.ChildNodes().Select(n => InferExpr(n, scope)).FirstOrDefault() ?? LuaType.Unknown,
            LuaSyntaxKind.TableEmptyExpr or LuaSyntaxKind.TableArrayExpr or LuaSyntaxKind.TableObjectExpr => LuaType.Table,
            LuaSyntaxKind.ClosureExpr => InferFunction(expr, expr),
            LuaSyntaxKind.CallExpr or LuaSyntaxKind.RequireCallExpr or LuaSyntaxKind.AssertCallExpr
                or LuaSyntaxKind.ErrorCallExpr or LuaSyntaxKind.TypeCallExpr
                or LuaSyntaxKind.SetmetatableCallExpr => InferCall(expr, scope),
            LuaSyntaxKind.IndexExpr or LuaSyntaxKind.SafeIndexExpr => InferIndex(expr, scope),
            LuaSyntaxKind.TernaryExpr => InferTernary(expr, scope),
            _ => LuaType.Unknown,
        };
    }

    private static LuaType InferLiteral(SyntaxNode expr)
    {
        foreach (var token in expr.ChildTokens())
        {
            switch (token.TokenKind)
            {
                case LuaTokenKind.TkNil:
                    return LuaType.Nil;
                case LuaTokenKind.TkTrue:
                    return LuaType.True;
                case LuaTokenKind.TkFalse:
                    return LuaType.False;
                case LuaTokenKind.TkInt:
                    return LuaType.Integer;
                case LuaTokenKind.TkFloat or LuaTokenKind.TkComplex:
                    return LuaType.Number;
                case LuaTokenKind.TkString or LuaTokenKind.TkLongString:
                    return LuaType.String;
                case LuaTokenKind.TkDots:
                    return LuaType.Unknown;
            }
        }

        return LuaType.Unknown;
    }

    private LuaType InferName(SyntaxNode expr, Scope scope)
    {
        var name = expr.NameText();
        if (name is null)
        {
            return LuaType.Unknown;
        }

        var symbol = scope.Lookup(name);
        if (symbol is not null)
        {
            return ResolveAlias(symbol.Type);
        }

        if (_classByName.TryGetValue(name, out var localClass))
        {
            return LuaType.Named(localClass.Name);
        }

        var globalClass = _globals?.FindClass(name);
        if (globalClass is not null)
        {
            return LuaType.Named(globalClass.Name);
        }

        if (_aliasByName.TryGetValue(name, out var localAlias))
        {
            return localAlias.Type;
        }

        var globalAlias = _globals?.FindAlias(name);
        if (globalAlias is not null)
        {
            return globalAlias.Type;
        }

        return LuaType.Unknown;
    }

    private LuaType InferBinary(SyntaxNode expr, Scope scope)
    {
        var children = expr.ChildNodes().Where(n => IsExpr(n.SyntaxKind)).ToList();
        var left = children.Count > 0 ? InferExpr(children[0], scope) : LuaType.Unknown;
        var right = children.Count > 1 ? InferExpr(children[1], scope) : LuaType.Unknown;
        var op = expr.ChildTokens().Select(t => t.TokenKind).FirstOrDefault(k =>
            k is LuaTokenKind.TkPlus or LuaTokenKind.TkMinus or LuaTokenKind.TkMul or LuaTokenKind.TkDiv
                or LuaTokenKind.TkIDiv or LuaTokenKind.TkMod or LuaTokenKind.TkPow or LuaTokenKind.TkConcat
                or LuaTokenKind.TkEq or LuaTokenKind.TkNe or LuaTokenKind.TkLt or LuaTokenKind.TkLe
                or LuaTokenKind.TkGt or LuaTokenKind.TkGe or LuaTokenKind.TkAnd or LuaTokenKind.TkOr
                or LuaTokenKind.TkLogicalAnd or LuaTokenKind.TkLogicalOr or LuaTokenKind.TkBitAnd
                or LuaTokenKind.TkBitOr or LuaTokenKind.TkBitXor or LuaTokenKind.TkShl or LuaTokenKind.TkShr
                or LuaTokenKind.TkNilCoalescing);
        return op switch
        {
            LuaTokenKind.TkConcat => LuaType.String,
            LuaTokenKind.TkEq or LuaTokenKind.TkNe or LuaTokenKind.TkLt or LuaTokenKind.TkLe
                or LuaTokenKind.TkGt or LuaTokenKind.TkGe => LuaType.Boolean,
            LuaTokenKind.TkAnd or LuaTokenKind.TkLogicalAnd => right,
            LuaTokenKind.TkOr or LuaTokenKind.TkLogicalOr => LuaType.UnionOf(left, right),
            LuaTokenKind.TkNilCoalescing => LuaType.UnionOf(left, right),
            LuaTokenKind.TkIDiv or LuaTokenKind.TkBitAnd or LuaTokenKind.TkBitOr or LuaTokenKind.TkBitXor
                or LuaTokenKind.TkShl or LuaTokenKind.TkShr => LuaType.Integer,
            _ => PromoteNumber(left, right),
        };
    }

    private LuaType InferUnary(SyntaxNode expr, Scope scope)
    {
        var inner = expr.ChildNodes().Where(n => IsExpr(n.SyntaxKind)).Select(n => InferExpr(n, scope)).FirstOrDefault()
                    ?? LuaType.Unknown;
        if (expr.FirstToken(LuaTokenKind.TkNot) is not null || expr.FirstToken(LuaTokenKind.TkToggle) is not null)
        {
            return LuaType.Boolean;
        }

        if (expr.FirstToken(LuaTokenKind.TkLen) is not null)
        {
            return LuaType.Integer;
        }

        return inner;
    }

    private LuaType InferCall(SyntaxNode expr, Scope scope)
    {
        var callee = expr.ChildNodes().FirstOrDefault(n => IsExpr(n.SyntaxKind) && n.SyntaxKind != LuaSyntaxKind.CallArgList);
        if (callee is null)
        {
            return LuaType.Unknown;
        }

        var calleeType = InferExpr(callee, scope);
        if (callee is { SyntaxKind: LuaSyntaxKind.NameExpr } && callee.NameText() is { } calleeName)
        {
            var scoped = scope.Lookup(calleeName);
            if (scoped?.Type is FunctionType scopedFn)
            {
                calleeType = scopedFn;
            }
        }
        if (calleeType is FunctionType fn)
        {
            CheckCallArgs(expr, fn, scope);
            return fn.Returns.Count > 0 ? fn.Returns[0] : LuaType.Unknown;
        }
        if (expr.SyntaxKind == LuaSyntaxKind.TypeCallExpr)
        {
            return LuaType.String;
        }

        if (expr.SyntaxKind == LuaSyntaxKind.RequireCallExpr)
        {
            return InferRequire(expr);
        }

        if (expr.SyntaxKind == LuaSyntaxKind.AssertCallExpr)
        {
            return InferAssert(expr, scope);
        }

        return LuaType.Unknown;
    }

    public void AttachWorkspace(Workspace workspace, GlobalSymbolTable globals)
    {
        _workspace = workspace;
        _globals = globals;
        RebindRequireLocals(_tree.Root, _root);
    }

    public void RebindRequires(Workspace workspace) => AttachWorkspace(workspace, _globals);

    private void RebindRequireLocals(SyntaxNode node, Scope scope)
    {
        if (node.SyntaxKind == LuaSyntaxKind.LocalStat)
        {
            var names = node.ChildrenOfKind(LuaSyntaxKind.LocalName).ToList();
            var values = CollectAssignValues(node);
            for (var i = 0; i < names.Count && i < values.Count; i++)
            {
                if (values[i].SyntaxKind != LuaSyntaxKind.RequireCallExpr)
                {
                    continue;
                }

                var name = names[i].NameText();
                if (name is null)
                {
                    continue;
                }

                var type = InferRequire(values[i]);
                var symbol = scope.Lookup(name);
                if (symbol is not null)
                {
                    symbol.Type = type;
                }
            }
        }

        foreach (var child in node.ChildNodes())
        {
            RebindRequireLocals(child, scope.InnermostAt(child.Range.Start));
        }
    }

    private LuaType InferRequire(SyntaxNode expr)
    {
        var module = SemanticModel.ReadRequireModule(expr);
        if (module is null)
        {
            return LuaType.Table;
        }

        var file = _workspace?.FindModule(module);
        if (file is null)
        {
            return LuaType.Unknown;
        }

        return LuaType.Module(module, file.ExportType);
    }

    private LuaType InferIndex(SyntaxNode expr, Scope scope)
    {
        var table = expr.ChildNodes().FirstOrDefault(n => IsExpr(n.SyntaxKind));
        if (table is null)
        {
            return LuaType.Unknown;
        }

        var tableType = UnwrapModule(InferExpr(table, scope));
        var field = expr.ChildTokens().LastOrDefault(t => t.TokenKind == LuaTokenKind.TkName)?.Text;
        if (field is null)
        {
            return LuaType.Unknown;
        }

        if (tableType is NamedType named)
        {
            var std = StdLib.FindMember(named.Name, field);
            if (std is not null)
            {
                return std;
            }

            var f = (_globals?.FindField(named.Name, field))
                    ?? (_classByName.TryGetValue(named.Name, out var cls)
                        ? cls.Fields.FirstOrDefault(x => x.Name == field)
                        : null);
            if (f is not null)
            {
                return f.Type;
            }

            if (_emmyrc.IsDiagnosticEnabled("undefined-field") && !IsIndexer(expr))
            {
                _diagnostics.Add(new()
                {
                    Code = "undefined-field",
                    Message = $"undefined field '{field}' on '{named.Name}'",
                    Range = expr.Range,
                });
            }
        }

        if (tableType is ObjectType obj)
        {
            var f = obj.Fields.FirstOrDefault(x => x.Name == field);
            if (f is not null)
            {
                return f.ValueType;
            }
        }

        return LuaType.Unknown;
    }

    private LuaType InferTernary(SyntaxNode expr, Scope scope)
    {
        var parts = expr.ChildNodes().Where(n => IsExpr(n.SyntaxKind)).ToList();
        if (parts.Count >= 3)
        {
            return LuaType.UnionOf(InferExpr(parts[1], scope), InferExpr(parts[2], scope));
        }

        return LuaType.Unknown;
    }

    private static LuaType PromoteNumber(LuaType left, LuaType right)
    {
        if (left.Equals(LuaType.Number) || right.Equals(LuaType.Number))
        {
            return LuaType.Number;
        }

        if (left.Equals(LuaType.Integer) || right.Equals(LuaType.Integer))
        {
            return LuaType.Integer;
        }

        return LuaType.Number;
    }

    private LuaType ResolveAlias(LuaType type)
    {
        type = UnwrapModule(type);
        if (type is NamedType named)
        {
            if (_aliasByName.TryGetValue(named.Name, out var alias))
            {
                return alias.Type;
            }

            var global = _globals?.FindAlias(named.Name);
            if (global is not null)
            {
                return global.Type;
            }
        }

        return type;
    }

    private static LuaType UnwrapModule(LuaType type) =>
        type is ModuleType m ? UnwrapModule(m.ExportType) : type;

    private void ResolveNameRefs(SyntaxNode node, Scope scope)
    {
        var current = scope;
        if (node.SyntaxKind is LuaSyntaxKind.DoStat or LuaSyntaxKind.WhileStat or LuaSyntaxKind.RepeatStat
            or LuaSyntaxKind.IfStat or LuaSyntaxKind.ForStat or LuaSyntaxKind.ForRangeStat
            or LuaSyntaxKind.ClosureExpr or LuaSyntaxKind.ElseIfClauseStat or LuaSyntaxKind.ElseClauseStat)
        {
            current = scope.Children.FirstOrDefault(c => c.Range.Start == node.Range.Start && c.Range.Length == node.Range.Length)
                      ?? scope;
        }

        if (node.SyntaxKind == LuaSyntaxKind.NameExpr)
        {
            var name = node.NameText();
            if (name is not null)
            {
                var symbol = current.Lookup(name) ?? _root.Lookup(name);
                if (symbol is not null)
                {
                    _nameRefs[node.Range.Start] = symbol;
                }
            }
        }

        foreach (var child in node.ChildNodes())
        {
            ResolveNameRefs(child, current);
        }
    }

    private void DiagnoseUndefinedGlobals(SyntaxNode root, Scope scope)
    {
        foreach (var nameExpr in root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.NameExpr))
        {
            var name = nameExpr.NameText();
            if (name is null)
            {
                continue;
            }

            if (IsDeclarationName(nameExpr))
            {
                continue;
            }

            if (scope.InnermostAt(nameExpr.Range.Start).Lookup(name) is not null)
            {
                continue;
            }

            if (_root.Lookup(name) is not null)
            {
                continue;
            }

            if (IsBuiltin(name) || _emmyrc.IsGlobal(name))
            {
                continue;
            }

            if (!_emmyrc.IsDiagnosticEnabled("undefined-global"))
            {
                continue;
            }

            _diagnostics.Add(new()
            {
                Code = "undefined-global",
                Message = $"undefined global '{name}'",
                Range = nameExpr.Range,
            });
        }
    }

    private static bool IsDeclarationName(SyntaxNode nameExpr)
    {
        var parent = nameExpr.Parent;
        if (parent is null)
        {
            return false;
        }

        if (parent.SyntaxKind is LuaSyntaxKind.LocalName or LuaSyntaxKind.ParamName or LuaSyntaxKind.FuncStat)
        {
            return true;
        }

        if (parent.SyntaxKind == LuaSyntaxKind.AssignStat)
        {
            foreach (var child in parent.Children)
            {
                if (ReferenceEquals(child, nameExpr))
                {
                    return true;
                }

                if (child is SyntaxToken { TokenKind: LuaTokenKind.TkAssign })
                {
                    return false;
                }
            }
        }

        return false;
    }

    private static bool IsIndexer(SyntaxNode expr) =>
        expr.FirstToken(LuaTokenKind.TkLeftBracket) is not null;

    private void CheckCallArgs(SyntaxNode call, FunctionType fn, Scope scope)
    {
        var args = call.FirstChild(LuaSyntaxKind.CallArgList)
                   ?.ChildNodes().Where(n => IsExpr(n.SyntaxKind)).ToList()
                   ?? [];
        var required = fn.Params.Count(p => !p.Optional && !p.Vararg);
        if (_emmyrc.IsDiagnosticEnabled("missing-parameter") && args.Count < required)
        {
            _diagnostics.Add(new SemanticDiagnostic
            {
                Code = "missing-parameter",
                Message = $"expected {required} argument(s), got {args.Count}",
                Range = call.Range,
            });
        }

        var hasVararg = fn.Params.Any(p => p.Vararg);
        if (_emmyrc.IsDiagnosticEnabled("redundant-parameter") && !hasVararg && args.Count > fn.Params.Count)
        {
            _diagnostics.Add(new()
            {
                Code = "redundant-parameter",
                Message = $"expected at most {fn.Params.Count} argument(s), got {args.Count}",
                Range = call.Range,
            });
        }

        if (!_emmyrc.IsDiagnosticEnabled("param-type-mismatch"))
        {
            return;
        }

        for (var i = 0; i < args.Count && i < fn.Params.Count; i++)
        {
            if (fn.Params[i].Vararg)
            {
                break;
            }

            var actual = InferExpr(args[i], scope);
            if (!TypeCheck.IsAssignable(fn.Params[i].Type, actual))
            {
                _diagnostics.Add(new()
                {
                    Code = "param-type-mismatch",
                    Message = $"argument {i + 1} type '{TypeCheck.Display(actual)}' is not assignable to '{TypeCheck.Display(fn.Params[i].Type)}'",
                    Range = args[i].Range,
                });
            }
        }
    }

    private LuaType InferAssert(SyntaxNode expr, Scope scope)
    {
        var args = expr.FirstChild(LuaSyntaxKind.CallArgList)
                   ?.ChildNodes().Where(node => IsExpr(node.SyntaxKind)).ToList()
                   ?? expr.ChildNodes().Where(syntaxNode => IsExpr(syntaxNode.SyntaxKind) && syntaxNode.SyntaxKind != LuaSyntaxKind.NameExpr).ToList();
        if (args.Count == 0)
        {
            return LuaType.Unknown;
        }

        var first = InferExpr(args[0], scope);
        return first is NullableType n ? n.Inner : first;
    }

    private void WalkCallsForDiagnostics(SyntaxNode root, Scope scope)
    {
        foreach (var node in root.DescendantsAndSelf())
        {
            if (node.SyntaxKind is LuaSyntaxKind.CallExpr or LuaSyntaxKind.RequireCallExpr
                or LuaSyntaxKind.AssertCallExpr)
            {
                InferCall(node, scope.InnermostAt(node.Range.Start));
            }
        }
    }

    private void DiagnoseTypeIssues(SyntaxNode root, Scope scope)
    {
        foreach (var node in root.DescendantsAndSelf())
        {
            var current = scope.InnermostAt(node.Range.Start);
            if (node.SyntaxKind == LuaSyntaxKind.AssignStat)
            {
                CheckAssign(node, current);
            }

            if (node.SyntaxKind == LuaSyntaxKind.LocalStat)
            {
                CheckLocalAssign(node, current);
            }
        }
    }

    private void CheckAssign(SyntaxNode node, Scope scope)
    {
        if (!_emmyrc.IsDiagnosticEnabled("assign-type-mismatch"))
        {
            return;
        }

        var names = node.ChildrenOfKind(LuaSyntaxKind.NameExpr).ToList();
        var values = CollectAssignValues(node);
        for (var i = 0; i < names.Count && i < values.Count; i++)
        {
            var name = names[i].NameText();
            if (name is null)
            {
                continue;
            }

            var target = scope.Lookup(name);
            if (target is null)
            {
                continue;
            }

            var actual = InferExpr(values[i], scope);
            if (!TypeCheck.IsAssignable(target.Type, actual))
            {
                _diagnostics.Add(new SemanticDiagnostic
                {
                    Code = "assign-type-mismatch",
                    Message = $"cannot assign '{TypeCheck.Display(actual)}' to '{TypeCheck.Display(target.Type)}'",
                    Range = values[i].Range,
                });
            }
        }
    }

    private void CheckLocalAssign(SyntaxNode node, Scope scope)
    {
        if (!_emmyrc.IsDiagnosticEnabled("assign-type-mismatch"))
        {
            return;
        }

        var tagged = TypeFromDocs(node);
        if (tagged is null)
        {
            return;
        }

        var values = CollectAssignValues(node);
        foreach (var value in values)
        {
            var actual = InferExpr(value, scope);
            if (!TypeCheck.IsAssignable(tagged, actual))
            {
                _diagnostics.Add(new()
                {
                    Code = "assign-type-mismatch",
                    Message = $"cannot assign '{TypeCheck.Display(actual)}' to '{TypeCheck.Display(tagged)}'",
                    Range = value.Range,
                });
            }
        }
    }

    private void ApplyFlowNarrowing(SyntaxNode root, Scope scope)
    {
        foreach (var ifStat in root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.IfStat))
        {
            var cond = ifStat.ChildNodes().FirstOrDefault(n => IsExpr(n.SyntaxKind));
            if (cond is null)
            {
                continue;
            }

            var (name, narrowed) = NarrowFromCondition(cond, scope.InnermostAt(ifStat.Range.Start));
            if (name is null || narrowed is null)
            {
                continue;
            }

            var block = ifStat.FirstChild(LuaSyntaxKind.Block);
            if (block is null)
            {
                continue;
            }

            var inner = scope.InnermostAt(block.Range.Start);
            var existing = inner.Lookup(name);
            if (existing is null)
            {
                continue;
            }

            inner.Declare(new()
            {
                Name = name,
                Kind = existing.Kind,
                Range = existing.Range,
                Type = narrowed,
                Syntax = existing.Syntax,
            });
        }
    }

    private (string Name, LuaType Type) NarrowFromCondition(SyntaxNode cond, Scope scope)
    {
        if (cond.SyntaxKind == LuaSyntaxKind.BinaryExpr)
        {
            var op = cond.ChildTokens().FirstOrDefault(t => t.TokenKind is LuaTokenKind.TkEq or LuaTokenKind.TkNe);
            var parts = cond.ChildNodes().Where(n => IsExpr(n.SyntaxKind)).ToList();
            if (op is not null && parts.Count == 2)
            {
                var typeCall = parts.FirstOrDefault(p => p.SyntaxKind == LuaSyntaxKind.TypeCallExpr);
                var literal = parts.FirstOrDefault(p => p.SyntaxKind == LuaSyntaxKind.LiteralExpr);
                if (typeCall is not null && literal is not null)
                {
                    var arg = typeCall.FirstChild(LuaSyntaxKind.CallArgList)
                              ?.ChildNodes().FirstOrDefault(n => n.SyntaxKind == LuaSyntaxKind.NameExpr)
                              ?? typeCall.ChildNodes().FirstOrDefault(n => n.SyntaxKind == LuaSyntaxKind.NameExpr);
                    var name = arg?.NameText();
                    var lit = InferLiteral(literal);
                    LuaType mapped = lit.DisplayName.Trim('"') switch
                    {
                        "string" => LuaType.String,
                        "number" => LuaType.Number,
                        "boolean" => LuaType.Boolean,
                        "table" => LuaType.Table,
                        "function" => LuaType.Function,
                        "nil" => LuaType.Nil,
                        _ => null,
                    };
                    if (name is not null && mapped is not null && op.TokenKind == LuaTokenKind.TkEq)
                    {
                        return (name, mapped);
                    }
                }
            }
        }

        if (cond.SyntaxKind == LuaSyntaxKind.NameExpr)
        {
            var name = cond.NameText();
            if (name is null)
            {
                return default;
            }

            var ty = InferName(cond, scope);
            if (ty is NullableType n)
            {
                return (name, n.Inner);
            }

            if (ty is UnionType u)
            {
                var rest = u.Types.Where(t => !t.Equals(LuaType.Nil)).ToArray();
                if (rest.Length > 0)
                {
                    return (name, LuaType.UnionOf(rest));
                }
            }
        }

        if (cond.SyntaxKind == LuaSyntaxKind.UnaryExpr && cond.FirstToken(LuaTokenKind.TkNot) is not null)
            return default;

        return default;
    }

    private static bool IsBuiltin(string name) => name is
        "print" or "pairs" or "ipairs" or "next" or "type" or "tostring" or "tonumber"
        or "error" or "assert" or "pcall" or "xpcall" or "select" or "unpack" or "setmetatable"
        or "getmetatable" or "rawget" or "rawset" or "rawequal" or "rawlen" or "require"
        or "module" or "collectgarbage" or "dofile" or "load" or "loadfile" or "loadstring"
        or "_G" or "_VERSION" or "self" or "true" or "false" or "nil";
}
