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
        Analyze(LuaParser.Parse(text, config ?? emmyrc?.CreateParserConfig()), emmyrc);

    public static SemanticModel Analyze(LuaSyntaxTree tree, Emmyrc emmyrc = null)
    {
        var builder = new SemanticBuilder(tree, emmyrc ?? Emmyrc.Default);
        return builder.Build();
    }

    public Symbol FindSymbol(string name) => RootScope.Lookup(name);

    public ClassSymbol FindClass(string name) =>
        Classes.FirstOrDefault(c => c.Name == name);

    public LuaType TypeAtReference(SyntaxNode name) => Builder.InferExpr(name,RootScope.InnermostAt(name.Start));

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
    public string HumanizeTypeDetailed(LuaType type) => Builder.DescribeType(type);
    public string HumanizeTypeDetailed(Symbol symbol) => Builder.DescribeType(symbol.PresentationType ?? symbol.Type);
    public bool IsAssignable(LuaType target,LuaType source) => Builder.CheckContract(target,source);
    public LuaType InferValue(SyntaxNode expr) => Builder.ValueShape(expr);
    public bool TryInferWithoutFlow(SyntaxNode expr,IReadOnlyDictionary<SourceRange,LuaType> overlay,out LuaType type) => (type=Builder.ReplayDeclaration(expr,overlay:overlay))!=null;
    public bool TryInferWithoutFlow(SyntaxNode expr,out LuaType type) => (type=Builder.ReplayDeclaration(expr))!=null;

    public void RebindRequires(Workspace workspace) => Builder.RebindRequires(workspace);

    public void AttachWorkspace(Workspace workspace, GlobalSymbolTable globals = null) =>
        Builder.AttachWorkspace(workspace, globals);

    public static bool IsExpression(LuaSyntaxKind kind) => SemanticBuilder.IsExpr(kind);

    public static string ReadRequireModule(SyntaxNode call)
    {
        var argList = call.FirstChild(LuaSyntaxKind.CallArgList);
        var literal = argList == null ? call.FirstChild(LuaSyntaxKind.LiteralExpr)
            : argList.ChildNodes().FirstOrDefault(n => IsExpression(n.SyntaxKind));
        while (literal?.SyntaxKind == LuaSyntaxKind.ParenExpr)
            literal = literal.ChildNodes().FirstOrDefault(n => IsExpression(n.SyntaxKind));
        if (literal?.SyntaxKind != LuaSyntaxKind.LiteralExpr) return null;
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

        if (text.Length >= 4 && text[0] == '[')
        {
            int end = 1;
            while (end < text.Length && text[end] == '=') end++;
            int width = end + 1;
            if (text.Length >= 2 * width && text[end] == '[' && text[^width] == ']' && text[^1] == ']' &&
                text.AsSpan(1,end-1).SequenceEqual(text.AsSpan(text.Length-width+1,end-1)))
                return text[width..^width];
        }

        return text;
    }
}

public sealed partial class SemanticBuilder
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
        _emmyrc = ReadDiagnosticDirectives(emmyrc ?? Emmyrc.Default);
        _root = new Scope(null, tree.Root.Range);
    }

    public SemanticModel Build(Workspace workspace = null, GlobalSymbolTable globals = null, string filePath = null)
    {
        _workspace = workspace;
        _globals = globals?.ForFile(_tree.Root,filePath);
        _analysisPath=filePath;
        CollectDocsAndBindTypes(_tree.Root);
        foreach (var cls in _classByName.Values)
            foreach (var (slot,fallback) in cls.GenericDefaults.ToArray())
                if (fallback is NamedType named && !cls.Generics.Contains(named.Name) &&
                    (_classByName.GetValueOrDefault(named.Name) ?? _globals?.FindClass(named.Name)) is {Generics.Count:>0} target &&
                    target.Generics.All(target.GenericDefaults.ContainsKey) && target.GenericDefaults.Values.All(t=>t is PrimitiveType))
                    cls.GenericDefaults[slot]=ResolveAlias(named);
        IndexCastComments();
        BindLua(_tree.Root, _root);
        ResolveNameRefs(_tree.Root, _root);
        AnalyzeFlow();
        _cacheDeepPrefixes=true;
        CheckConditions();
        CheckLocalDeclarations();
        if (_emmyrc.IsDiagnosticEnabled("access-invisible")) CheckVisibility();
        CheckDeprecated();
        DiagnoseUndefinedGlobals(_tree.Root, _root);
        if (_emmyrc.IsDiagnosticEnabled("need-check-nil")) CheckNilUses();
        ApplyFlowNarrowing(_tree.Root, _root);
        DiagnoseTypeIssues(_tree.Root, _root);
        WalkCallsForDiagnostics(_tree.Root, _root);
        CheckStructuralDiagnostics();
        CheckMemberDefinitions();
        CheckTypeReferencesAndWrites();
        CheckAttributesAndGlobals();
        CheckWorkspaceVisibility(filePath);
        CheckExportFields();
        CheckCodeStyle();
        CheckAnalysisErrors();
        CheckClassBounds();
        CheckDocumentation();
        CheckFunctionReturns();
        _cacheDeepPrefixes=false;
        _diagnosticPrefixes.Clear();
        var published = _diagnostics.Where(d => _emmyrc.IsDiagnosticEnabled(d.Code) && !IsSuppressed(d))
            .DistinctBy(d => (d.Code, d.Range, d.Message)).ToList();
        foreach (var diagnostic in published)
            diagnostic.Severity = _emmyrc.GetSeverity(diagnostic.Code);
        return new SemanticModel(_tree, _root, _classes, _aliases, _enums, published, _nameRefs, this);
    }

    private void CollectDocsAndBindTypes(SyntaxNode root)
    {
        var comments = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.Comment).ToList();
        foreach (var comment in comments)
        {
            var owner = FindDocOwner(comment);
            if (owner is not null)
            {
                _pendingDocs.Add(new(comment, owner.Range, owner.SyntaxKind));
            }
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

        // The CST can retain a following line's doc comment as trailing trivia of the previous expression.
        if (parent.SyntaxKind != LuaSyntaxKind.Block && parent.Children.TakeWhile(c => c != comment)
            .Reverse().SkipWhile(c => c is SyntaxToken { TokenKind: LuaTokenKind.TkWhitespace })
            .FirstOrDefault() is SyntaxToken { TokenKind: LuaTokenKind.TkEndOfLine })
        {
            for (var part = comment; part.Parent != null; part = part.Parent)
            {
                if (part.Parent.SyntaxKind == LuaSyntaxKind.Block) return NextNonTriviaNode(part.Parent, part);
                if (part.Parent.Children.SkipWhile(c => c != part).Skip(1).Any(c => c is not SyntaxToken
                    { TokenKind: LuaTokenKind.TkWhitespace or LuaTokenKind.TkEndOfLine } && c is not SyntaxNode { SyntaxKind: LuaSyntaxKind.Comment })) break;
            }
        }
        if ((comment.FirstChild(LuaSyntaxKind.DocTagType) != null || comment.FirstChild(LuaSyntaxKind.DocTagDeprecated)!=null) &&
            PreviousInlineNode(parent, comment) is { SyntaxKind: LuaSyntaxKind.LocalStat or LuaSyntaxKind.AssignStat } inline)
            return inline;
        var following = NextNonTriviaNode(parent, comment);
        // Leading comments after then/do may precede the block rather than its first statement.
        if (following?.SyntaxKind == LuaSyntaxKind.Block)
            return following.ChildNodes().FirstOrDefault(n => n.SyntaxKind != LuaSyntaxKind.Comment);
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
                case LuaSyntaxKind.DocTagOverload when currentClass != null:
                    if (child.FirstChild(LuaSyntaxKind.TypeFun) is { } fun && DocTypeBinder.Bind(fun) is FunctionType signature)
                        currentClass.Operators.Add(("call", signature, LuaType.Named(currentClass.Name)));
                    break;
                case LuaSyntaxKind.DocTagOperator when currentClass != null:
                    var operand = child.FirstChild(LuaSyntaxKind.DocTypeList)?.ChildNodes().FirstOrDefault();
                    var result = child.ChildNodes().LastOrDefault(n => n.SyntaxKind is not (LuaSyntaxKind.DocTypeList or LuaSyntaxKind.DocDescription));
                    if (child.NameText() is { } opName && result != null)
                        currentClass.Operators.Add((opName, operand == null ? null : DocTypeBinder.Bind(operand), DocTypeBinder.Bind(result)));
                    break;
                case LuaSyntaxKind.DocTagField:
                    if (currentClass == null) ReportIssue("annotation-usage-error", child.Range, "`@field` must be used under a `@class`.");
                    else BindField(child, currentClass);
                    break;
                case LuaSyntaxKind.DocTagParam:
                    BindParam(child, owner);
                    break;
                case LuaSyntaxKind.DocTagReturn:
                    BindReturn(child, owner);
                    break;
                case LuaSyntaxKind.DocTagModule:
                    if (owner != null && Workspace.AnnotationModule(child) is { } moduleName &&
                        _workspace?.FindModule(moduleName) is { } imported)
                        ApplyTypeToOwner(owner, new ModuleType(moduleName, imported.ExportType));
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
                    if (param.FirstToken(LuaTokenKind.TkDocConst)!=null) symbol.ConstParameters.Add(n);
                    BindGenericSlot(param, n, symbol.GenericBounds, symbol.GenericDefaults);
                }
            }
        }

        var bases = tag.FirstChild(LuaSyntaxKind.DocTypeList);
        foreach (var t in (bases ?? tag).ChildNodes())
        {
            if (t.SyntaxKind is not (LuaSyntaxKind.TypeName or LuaSyntaxKind.TypeGeneric or LuaSyntaxKind.TypeObject or LuaSyntaxKind.TypeBinary)) continue;
            var parent = DocTypeBinder.Bind(t);
            symbol.BaseTypes.Add(parent);
            symbol.Bases.Add(ClassMembers.Name(parent));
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
        if (tag.FirstChild(LuaSyntaxKind.DocGenericDeclareList) is { } list)
            foreach (var param in list.ChildrenOfKind(LuaSyntaxKind.DocGenericParameter))
                if (param.NameText() is string key)
                {
                    alias.Generics.Add(key);
                    if (param.FirstToken(LuaTokenKind.TkDocConst)!=null) alias.ConstParameters.Add(key);
                    BindGenericSlot(param, key, alias.GenericBounds, alias.GenericDefaults);
                }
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
        var name = tag.FirstToken(LuaTokenKind.TkName)?.Text ?? "_";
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

        BindEnumConstants(tag, symbol);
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
        if (tag.FirstToken(LuaTokenKind.TkLeftBracket)!=null && long.TryParse(tag.FirstToken(LuaTokenKind.TkInt)?.Text,out var numericKey) &&
            tag.ChildNodes().FirstOrDefault(n=>n.SyntaxKind is not (LuaSyntaxKind.DocTypeFlag or LuaSyntaxKind.DocDescription)) is {} numericValue)
        {
            currentClass.Indexers.Add(new ObjectField(null,DocTypeBinder.Bind(numericValue),tag.FirstToken(LuaTokenKind.TkDocQuestion)!=null,new LiteralType(numericKey)));
            return;
        }
        if (tag.FirstToken(LuaTokenKind.TkLeftBracket) != null && tag.ChildNodes()
            .Where(n => n.SyntaxKind is not (LuaSyntaxKind.DocTypeFlag or LuaSyntaxKind.DocDescription))
            .ToArray() is [var keyNode, var valueNode])
        {
            currentClass.Indexers.Add(new ObjectField(null, DocTypeBinder.Bind(valueNode),
                tag.FirstToken(LuaTokenKind.TkDocQuestion) != null, DocTypeBinder.Bind(keyNode)));
            return;
        }
        var name = tag.FirstToken(LuaTokenKind.TkName)?.Text;
        if (name is null)
        {
            return;
        }

        var optional = tag.FirstToken(LuaTokenKind.TkDocQuestion) is not null;
        var typeNode = tag.ChildNodes().LastOrDefault(n => n.SyntaxKind != LuaSyntaxKind.DocTypeFlag
                                                           && n.SyntaxKind != LuaSyntaxKind.DocDescription);
        var type = DocTypeBinder.Bind(typeNode);
        var field = new FieldSymbol { Name = name, Type = type, Range = tag.Range, Optional = optional,
            Definition = tag.FirstToken(LuaTokenKind.TkName),
            Visibility = tag.FirstToken(LuaTokenKind.TkDocVisibility)?.Text ?? "public", DeclaringClass = currentClass?.Name };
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

    private readonly Dictionary<(SourceRange, LuaSyntaxKind), List<LuaType>> _returnAnnotations = [];

    private void BindReturn(SyntaxNode tag, SyntaxNode owner)
    {
        if (owner == null) return;
        var key = (owner.Range, owner.SyntaxKind);
        if (!_returnAnnotations.TryGetValue(key, out var types)) _returnAnnotations[key] = types = [];
        foreach (var type in tag.ChildNodes().Where(c => c.SyntaxKind != LuaSyntaxKind.DocDescription))
            types.Add(DocTypeBinder.Bind(type));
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
        if (tag.FirstToken(LuaTokenKind.TkComma)!=null)
            _typeLists[(owner.Range,owner.SyntaxKind)]=tag.ChildNodes().Where(n=>n.SyntaxKind!=LuaSyntaxKind.DocDescription).Select(n=>DocTypeBinder.Bind(n)).ToArray();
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
    private readonly Dictionary<(SourceRange, LuaSyntaxKind), LuaType> _pendingOwnerTypes = [];
    private readonly Dictionary<(SourceRange, LuaSyntaxKind), LuaType[]> _typeLists = [];
    private LuaType AnnotationSlot(SyntaxNode node,int index,LuaType first)
    {
        if(index==0) return first;
        var slot=_typeLists.GetValueOrDefault((node.Range,node.SyntaxKind))?.ElementAtOrDefault(index);
        return slot is GenericType or IndexedType or KeyOfType or ConditionalType or MappedType or TypeArithmetic ? ResolveAlias(slot) : slot;
    }

    private void ApplyTypeToOwner(SyntaxNode owner, LuaType type) => _pendingOwnerTypes[(owner.Range, owner.SyntaxKind)] = type;

    private void BindLua(SyntaxNode node, Scope scope)
    {
        if (node.SyntaxKind == LuaSyntaxKind.CallExprStat && node.FirstChild(LuaSyntaxKind.CallExpr) is { } directCall)
            RecordCdef(directCall);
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
                    // The until expression (including a closure inside it) sees repeat locals.
                    BindLua(child, child.SyntaxKind == LuaSyntaxKind.Block || node.SyntaxKind == LuaSyntaxKind.RepeatStat ? inner : scope);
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

    internal IEnumerable<SyntaxNode> FindLeadingDocs(SyntaxNode node) =>
        _pendingDocs.Where(d => d.OwnerRange is { } range && range.Equals(node.Range) && d.OwnerKind == node.SyntaxKind)
            .Select(d => d.Comment);

    private LuaType TypeFromDocs(SyntaxNode node)
    {
        if (_pendingOwnerTypes.TryGetValue((node.Range, node.SyntaxKind), out var tagged))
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

    private void BindConstructor(SyntaxNode node, Scope scope, List<SyntaxNode> values)
    {
        if (values is [{ SyntaxKind:LuaSyntaxKind.CallExpr } call] && Operands(call).FirstOrDefault() is { SyntaxKind:LuaSyntaxKind.NameExpr } factory &&
            (scope.Lookup(factory.NameText())?.Type ?? _globals?.FindValue(factory.NameText())?.Type) is FunctionType { Constructor:{} options } &&
            FindLeadingDocs(node).SelectMany(d=>d.ChildrenOfKind(LuaSyntaxKind.DocTagClass)).LastOrDefault()?.FirstToken(LuaTokenKind.TkName)?.Text is {} name &&
            _classByName.TryGetValue(name,out var cls)) cls.Constructor=options;
    }

    private void BindLocal(SyntaxNode node, Scope scope, IEnumerable<SyntaxNode> _ = null)
    {
        var names = node.ChildrenOfKind(LuaSyntaxKind.LocalName).ToList();
        var values = CollectAssignValues(node);
        BindConstructor(node,scope,values);
        var tagged = TypeFromDocs(node);
        if (tagged == null && values.Count == 0 && names.Count == 1 &&
            FindLeadingDocs(node).SelectMany(c => c.ChildrenOfKind(LuaSyntaxKind.DocTagClass))
                .LastOrDefault()?.FirstToken(LuaTokenKind.TkName) is { } classToken)
            tagged = LuaType.Named(classToken.Text);
        // A class declaration names the generic template; only explicit @type uses
        // require a complete argument list. Keep non-generic alias names on exports.
        if ((tagged is GenericType g ? g.Base : tagged) is NamedType declared &&
            FindLeadingDocs(node).Any(comment => comment.FirstChild(LuaSyntaxKind.DocTagType) != null) &&
            (_classByName.GetValueOrDefault(declared.Name) ?? _globals?.FindClass(declared.Name)) is { Generics.Count: > 0 } cls)
        {
            int supplied = (tagged as GenericType)?.Args.Count ?? 0;
            tagged = cls.Generics.Skip(supplied).Any(key => !cls.GenericDefaults.ContainsKey(key))
                ? LuaType.Any : ResolveAlias(tagged);
        }
        else if (tagged is TypeArithmetic or GenericType or IndexedType or KeyOfType or ConditionalType or MappedType || tagged is NamedType namedAlias && FindTypeAlias(namedAlias.Name)?.Generics.Count > 0)
            tagged = ResolveAlias(tagged);
        // Evaluate all RHS expressions before introducing any of the new local names.
        var inferred = values.Select(v => InferExpr(v, scope)).ToList();
        if (values.Count > 0 && names.Count > values.Count && values[^1].SyntaxKind == LuaSyntaxKind.CallExpr
            && values[^1].ChildNodes().FirstOrDefault(c => IsExpr(c.SyntaxKind)) is { } callee
            && CallTarget(InferExpr(callee, scope),callee) is { } signature)
        {
            var returns = Instantiate(signature, values[^1], scope).Returns;
            for (var slot = 1; inferred.Count < names.Count; slot++)
                inferred.Add(FunctionType.SlotAt(returns, slot));
        }
        for (var i = 0; i < names.Count; i++)
        {
            var nameNode = names[i];
            var name = nameNode.NameText();
            if (name is null)
            {
                continue;
            }

            var type = AnnotationSlot(node,i,tagged) ?? (i < inferred.Count ? inferred[i] : LuaType.Nil);
            if(tagged==null && i<values.Count && values[i].SyntaxKind==LuaSyntaxKind.NameExpr && scope.Lookup(values[i].NameText())==null &&
                _globals?.FindValue(values[i].NameText())?.Type is ModuleType imported) type=imported;
            scope.Declare(new Symbol
            {
                Name = name,
                Kind = SymbolKind.Local,
                Range = nameNode.Range,
                Type = type,
                PresentationType = tagged == null && i < values.Count && values[i].SyntaxKind == LuaSyntaxKind.NameExpr &&
                    scope.Lookup(values[i].NameText()) == null ? _globals?.FindValue(values[i].NameText())?.Type : null,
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

    private readonly Dictionary<(int, string), List<(int Start, LuaType Signature)>> _methods = [];

    private string _analysisPath;
    internal IEnumerable<(string Path,LuaType Signature)> GlobalMethods()
    {
        if(_methods.Count==0) yield break;
        var globals=_root.Symbols.Where(s=>s.Kind==SymbolKind.Global).Select(s=>s.Range.Start).ToHashSet();
        foreach(var ((id,path),entries) in _methods)
            if((id<0 || globals.Contains(id)) && entries.Count!=0) yield return (path,entries[^1].Signature);
    }

    internal IEnumerable<(string Name, LuaType Type)> LocalMethods(string name, int offset)
    {
        var binding=_root.InnermostAt(offset).Lookup(name.Split('.')[0]);
        var root = binding?.Range.Start ?? -1;
        var prefix = name + ".";
        if(_globals!=null && binding?.Kind is null or SymbolKind.Global)
            foreach(var (path,file,type) in _globals.UniqueExtensions)
                if(!CommandInputs.Paths.Equals(file,_analysisPath) && path.StartsWith(prefix,StringComparison.Ordinal) && !path[prefix.Length..].Contains('.'))
                    yield return (path[prefix.Length..],type);
        foreach (var ((id, path), entries) in _methods)
        {
            if (id != root || !path.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var key = path[prefix.Length..];
            if (!key.Contains('.') && entries.LastOrDefault(e => e.Start < offset).Signature is { } signature)
                yield return (key, signature);
        }
    }

    private void BindFunc(SyntaxNode node, Scope scope)
    {
        var nameExpr = node.FirstChild(LuaSyntaxKind.NameExpr) ?? node.FirstChild(LuaSyntaxKind.IndexExpr);
        var name = nameExpr?.NameText();
        var closure = node.FirstChild(LuaSyntaxKind.ClosureExpr);
        CollectParamsFromDocs(node);
        var funcType = InferFunction(node, closure);
        if (nameExpr?.SyntaxKind == LuaSyntaxKind.IndexExpr && MemberIdentity(nameExpr) is { } key)
        {
            if (!_methods.TryGetValue(key, out var methods)) _methods[key] = methods = [];
            LuaType methodType=funcType;
            if (funcType is FunctionType {TypeParameters.Count:0} implementation && Operands(nameExpr).FirstOrDefault() is {SyntaxKind:LuaSyntaxKind.NameExpr} ownerName &&
                scope.Lookup(ownerName.NameText())?.Type is NamedType ownerType && IndexKey(nameExpr) is string memberName &&
                (_classByName.GetValueOrDefault(ownerType.Name)??_globals?.FindClass(ownerType.Name)) is {} declaredOwner)
            {
                var signatures=declaredOwner.Fields.Where(f=>f.Name==memberName).Select(f=>f.Type).OfType<FunctionType>().Where(f=>f.Params.Count==implementation.Params.Count).ToArray();
                if(signatures.Length>1 && implementation.Params.Any(p=>p.Type.Equals(LuaType.Unknown)))
                {
                    var merged=implementation.Params.Select((p,i)=>p.Type.Equals(LuaType.Unknown)?new FunctionParam(p.Name,LuaType.UnionOf(signatures.Select(f=>f.Params[i].Type).ToArray()),p.Optional,p.Vararg):p).ToArray();
                    methodType=new UnionType([..signatures,new FunctionType(merged,implementation.Returns,implementation.Async)]);
                }
            }
            methods.Add((node.Start, methodType));
            if (Operands(nameExpr).FirstOrDefault() is { SyntaxKind: LuaSyntaxKind.NameExpr } receiver &&
                ReceiverClassName(receiver) is { } className && _classByName.TryGetValue(className, out var cls) &&
                nameExpr.FirstToken(LuaTokenKind.TkName) is { } token && !cls.Fields.Any(f => f.Name == token.Text))
            {
                cls.Fields.Add(new FieldSymbol
                {
                    Name = token.Text, Type = funcType, Range = token.Range,
                    Definition = token, DeclaringClass = className
                });
            }
        }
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
        if (owner?.FirstChild(LuaSyntaxKind.IndexExpr) is {} access && Operands(access).FirstOrDefault() is {} prefix &&
            ReceiverClassName(prefix) is {} declaredClass) return new NamedType(declaredClass);
        if (owner?.FirstChild(LuaSyntaxKind.IndexExpr) is {} method && Operands(method).FirstOrDefault() is { SyntaxKind:LuaSyntaxKind.NameExpr } receiver &&
            VisibleDeclaration(receiver)==null && _globals?.FindValue(receiver.NameText())?.Type is NamedType or GenericType)
            return _globals.FindValue(receiver.NameText()).Type;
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

            if (nested?.SyntaxKind == LuaSyntaxKind.NameExpr && VisibleDeclaration(nested)?.Type is NamedType or GenericType)
                return VisibleDeclaration(nested).Type;
            // A local table variable is not itself a nominal class.
            return LuaType.Table;
        }

        return LuaType.Table;
    }

    private readonly HashSet<(string Owner,string Field)> _classTableWrites = [];
    private readonly Dictionary<(string Class,string Key),List<(int Receiver,int Site)>> _instanceWrites=[];

    private void BindAssign(SyntaxNode node, Scope scope)
    {
        var names = Operands(node).TakeWhile(n => n.Start < node.FirstToken(LuaTokenKind.TkAssign)?.Start).ToList();
        var values = CollectAssignValues(node);
        BindConstructor(node,scope,values);
        for (var i = 0; i < names.Count; i++)
        {
            var nameNode = names[i];
            if (nameNode.SyntaxKind==LuaSyntaxKind.IndexExpr && i<values.Count && MemberIdentity(nameNode) is {} methodKey &&
                values[i].SyntaxKind is LuaSyntaxKind.ClosureExpr or LuaSyntaxKind.CallExpr &&
                (values[i].SyntaxKind==LuaSyntaxKind.ClosureExpr ? InferFunction(node,values[i]) : InferExpr(values[i],scope)) is FunctionType assigned)
            {
                if (!_methods.TryGetValue(methodKey,out var entries)) _methods[methodKey]=entries=[];
                entries.Add((values[i].Range.End,assigned));
            }
            if (nameNode.SyntaxKind == LuaSyntaxKind.IndexExpr && IndexKey(nameNode) is string key &&
                Operands(nameNode).FirstOrDefault() is { SyntaxKind: LuaSyntaxKind.NameExpr } receiver &&
                receiver.NameText() is string owner && _classByName.ContainsKey(owner) &&
                scope.Lookup(owner)?.Kind is SymbolKind.Class or SymbolKind.Global)
                _classTableWrites.Add((owner,key));
            if(nameNode.SyntaxKind==LuaSyntaxKind.IndexExpr && IndexKey(nameNode) is string memberKey &&
                Operands(nameNode).FirstOrDefault() is {SyntaxKind:LuaSyntaxKind.NameExpr} instance &&
                scope.Lookup(instance.NameText()) is {Kind:SymbolKind.Local,Type:NamedType instanceType} binding)
            {
                var slot=(instanceType.Name,memberKey);
                if(!_instanceWrites.TryGetValue(slot,out var writes)) _instanceWrites[slot]=writes=[];
                writes.Add((binding.Range.Start,nameNode.Start));
            }
            if (nameNode.SyntaxKind != LuaSyntaxKind.NameExpr) continue;
            var name = nameNode.NameText();
            if (name is null)
            {
                continue;
            }

            // Documentation fields are not lexical bindings and cannot shadow global writes.
            if (scope.Lookup(name) is { Kind: not (SymbolKind.Field or SymbolKind.Alias) } prior &&
                !(prior.Kind==SymbolKind.Class && _classByName.GetValueOrDefault(name)?.Constructor!=null &&
                  FindLeadingDocs(node).Any(c=>c.ChildrenOfKind(LuaSyntaxKind.DocTagClass).Any(t=>t.FirstToken(LuaTokenKind.TkName)?.Text==name)))) continue;

            var type = i < values.Count ? InferExpr(values[i], scope) : LuaType.Unknown;
            if (AnnotationSlot(node,i,_pendingOwnerTypes.GetValueOrDefault((node.Range,node.SyntaxKind))) is {} tagged)
            {
                type = tagged;
                if (tagged is NamedType bare && (_classByName.GetValueOrDefault(bare.Name) ?? _globals?.FindClass(bare.Name)) is { Generics.Count: > 0 } template)
                    type = template.Generics.Any(k => !template.GenericDefaults.ContainsKey(k)) ? LuaType.Any : ResolveAlias(tagged);
            }
            else if (i==0 && names.Count==1 && FindLeadingDocs(node).SelectMany(c=>c.ChildrenOfKind(LuaSyntaxKind.DocTagClass))
                .LastOrDefault()?.FirstToken(LuaTokenKind.TkName)?.Text is string declared && _classByName.ContainsKey(declared))
            {
                type=new NamedType(declared);
                ApplyTypeToOwner(node,type);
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

    private FunctionType ExpectedMethodClosure(SyntaxNode node, SyntaxNode owner, Scope scope)
    {
        var list=node.Parent?.SyntaxKind==LuaSyntaxKind.CallArgList ? node.Parent : null;
        if (list?.Parent is { } call && Operands(call).FirstOrDefault() is { SyntaxKind:LuaSyntaxKind.NameExpr } callee &&
            (scope.Lookup(callee.NameText())?.Type ?? InferExpr(callee,scope)) is FunctionType signature)
        {
            var arguments = Operands(list).ToArray();
            int index = Array.IndexOf(arguments,node);
            if (index >= 0 && signature.Params.ElementAtOrDefault(index)?.Type is FunctionType callback &&
                signature.Params.LastOrDefault() is { Vararg:true, Type:VariadicType { Inner:NamedType pack } } &&
                signature.TypeParameters.ContainsKey(pack.Name) && index < signature.Params.Count-1 &&
                callback.Params.LastOrDefault()?.Type.Equals(signature.Params[^1].Type)==true)
            {
                var forwarded = arguments.Skip(signature.Params.Count-1).Select(arg => new FunctionParam(null,InferExpr(arg,scope)));
                return new FunctionType([..callback.Params.SkipLast(1), ..forwarded],callback.DeclaredReturns,callback.Async);
            }
        }
        if (list?.Parent is {} invocation && Operands(invocation).FirstOrDefault() is { SyntaxKind:LuaSyntaxKind.NameExpr } function &&
            ResolveAlias(scope.Lookup(function.NameText())?.Type ?? _globals?.FindValue(function.NameText())?.Type) is FunctionType direct)
        {
            int slot=Operands(list).ToList().IndexOf(node);
            if (slot>=0 && direct.Params.ElementAtOrDefault(slot)?.Type is {} input)
            {
                var resolved=ResolveAlias(input);
                var candidate=resolved is UnionType union ? union.Types.OfType<FunctionType>().Take(2).ToArray() : [resolved as FunctionType];
                if (candidate is [FunctionType single] && !single.ContainsTemplate(direct.TypeParameters.Keys.ToHashSet())) return single;
            }
        }
        if (owner == null && node.Parent?.SyntaxKind == LuaSyntaxKind.AssignStat) owner = node.Parent;
        var access=(list?.Parent ?? owner)?.FirstChild(LuaSyntaxKind.IndexExpr);
        if(access==null || IndexKey(access) is not string key || Operands(access).FirstOrDefault() is not {SyntaxKind:LuaSyntaxKind.NameExpr} receiver) return null;
        var name=receiver.NameText();
        var type=scope.Lookup(name)?.Type;
        if(type is not (NamedType or GenericType) && _classByName.ContainsKey(name)) type=new NamedType(name);
        if(type is not (NamedType or GenericType)) return null;
        var methods=ClassMembers.Resolve(type,n=>_classByName.GetValueOrDefault(n)??_globals?.FindClass(n),FindTypeAlias)
            .Where(f=>f.Name==key).Select(f=>f.Type is FunctionType ? f.Type : ResolveAlias(f.Type)).OfType<FunctionType>().ToList();
        if (list==null && owner?.SyntaxKind is LuaSyntaxKind.FuncStat or LuaSyntaxKind.AssignStat && methods.All(m=>m.Params.All(p=>p.Type.Equals(LuaType.Unknown) || p.Name=="self")))
            foreach (var ancestor in Hierarchy(ClassMembers.Name(type)).Skip(1))
                methods.AddRange(ancestor.Fields.Where(f=>f.Name==key).Select(f=>f.Type is FunctionType ? f.Type : ResolveAlias(f.Type)).OfType<FunctionType>());
        var method=methods.LastOrDefault();
        if (method!=null) method=(FunctionType)ClassMembers.Replace(method,new Dictionary<string,LuaType>{{"self",type}});
        if(list==null || method==null) return method;
        var pos=Operands(list).ToList().IndexOf(node);
        if(pos<0) return null;
        if(access.FirstToken(LuaTokenKind.TkColon)!=null && method.Params.FirstOrDefault()?.Name=="self") pos++;
        return method.Params.ElementAtOrDefault(pos)?.Type as FunctionType;
    }

    private LuaType ContextualFieldSignature(SyntaxNode field, Scope scope)
    {
        if (TypeFromDocs(field) is { } declared) return declared;
        var table = field.Parent;
        if (table?.Parent is { SyntaxKind:LuaSyntaxKind.LocalStat or LuaSyntaxKind.AssignStat } declaration &&
            (FindLeadingDocs(declaration).SelectMany(d=>d.ChildrenOfKind(LuaSyntaxKind.DocTagClass)).LastOrDefault()?.NameText() ?? (TypeFromDocs(declaration) as NamedType)?.Name) is {} className &&
            KeyToken(field) is {} token)
        {
            var self=new NamedType(className);
            var member=ClassMembers.Resolve(self,n=>_classByName.GetValueOrDefault(n)??_globals?.FindClass(n),FindTypeAlias).FirstOrDefault(f=>f.Name==token.Text);
            if (member!=null && ResolveAlias(member.Type) is FunctionType fnType)
                return ClassMembers.Replace(fnType,new Dictionary<string,LuaType>{{"self",self}});
        }
        if (table?.Parent is not { SyntaxKind: LuaSyntaxKind.CallArgList } list ||
            list.Parent is not { SyntaxKind: LuaSyntaxKind.CallExpr } call ||
            Operands(call).FirstOrDefault() is not { SyntaxKind: LuaSyntaxKind.NameExpr } callee ||
            field.FirstToken(LuaTokenKind.TkName)?.Text is not { } key) return null;
        var position = Operands(list).ToList().IndexOf(table);
        if (position < 0 || ResolveAlias(scope.Lookup(callee.NameText())?.Type) is not FunctionType fn ||
            fn.Params.ElementAtOrDefault(position)?.Type is not { } target) return null;
        return ClassMembers.Resolve(ResolveAlias(target), n => _globals?.FindClass(n) ?? _classByName.GetValueOrDefault(n), FindTypeAlias)
            .FirstOrDefault(f => f.Name == key)?.Type;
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
        var overloads=owner?.SyntaxKind==LuaSyntaxKind.FuncStat && FindLeadingDocs(owner).Any(d=>d.FirstChild(LuaSyntaxKind.DocTagOverload)!=null)
            ? (InferFunction(owner,node) as FunctionType)?.Overloads : null;
        if (paramList is not null)
        {
            foreach (var param in paramList.ChildrenOfKind(LuaSyntaxKind.ParamName))
            {
                var name = param.NameText() ?? (param.FirstToken(LuaTokenKind.TkDots) is not null ? "..." : null);
                if (name is null)
                {
                    continue;
                }

                var type = ExpectedMethodClosure(node,owner,parent)?.Params.ElementAtOrDefault(inner.Symbols.Count)?.Type ?? LuaType.Unknown;
                if (node.Parent is { SyntaxKind: LuaSyntaxKind.TableFieldAssign } fieldOwner &&
                    ResolveAlias(ContextualFieldSignature(fieldOwner,parent)) is FunctionType fieldSignature &&
                    fieldSignature.Params.ElementAtOrDefault(inner.Symbols.Count) is { } expected)
                {
                    type = expected.Type is NamedType { Name: "int" } && FindTypeAlias("int") == null
                        ? LuaType.Integer : expected.Type;
                }
                if (type.Equals(LuaType.Unknown) && overloads is { Count:>0 } && name!="...")
                {
                    var candidates=overloads.Select(f=>f.Params.ElementAtOrDefault(inner.Symbols.Count)?.Type).OfType<LuaType>().ToArray();
                    if (candidates.Length==overloads.Count) type=LuaType.UnionOf(candidates);
                }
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
                var bound=DocTypeBinder.Bind(typeNode);
                _pendingParamTypes[(owner, name)] = tag.FirstToken(LuaTokenKind.TkDocQuestion)!=null && !MayBeNil(bound)
                    ? new NullableType(bound) : bound;
            }
        }
    }

    private LuaType InferFunction(SyntaxNode owner, SyntaxNode closure)
    {
        if (_pendingOwnerTypes.TryGetValue((owner.Range, owner.SyntaxKind), out var tagged))
        {
            return tagged;
        }

        if (owner.SyntaxKind == LuaSyntaxKind.ClosureExpr && owner.Parent is { SyntaxKind:LuaSyntaxKind.TableFieldAssign } fieldOwner)
            owner = fieldOwner;
        var parameters = new List<FunctionParam>();
        var methodDefinition = owner.SyntaxKind == LuaSyntaxKind.FuncStat && IsMethodDefinition(owner);
        if (methodDefinition) parameters.Add(new FunctionParam("self", InferSelfType(owner)));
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

                    var doc = FindLeadingDocs(owner).SelectMany(c => c.ChildrenOfKind(LuaSyntaxKind.DocTagParam))
                        .FirstOrDefault(t => vararg ? t.FirstToken(LuaTokenKind.TkDots) != null : t.NameText() == name);
                    if (doc != null) type = DocTypeBinder.Bind(doc.ChildNodes().FirstOrDefault(n => n.SyntaxKind != LuaSyntaxKind.DocDescription));
                    var template = (doc?.FirstChild(LuaSyntaxKind.TypeStringTemplate) ?? (type is UnionType ? doc?.Descendants().FirstOrDefault(t=>t.SyntaxKind==LuaSyntaxKind.TypeStringTemplate) : null))?.GetText().Trim().Trim('`');
                    parameters.Add(new(name, type, optional: doc?.FirstToken(LuaTokenKind.TkDocQuestion) != null || doc != null && type == LuaType.Unknown, vararg: vararg)
                        { TypeNameSlot = template });
                }
            }
        }

        var defaults = new Dictionary<string, LuaType>();
        var variables = new Dictionary<string, LuaType>();
        foreach (var tag in FindLeadingDocs(owner).SelectMany(d => d.ChildrenOfKind(LuaSyntaxKind.DocTagGeneric)))
        foreach (var p in tag.Descendants().Where(n => n.SyntaxKind == LuaSyntaxKind.DocGenericParameter))
            if (p.NameText() is { } name) BindGenericSlot(p, name, variables, defaults);
        if (owner.SyntaxKind == LuaSyntaxKind.FuncStat && owner.FirstChild(LuaSyntaxKind.IndexExpr) is { } member &&
            Operands(member).FirstOrDefault() is { } receiver && ReceiverClassName(receiver) is { } className &&
            _classByName.TryGetValue(className, out var declaringClass))
            foreach (var (slot, bound) in declaringClass.GenericBounds)
                if (parameters.Any(p => p.Type is NamedType n && n.Name == slot)) variables.TryAdd(slot, bound);
        var overloads = FindLeadingDocs(owner).SelectMany(d => d.ChildrenOfKind(LuaSyntaxKind.DocTagOverload))
            .Select(tag => tag.FirstChild(LuaSyntaxKind.TypeFun)).Where(node=>node != null)
            .Select(node =>
            {
                var f = (FunctionType)DocTypeBinder.Bind(node);
                var bounds = new Dictionary<string,LuaType>(variables);
                var fallbacks = new Dictionary<string,LuaType>(defaults);
                if (node.FirstChild(LuaSyntaxKind.DocGenericDeclareList) is { } list)
                    foreach (var slot in list.ChildrenOfKind(LuaSyntaxKind.DocGenericParameter))
                        if (slot.NameText() is { } key)
                        {
                            fallbacks.Remove(key);
                            BindGenericSlot(slot,key,bounds,fallbacks);
                        }
                return new FunctionType(methodDefinition && f.Params.FirstOrDefault()?.Name!="self" ? f.Params.Prepend(parameters[0]).ToArray() : f.Params, f.Returns, f.Async)
                    { GenericDefaults = fallbacks, TypeParameters = bounds };
            }).ToArray();
        var tags = FindLeadingDocs(owner).SelectMany(d => d.ChildNodes()).ToArray();
        var discard = tags.FirstOrDefault(t => t.SyntaxKind == LuaSyntaxKind.DocTagNodiscard);
        var message = discard?.TagDescription()?.GetText().Trim();
        var returns = _returnAnnotations.GetValueOrDefault((owner.Range, owner.SyntaxKind));
        if (returns == null && owner.SyntaxKind == LuaSyntaxKind.TableFieldAssign)
        {
            var annotated = tags.Where(t=>t.SyntaxKind==LuaSyntaxKind.DocTagReturn)
                .SelectMany(t=>t.ChildNodes()).Where(t=>t.SyntaxKind!=LuaSyntaxKind.DocDescription)
                .Select(t=>DocTypeBinder.Bind(t)).ToList();
            if (annotated.Count != 0) returns = annotated;
        }
        if (returns == null && owner.SyntaxKind is LuaSyntaxKind.ClosureExpr or LuaSyntaxKind.TableFieldAssign &&
            closure?.FirstChild(LuaSyntaxKind.Block) is {} block && block.ChildNodes().LastOrDefault()?.SyntaxKind == LuaSyntaxKind.ReturnStat &&
            OwnReturns(block).ToArray() is [var onlyReturn] && Operands(onlyReturn).ToArray() is [var value])
        {
            if (value.SyntaxKind == LuaSyntaxKind.BinaryExpr && value.ChildTokens().Any(t=>t.TokenKind is
                LuaTokenKind.TkEq or LuaTokenKind.TkNe or LuaTokenKind.TkLt or LuaTokenKind.TkLe or LuaTokenKind.TkGt or LuaTokenKind.TkGe))
                returns = [LuaType.Boolean];
            else if (value.SyntaxKind == LuaSyntaxKind.NameExpr && _root.InnermostAt(value.Start).Lookup(value.NameText()) is { Kind:SymbolKind.Local } local &&
                local.Range.Start >= block.Start && local.Range.Start < value.Start && !local.Type.Equals(LuaType.Unknown) &&
                !block.Descendants().Where(n=>n.SyntaxKind==LuaSyntaxKind.AssignStat && n.Start>local.Range.Start && n.Start<value.Start)
                    .Any(n=>Operands(n).TakeWhile(x=>x.Start<n.FirstToken(LuaTokenKind.TkAssign)?.Start).Any(x=>x.SyntaxKind==LuaSyntaxKind.NameExpr && x.NameText()==local.Name)))
                returns = [local.Type];
        }
        if (returns==null && owner.SyntaxKind==LuaSyntaxKind.FuncStat && _globals!=null &&
            closure?.FirstChild(LuaSyntaxKind.Block)?.ChildNodes().Where(n=>n.SyntaxKind!=LuaSyntaxKind.Comment).ToArray() is [{SyntaxKind:LuaSyntaxKind.ReturnStat} simpleReturn] &&
            Operands(simpleReturn).ToArray() is [{SyntaxKind:LuaSyntaxKind.IndexExpr} lookup] &&
            ExportRoot(Operands(lookup).FirstOrDefault(),out _) is {} rootName && !parameters.Any(p=>p.Name==rootName.NameText()) &&
            _globals.FindValue(rootName.NameText())?.Type is ObjectType && !lookup.Descendants().Any(n=>n.SyntaxKind==LuaSyntaxKind.NameExpr && n.NameText()==owner.FirstChild(LuaSyntaxKind.NameExpr)?.NameText()) &&
            InferIndex(lookup,_root.InnermostAt(lookup.Start)) is NullableType inferredLookup)
            returns=[inferredLookup];
        // An implementation without @return inherits an unambiguous field contract.
        if (returns == null && owner.SyntaxKind == LuaSyntaxKind.FuncStat &&
            owner.FirstChild(LuaSyntaxKind.IndexExpr) is {} access && IndexKey(access) is string field &&
            Operands(access).FirstOrDefault() is {} prefix && ReceiverClassName(prefix) is {} ownerName &&
            _classByName.TryGetValue(ownerName, out var cls))
        {
            var signatures = cls.Fields.Where(f => f.Name == field).Select(f => f.Type).ToArray();
            if (signatures.FirstOrDefault() is FunctionType { DeclaredReturns.Count: > 0 } contract &&
                signatures.All(t => t is FunctionType fn && fn.DeclaredReturns.SequenceEqual(contract.DeclaredReturns)))
                returns = contract.DeclaredReturns.ToList();
        }
        return new FunctionType(parameters, returns ?? [],
            tags.Any(t => t.SyntaxKind == LuaSyntaxKind.DocTagAsync))
        {
            Constructor = AttributesOf(owner).Select(a=>a.Constructor).FirstOrDefault(c=>c!=null),
            ReturnCasts = tags.Where(t=>t.SyntaxKind == LuaSyntaxKind.DocTagReturnCast)
                .Select(t=> {
                    var ops=t.ChildrenOfKind(LuaSyntaxKind.DocOpType).Select(CastOperand).ToArray();
                    var yes=ops.FirstOrDefault();
                    var no=ops.ElementAtOrDefault(1);
                    return new FunctionType.Cast(t.FirstToken(LuaTokenKind.TkName)?.Text,yes.Type,no.Type,yes.Mode,no.Mode);
                }).Where(c=>c.Parameter!=null && c.Positive!=null).ToArray(),
            ReturnRows = tags.Where(t=>t.SyntaxKind == LuaSyntaxKind.DocTagReturnOverload)
                .Select(t=>t.ChildNodes().Where(n=>n.SyntaxKind != LuaSyntaxKind.DocDescription)
                    .Select(n=>ResolveAlias(DocTypeBinder.Bind(n))).ToArray()).Where(row=>row.Length>0).ToArray(),
            ReceiverResult = methodDefinition ? DescribeReceiverResult(closure, parameters) : null,
            GenericDefaults = defaults, TypeParameters = variables, Overloads = overloads,
            ConstParameters = FindLeadingDocs(owner).SelectMany(d=>d.ChildrenOfKind(LuaSyntaxKind.DocTagGeneric))
                .SelectMany(t=>t.Descendants()).Where(p=>p.SyntaxKind==LuaSyntaxKind.DocGenericParameter && p.FirstToken(LuaTokenKind.TkDocConst)!=null)
                .Select(p=>p.NameText()).ToHashSet(StringComparer.Ordinal),
            NoDiscardMessage = discard == null ? null : string.IsNullOrEmpty(message) ? "no discard" : message
        };
    }

    // Evaluate postfix chains bottom-up. Intermediate values live only for the current
    // expression evaluation, never across flow states or workspace revisions.
    private bool _cacheDeepPrefixes;
    private readonly Dictionary<(SourceRange,LuaSyntaxKind,Scope),LuaType> _diagnosticPrefixes=[];
    private readonly Dictionary<SyntaxNode,LuaType> _prefixValues=new(ReferenceEqualityComparer.Instance);
    public LuaType InferExpr(SyntaxNode expr, Scope scope)
    {
        if(_prefixValues.TryGetValue(expr,out var known)) return known;
        static bool Postfix(SyntaxNode node)=>node?.SyntaxKind is LuaSyntaxKind.IndexExpr or LuaSyntaxKind.SafeIndexExpr or LuaSyntaxKind.CallExpr or LuaSyntaxKind.BinaryExpr;
        LuaType Evaluate(SyntaxNode n)=>ApplyInlineCasts(n,InferUncast(n,scope));
        if(!Postfix(expr) || expr.Range.Length<128) return Evaluate(expr);
        if(_cacheDeepPrefixes && _diagnosticPrefixes.TryGetValue((expr.Range,expr.SyntaxKind,scope),out var cached)) return cached;
        var chain=new List<SyntaxNode>();
        for(var n=expr;Postfix(n) && !_prefixValues.ContainsKey(n);n=Operands(n).FirstOrDefault())
        {
            if(_cacheDeepPrefixes && _diagnosticPrefixes.ContainsKey((n.Range,n.SyntaxKind,scope))) break;
            chain.Add(n);
        }
        if(chain.Count<24) return Evaluate(expr);
        try
        {
            for(int i=chain.Count-1;i>0;i--)
            {
                var n=chain[i];
                var value=_prefixValues[n]=Evaluate(n);
                if(_cacheDeepPrefixes && n.Range.Length>=128) _diagnosticPrefixes[(n.Range,n.SyntaxKind,scope)]=value;
            }
            return Evaluate(expr);
        }
        finally { foreach(var n in chain) _prefixValues.Remove(n); }
    }

    private LuaType InferUncast(SyntaxNode expr, Scope scope)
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
            LuaSyntaxKind.IndexExpr => InferIndex(expr, scope),
            LuaSyntaxKind.SafeIndexExpr => InferIndex(expr,scope) switch
            {
                NullableType optional => optional, var value => new NullableType(value)
            },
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
        if (_flowReads.TryGetValue(expr.Start, out var flowType)) return ResolveAlias(flowType);
        var name = expr.NameText();
        if (name is null)
        {
            return LuaType.Unknown;
        }

        var symbol = ResolveValueDeclaration(expr);
        if (symbol is not null)
        {
            return ResolveAlias(symbol.Type);
        }

        if (_classByName.TryGetValue(name, out var localClass))
        {
            return LuaType.Named(localClass.Name);
        }

        if (_globals?.FindValue(name) is { } external && !_root.Symbols.Any(s=>s.Kind==SymbolKind.Global && s.Name==name))
            return external.Type is NamedType alias && FindTypeAlias(alias.Name)!=null ? external.Type : ResolveAlias(external.Type);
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

        if (!_emmyrc.LoadStandardLibrary) return LuaType.Unknown;
        if (StdLib.IsLibrary(name,_emmyrc.RuntimeVersion)) return new NamedType(name);
        return StdLib.FindGlobal(name, _emmyrc.RuntimeVersion) ?? LuaType.Unknown;
    }

    private LuaType InferBinary(SyntaxNode expr, Scope scope)
    {
        if (_sequenceResults.TryGetValue(expr.Range,out var operation)) return operation.Type;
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
        if (children.Count == 2 && CompareConstants(expr,children[0],children[1]) is bool comparison)
            return comparison ? LuaType.True : LuaType.False;
        if (children.Count == 2 && IsAnd(expr) && TruthOf(left) == false) return left;
        if (children.Count==2 && IsAnd(expr) && MayBeNil(left) && children[1].SyntaxKind is LuaSyntaxKind.LiteralExpr or LuaSyntaxKind.TableArrayExpr)
        {
            var rhs=children[1];
            if (LiteralKey(rhs) is string text) right=new LiteralType(text);
            else if (rhs.SyntaxKind==LuaSyntaxKind.TableArrayExpr)
                right=new TupleType(rhs.ChildrenOfKind(LuaSyntaxKind.TableFieldValue).Select(f=>Operands(f).FirstOrDefault()).OfType<SyntaxNode>()
                    .Select(v=>LiteralKey(v) is {} lit ? new LiteralType(lit) : InferExpr(v,scope)).ToArray());
            var present=IteratedValue(left);
            return new NullableType(present.Equals(LuaType.Boolean) ? LuaType.UnionOf(LuaType.False,right) : right);
        }
        if (children.Count == 2 && IsOr(expr) && children[1].SyntaxKind is LuaSyntaxKind.TableEmptyExpr or LuaSyntaxKind.TableObjectExpr)
        {
            var target = left is NullableType nullable ? nullable.Inner : left is UnionType alternatives
                ? LuaType.UnionOf(alternatives.Types.Where(t=>!t.Equals(LuaType.Nil)).ToArray()) : left;
            if (target is GenericType map && map.Base.Equals(LuaType.Table) && children[1].SyntaxKind == LuaSyntaxKind.TableEmptyExpr) return map;
            if (target is NamedType cls && (_classByName.GetValueOrDefault(cls.Name) ?? _globals?.FindClass(cls.Name)) != null)
            {
                var shape = ValueShape(children[1]) as ObjectType;
                var fields = ClassMembers.Resolve(cls,n=>_classByName.GetValueOrDefault(n) ?? _globals?.FindClass(n),FindTypeAlias);
                if (fields.All(f=>f.Name == null || (shape?.Fields.FirstOrDefault(a=>a.Name==f.Name) is {} supplied
                    ? CheckContract(f.Type,supplied.ValueType) : f.Optional))) return cls;
            }
        }
        // An 'and' expression can also yield its falsy condition, even when its RHS is always truthy.
        if (op == LuaTokenKind.TkOr && children[0].SyntaxKind == LuaSyntaxKind.BinaryExpr &&
            children[0].FirstToken(LuaTokenKind.TkAnd) != null && Operands(children[0]).FirstOrDefault() is { } condition)
        {
            var known = LiteralKey(condition) is bool b ? b : TruthOf(InferExpr(condition,scope));
            if (known == false) return right;
            if (known == null)
            {
                if (LiteralKey(children[1]) is string fallback && Operands(children[0]).ElementAtOrDefault(1) is {} selected && LiteralKey(selected) is string text)
                    return LuaType.UnionOf(new LiteralType(text),new LiteralType(fallback));
                if (right.Equals(LuaType.Nil) && Operands(children[0]).ElementAtOrDefault(1) is {} branch && LiteralKey(branch) is long number)
                    left = new LiteralType(number);
                left = LuaType.UnionOf(left,LuaType.False);
            }
        }
        return BinaryResult(left, op, right);
    }

    private static LuaType OrResult(LuaType left, LuaType right)
    {
        // Only the truthy part of the left operand can reach the result.
        static LuaType Truthy(LuaType value) => value switch
        {
            NullableType nullable => Truthy(nullable.Inner),
            UnionType union => LuaType.UnionOf(union.Types.Select(Truthy).Where(t => t != null).DefaultIfEmpty(LuaType.Never).ToArray()),
            _ when value.Equals(LuaType.Boolean) => LuaType.True,
            _ when TruthOf(value) == false => null,
            _ => value
        };
        if (TruthOf(left) == true) return left;
        var kept = Truthy(left);
        return kept == null || kept.Equals(LuaType.Never) ? right : LuaType.UnionOf(kept, right);
    }

    private LuaType BinaryResult(LuaType left, LuaTokenKind op, LuaType right)
    {
        var custom = OperatorResult(left, op, right) ?? OperatorResult(right, op, left);
        if (custom != null) return custom;
        if ((left.Equals(LuaType.Any) || right.Equals(LuaType.Any)) &&
            op is LuaTokenKind.TkPlus or LuaTokenKind.TkMinus or LuaTokenKind.TkMul or LuaTokenKind.TkDiv
                or LuaTokenKind.TkIDiv or LuaTokenKind.TkPow or LuaTokenKind.TkMod) return LuaType.Any;
        return op switch
        {
            LuaTokenKind.TkConcat => LuaType.String,
            LuaTokenKind.TkEq or LuaTokenKind.TkNe or LuaTokenKind.TkLt or LuaTokenKind.TkLe
                or LuaTokenKind.TkGt or LuaTokenKind.TkGe => LuaType.Boolean,
            LuaTokenKind.TkAnd or LuaTokenKind.TkLogicalAnd => right,
            LuaTokenKind.TkOr or LuaTokenKind.TkLogicalOr => OrResult(left, right),
            LuaTokenKind.TkNilCoalescing => LuaType.UnionOf(left, right),
            LuaTokenKind.TkDiv or LuaTokenKind.TkPow => LuaType.Number,
            LuaTokenKind.TkIDiv => PromoteNumber(left, right),
            LuaTokenKind.TkBitAnd or LuaTokenKind.TkBitOr or LuaTokenKind.TkBitXor
                or LuaTokenKind.TkShl or LuaTokenKind.TkShr => LuaType.Integer,
            _ => PromoteNumber(left, right),
        };
    }

    private LuaType InferUnary(SyntaxNode expr, Scope scope)
    {
        if (_sequenceResults.TryGetValue(expr.Range,out var operation)) return operation.Type;
        var inner = expr.ChildNodes().Where(n => IsExpr(n.SyntaxKind)).Select(n => InferExpr(n, scope)).FirstOrDefault()
                    ?? LuaType.Unknown;
        if (expr.FirstToken(LuaTokenKind.TkNot) is not null || expr.FirstToken(LuaTokenKind.TkToggle) is not null)
        {
            return LuaType.Boolean;
        }

        var unary = expr.ChildTokens().FirstOrDefault(t => t.TokenKind is LuaTokenKind.TkMinus or LuaTokenKind.TkLen or LuaTokenKind.TkBitXor);
        if (unary != null && OperatorResult(inner, unary.TokenKind) is { } custom) return custom;
        if (expr.FirstToken(LuaTokenKind.TkLen) is not null)
        {
            return LuaType.Integer;
        }

        return inner;
    }

    private LuaType InferCall(SyntaxNode expr, Scope scope)
    {
        if (_sequenceResults.TryGetValue(expr.Range, out var sequence)) return sequence.Type;
        var callee = expr.ChildNodes().FirstOrDefault(n => IsExpr(n.SyntaxKind) && n.SyntaxKind != LuaSyntaxKind.CallArgList);
        if (callee is null)
        {
            return LuaType.Unknown;
        }

        if (callee.SyntaxKind == LuaSyntaxKind.NameExpr && callee.NameText() is "rawget" or "rawset" &&
            TryRawAccess(expr, scope, out _, out var raw)) return raw;
        if (expr.SyntaxKind == LuaSyntaxKind.SetmetatableCallExpr && VisibleDeclaration(callee) == null)
            return InferMetatable(expr, scope);
        if (callee.NameText() == "getmetatable" && callee.SyntaxKind == LuaSyntaxKind.NameExpr && VisibleDeclaration(callee) == null &&
            expr.FirstChild(LuaSyntaxKind.CallArgList) is { } getArgs && Operands(getArgs).FirstOrDefault() is { } arg &&
            InferExpr(arg, scope) is ObjectType { Metatable: { } mt })
            return (mt as ObjectType)?.Fields.FirstOrDefault(f => f.Name == "__metatable")?.ValueType ?? mt;
        // Resolve syntactic intrinsics before their first-class fallback signatures.
        if (expr.SyntaxKind == LuaSyntaxKind.RequireCallExpr && !ShadowsRequire(expr)) return InferRequire(expr);
        if (expr.SyntaxKind == LuaSyntaxKind.AssertCallExpr && VisibleDeclaration(callee) == null) return InferAssert(expr,scope);
        var calleeType = UnwrapModule(InferExpr(callee, scope));
        if (callee.SyntaxKind == LuaSyntaxKind.NameExpr)
        {
            var scoped = ResolveValueDeclaration(callee);
            if (!_flowReads.ContainsKey(callee.Start) && scoped?.Type is FunctionType scopedFn)
            {
                calleeType = scopedFn;
            }
        }
        if (calleeType.Equals(LuaType.Any)) return LuaType.Any;
        if (CallTarget(calleeType,callee) is { } fn)
        {
            var candidates=fn.UnionBranches;
            fn = Instantiate(fn, expr, scope);
            CheckCallArgs(expr, fn, scope,candidates);
            if (fn.Returns.FirstOrDefault() is NamedType {Name:"self"} && callee.SyntaxKind==LuaSyntaxKind.IndexExpr && Operands(callee).FirstOrDefault() is {} prefix)
            {
                var instance=InferExpr(prefix,scope);
                if(instance is GenericType) return instance;
                var className=ReceiverClassName(prefix) ?? ClassMembers.Name(instance);
                if(className!=null && (_classByName.GetValueOrDefault(className) ?? _globals?.FindClass(className)) is {} ownerClass)
                {
                    if(ownerClass.Generics.Count==0) return new NamedType(className);
                    var slots=new Dictionary<string,LuaType>();
                    ClassMembers.FillGenericDefaults(ownerClass.Generics,ownerClass.GenericDefaults,slots);
                    return new GenericType(new NamedType(className),ownerClass.Generics.Select(g=>slots.GetValueOrDefault(g) ?? ownerClass.GenericBounds.GetValueOrDefault(g) ?? LuaType.Unknown).ToArray());
                }
            }
            if (fn.Returns.Count == 0 && fn.ReceiverResult != null) return ReceiverReturn(fn.ReceiverResult, expr, scope);
            return fn.Returns.Count > 0 ? FunctionType.SlotAt(fn.Returns, 0) : LuaType.Unknown;
        }
        if (expr.SyntaxKind == LuaSyntaxKind.TypeCallExpr)
        {
            return LuaType.String;
        }


        return LuaType.Unknown;
    }

    public void AttachWorkspace(Workspace workspace, GlobalSymbolTable globals)
    {
        _workspace = workspace;
        _globals = globals?.ForFile(_tree.Root,_analysisPath);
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
                if (values[i].SyntaxKind != LuaSyntaxKind.RequireCallExpr || ShadowsRequire(values[i]))
                {
                    continue;
                }

                var name = names[i].NameText();
                if (name is null)
                {
                    continue;
                }

                var type = InferRequire(values[i]);
                var symbol = _root.InnermostAt(names[i].Start).Symbols.FirstOrDefault(s =>
                    s.Kind == SymbolKind.Local && s.Name == name && s.Range.Start == names[i].Start);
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

    internal bool ShadowsRequire(SyntaxNode call) => call.FirstChild(LuaSyntaxKind.NameExpr) is { } name &&
        VisibleDeclaration(name) is { Kind: SymbolKind.Local or SymbolKind.Param };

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
            return _emmyrc.LoadStandardLibrary ? StdLib.BuiltinModule(module, _emmyrc.RuntimeVersion) ?? LuaType.Unknown : LuaType.Unknown;
        }

        return LuaType.Module(module, file.ExportType);
    }

    private LuaType InferIndex(SyntaxNode expr, Scope scope)
    {
        if (_castMemberReads.TryGetValue(expr.Range,out var castRead)) return ResolveAlias(castRead);
        var table = expr.ChildNodes().FirstOrDefault(n => IsExpr(n.SyntaxKind));
        if (table is null)
        {
            return LuaType.Unknown;
        }

        if (MemberIdentity(expr) is {} key)
        {
            if (_methods.TryGetValue(key,out var methods) &&
                methods.LastOrDefault(m=>m.Start<=expr.Start).Signature is {} signature) return signature;
            if (_globals?.ExternalMethod(key.path,_analysisPath) is {} external)
            {
                var receiver=table;
                while(receiver?.SyntaxKind is LuaSyntaxKind.IndexExpr or LuaSyntaxKind.SafeIndexExpr)
                    receiver=Operands(receiver).FirstOrDefault();
                if(receiver!=null && VisibleDeclaration(receiver)?.Kind is null or SymbolKind.Global) return external;
            }
        }
        if (table.SyntaxKind == LuaSyntaxKind.NameExpr && table.NameText() is { } library && _emmyrc.LoadStandardLibrary && StdLib.IsLibrary(library) && VisibleDeclaration(table) == null &&
            IndexKey(expr) is string memberName && StdLib.FindMember(library,memberName,_emmyrc.RuntimeVersion) is { } builtinMember)
            return builtinMember;
        if (_workspace?.DynamicImports?.Resolve(_workspace,expr,n=>VisibleDeclaration(n) is {Kind:SymbolKind.Local or SymbolKind.Param}) is { } loaded)
            return LuaType.Module(loaded.ModuleName,loaded.ExportType);
        var tableType = DiagnosticBound(UnwrapModule(InferExpr(table, scope)), expr);
        if (tableType.Equals(LuaType.Any)) return LuaType.Any;
        if (tableType is NullableType optionalReceiver) tableType=optionalReceiver.Inner;
        if (Operands(expr).ElementAtOrDefault(1) is {} projectionKey && !IsFieldWrite(expr) && ProjectLiteralIndex(table,projectionKey,tableType,scope) is {} projected) return projected;
        if (_emmyrc.LoadStandardLibrary && (tableType.Equals(LuaType.String) || tableType is LiteralType {Value:string}) &&
            IndexKey(expr) is string stringKey && StdLib.FindMember("string",stringKey,_emmyrc.RuntimeVersion) is {} stringMethod)
            return stringMethod;
        // A chain of bare aliases without a structural boundary has no concrete member set.
        if (tableType is NamedType reference && FindTypeAlias(reference.Name)?.Type is NamedType)
        {
            var seen=new HashSet<string>(StringComparer.Ordinal);
            while (FindTypeAlias(reference.Name) is { Generics.Count:0, Type:NamedType next })
            {
                if (!seen.Add(reference.Name)) return LuaType.Any;
                reference=next;
            }
        }
        if (table.SyntaxKind == LuaSyntaxKind.NameExpr && VisibleDeclaration(table)?.Syntax?.Parent is { } declaration &&
            IndexKey(expr) is string enumKey && FindLeadingDocs(declaration).SelectMany(c => c.ChildrenOfKind(LuaSyntaxKind.DocTagEnum)).FirstOrDefault() is { } enumTag &&
            _enums.FirstOrDefault(e => e.Range.Equals(enumTag.Range)) is { } enumeration &&
            !enumeration.Fields.Any(f => f.Name == enumKey) && !enumeration.HasDynamicValues && !enumeration.ConstantNames.ContainsValue(enumKey))
            MissingRead(expr, tableType, enumKey);
        if (tableType is NamedType or GenericType && Operands(expr).ElementAtOrDefault(1) is { SyntaxKind:LuaSyntaxKind.NameExpr } enumKeyExpr &&
            InferExpr(enumKeyExpr,scope) is NamedType enumName && (_enums.FirstOrDefault(e=>e.Name==enumName.Name) ?? _globals?.FindEnum(enumName.Name)) is { HasDynamicValues:false } keys &&
            keys.Constants.Count>0 && keys.Constants.All(k=>k is string))
        {
            var members=ClassMembers.Resolve(tableType,n=>_classByName.GetValueOrDefault(n) ?? _globals?.FindClass(n),FindTypeAlias);
            var found=keys.Constants.Cast<string>().Select(k=>members.FirstOrDefault(m=>m.Name==k)).ToArray();
            if (found.All(m=>m!=null)) return LuaType.UnionOf(found.Select(m=>m.Optional ? new NullableType(m.Type) : m.Type).ToArray());
        }
        if (tableType is TupleType tuple && IndexKey(expr) is long position && position > 0 && position <= int.MaxValue)
            return FunctionType.SlotAt(tuple.Elements, (int)position - 1);
        if (tableType is FunctionType { IsCFunctionPointer:true } && FfiIndexKey(expr) is string callbackMethod)
            return StdLib.CallbackMethods.Fields.FirstOrDefault(f=>f.Name==callbackMethod)?.ValueType ?? LuaType.Unknown;
        if (tableType is CSequence sequenceType)
        {
            if (IndexKey(expr) is long) return sequenceType.Element;
            if (Operands(expr).ElementAtOrDefault(1) is { } subscript && InferExpr(subscript, scope).Equals(LuaType.Integer))
                return sequenceType.Element;
            if (sequenceType.Pointer) tableType = sequenceType.Element;
        }
        if (tableType is CRecord record && FfiIndexKey(expr) is string cField)
            return record.Fields.GetValueOrDefault(cField) ?? record.Prototype?.Fields.FirstOrDefault(f => f.Name == cField)?.ValueType
                ?? record.Prototype?.Fields.FirstOrDefault(f => f.Name == null)?.ValueType ?? LuaType.Unknown;
        if (_cdefs.Count > 0 && ReferenceEquals(tableType, StdLib.FfiMember("C")) && FfiIndexKey(expr) is string symbolName &&
            DeclarationsAt(expr.Start).Symbols.TryGetValue(symbolName, out var constant)) return constant;
        if (tableType is NullableType nullable) tableType = nullable.Inner;
        if (tableType is IntersectionType intersection && IndexKey(expr) is string memberKey)
        {
            var matches = intersection.Types.SelectMany(part => ClassMembers.Resolve(part,
                n => _globals?.FindClass(n) ?? _classByName.GetValueOrDefault(n), FindTypeAlias))
                .Where(f => f.Name == memberKey).Select(f => f.Type).ToArray();
            if (matches.Length > 0) return ClassMembers.Combine(tableType,matches);
        }
        if (tableType is UnionType union && !IsFieldWrite(expr) && IndexKey(expr) is string nameKey)
        {
            var values = new List<LuaType>();
            bool allMissing = true, absentBranch = false;
            foreach (var branch in union.Types)
            {
                var type = branch is NullableType optional ? optional.Inner : branch;
                if (type.Equals(LuaType.Nil)) continue;
                var value = type switch
                {
                    GenericType map when map.Base.Equals(LuaType.Table) && map.Args.Count == 2 &&
                        TypeCheck.IsAssignable(map.Args[0], LuaType.String) => map.Args[1],
                    ObjectType objType => objType.Fields.FirstOrDefault(f => f.Name == nameKey)?.ValueType,
                    NamedType or GenericType => ClassMembers.Resolve(type, n => _globals?.FindClass(n) ?? _classByName.GetValueOrDefault(n), FindTypeAlias)
                        .FirstOrDefault(f => f.Name == nameKey)?.Type ?? (_emmyrc.LoadStandardLibrary ? StdLib.FindMember(ClassMembers.Name(type), nameKey, _emmyrc.RuntimeVersion) : null),
                    _ => null
                };
                if (value != null) values.Add(value);
                else if (!RejectsField(type, nameKey)) allMissing = false;
                else if(type is NamedType or GenericType && !union.Types.Any(t=>t is GenericType)) absentBranch=true;
            }
            if (values.Count > 0)
            {
                var merged=LuaType.UnionOf(values.ToArray());
                return absentBranch && !MayBeNil(merged) ? new NullableType(merged) : merged;
            }
            if (allMissing) MissingRead(expr, tableType, nameKey);
            return LuaType.Unknown;
        }
        var field = expr.ChildTokens().LastOrDefault(t => t.TokenKind == LuaTokenKind.TkName)?.Text;
        if (field == null && IsIndexer(expr) && IndexKey(expr) is string literalField) field = literalField;
        if (tableType is ArrayType or GenericType && !IsFieldWrite(expr) &&
            TypedIndex(expr, tableType, scope) is { } element) return element;
        if (tableType is ObjectType indexed && !IsFieldWrite(expr))
        {
            var keyExpr = field == null ? Operands(expr).Skip(1).FirstOrDefault() : null;
            if (ChoiceRead(keyExpr, indexed, false) is { } choice) return choice;
            var indexKey = IndexKey(expr);
            field = indexKey as string;
            if (indexKey != null && indexed.Fields.FirstOrDefault(f => Equals(FieldKey(f), indexKey)) is { } exact) return exact.ValueType;
            var keyType = keyExpr == null ? LuaType.String : InferExpr(keyExpr, scope);
            if (indexKey == null && keyExpr?.SyntaxKind == LuaSyntaxKind.NameExpr && keyType.Equals(LuaType.Integer))
            {
                var elements = indexed.Fields.Where(f => FieldKey(f) is long).Select(f => f.ValueType).ToArray();
                if (elements.Length > 0) return LuaType.UnionOf(elements.Append(LuaType.Nil).ToArray());
            }
            if (indexed.Fields.FirstOrDefault(f => FieldKey(f) == null && (f.KeyType == null || TypeCheck.IsAssignable(f.KeyType, keyType))) is { } dynamicField)
                return dynamicField.ValueType;
            if(indexKey==null && keyExpr!=null && keyType.Equals(LuaType.String) && indexed.Metatable==null)
            {
                var possible=indexed.Fields.Where(f=>FieldKey(f) is string).Select(f=>f.ValueType).Distinct().ToArray();
                if(possible.Length>0 && possible.All(t=>t.Equals(LuaType.String) || t is LiteralType {Value:string}))return new NullableType(LuaType.String);
            }
            if (indexKey is string missing && RejectsField(indexed,missing))
            {
                if (table.SyntaxKind==LuaSyntaxKind.NameExpr && VisibleDeclaration(table)?.Syntax?.Parent is {} owner &&
                    TypeFromDocs(owner) is ObjectType)
                {
                    MissingRead(expr,indexed,missing);
                    return LuaType.Nil;
                }
                if(indexed.Metatable is ObjectType meta && !meta.Fields.Any(f=>f.Name=="__index")) return LuaType.Nil;
                if(indexed.Metatable==null && Operands(expr).ElementAtOrDefault(1)?.SyntaxKind==LuaSyntaxKind.LiteralExpr && indexed.Fields.Count>0 &&
                    indexed.Fields.All(f=>FieldKey(f)!=null)) return LuaType.Nil;
            }
            if (indexKey != null && indexed.Metatable == null && indexed.ClearedKeys?.Contains(indexKey) == true)
                return LuaType.Nil;
        }
        if (tableType == LuaType.Table && ReceiverClassName(table) is { } declaredClass)
            tableType = LuaType.Named(declaredClass);
        if (tableType is NamedType or GenericType && ClassMembers.Name(tableType) is { } typeName &&
            Hierarchy(typeName).SelectMany(c => c.Indexers).FirstOrDefault(f => f.KeyType ==
                (IndexKey(expr) is long ? LuaType.Integer : IndexKey(expr) is string ? LuaType.String : null)) is { } indexer &&
            (field == null || !Hierarchy(typeName).Any(c => c.Fields.Any(f => f.Name == field)))) return indexer.ValueType;
        if (field is null && tableType is NamedType or GenericType)
        {
            field=IndexKey(expr) as string;
            if(field==null && Operands(expr).ElementAtOrDefault(1) is {} subscript && InferExpr(subscript,scope) is LiteralType {Value:string known}) field=known;
        }
        if (field is null) return LuaType.Unknown;

        if (tableType is NamedType or GenericType)
        {
            var member = ClassMembers.Resolve(tableType, name => _globals?.FindClass(name) ?? _classByName.GetValueOrDefault(name), FindTypeAlias).FirstOrDefault(f => f.Name == field);
            if (member != null) return member.Optional && !IsFieldWrite(expr) && !MayBeNil(member.Type)
                ? new NullableType(member.Type) : member.Type;
        }
        if (tableType is NamedType named)
        {
            var std = _emmyrc.LoadStandardLibrary ? StdLib.FindMember(named.Name, field, _emmyrc.RuntimeVersion) : null;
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

            if (!IsIndexer(expr) || RejectsField(named, field)) MissingRead(expr, named, field);
            // A write on another instance is not a declaration on this class.
            if(!IsFieldWrite(expr) && _instanceWrites.TryGetValue((named.Name,field),out var writes) &&
                table.SyntaxKind==LuaSyntaxKind.NameExpr && VisibleDeclaration(table) is {Kind:SymbolKind.Local} local &&
                writes.Any(w=>w.Site<expr.Start && w.Receiver!=local.Range.Start) &&
                !writes.Any(w=>w.Site<expr.Start && w.Receiver==local.Range.Start) && RejectsField(named,field)) return LuaType.Nil;
            // An instance does not inherit extra assignments made on the global class table.
            if (!IsFieldWrite(expr) && RejectsField(named,field) && table.NameText()!=named.Name &&
                _classTableWrites.Contains((named.Name,field))) return LuaType.Nil;
        }
        else if (tableType is GenericType && RejectsField(tableType, field))
        {
            MissingRead(expr, tableType, field);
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

    private AliasSymbol FindTypeAlias(string name) => name == null ? null :
        _aliasByName.GetValueOrDefault(name) ?? _globals?.FindAlias(name);

    private LuaType ProjectType(LuaType target, LuaType index = null, bool includeOptional = true)
    {
        if (index is UnionType keys)
            return LuaType.UnionOf(keys.Types.Select(k => ProjectType(target,k)).ToArray());
        if (target is UnionType variants)
            return LuaType.UnionOf(variants.Types.Select(v => ProjectType(v,index)).ToArray());
        if (target is IntersectionType intersection)
        {
            var parts = intersection.Types.Select(t => ProjectType(t,index))
                .Where(t => !t.Equals(LuaType.Unknown)).ToArray();
            if (parts.Length == 0) return LuaType.Unknown;
            return index == null ? LuaType.UnionOf(parts) : ClassMembers.Combine(target,parts);
        }
        var entries = new List<(LuaType Key,LuaType Value,bool Optional)>();
        ClassSymbol Lookup(string name) => _globals?.FindClass(name) ?? _classByName.GetValueOrDefault(name);
        switch (target)
        {
            case ObjectType obj:
                foreach (var f in obj.Fields)
                {
                    var key = FieldKey(f) is { } exact ? new LiteralType(exact) : f.KeyType;
                    if (key != null) entries.Add((key,f.ValueType,f.Optional));
                }
                break;
            case ArrayType array: entries.Add((LuaType.Integer,array.Element,false)); break;
            case TupleType tuple:
                for (int i=0;i<tuple.Elements.Count;i++) entries.Add((new LiteralType((long)i+1),tuple.Elements[i],false));
                break;
            case GenericType g when g.Base.DisplayName == "table" && g.Args.Count == 2:
                entries.Add((g.Args[0],g.Args[1],false)); break;
            case NamedType or GenericType when Lookup(ClassMembers.Name(target)) != null:
                foreach (var f in ClassMembers.Resolve(target,Lookup,FindTypeAlias)) entries.Add((new LiteralType(f.Name),f.Type,f.Optional));
                break;
            default: return index == null ? new KeyOfType(target) : new IndexedType(target,index);
        }
        if (index == null) return LuaType.UnionOf(entries.Select(e=>e.Key).ToArray());
        if (index is NamedType or KeyOfType or IndexedType) return new IndexedType(target,index);
        var matches = entries.Where(e=>e.Key.Equals(index)).ToArray();
        if (matches.Length == 0) matches = entries.Where(e=>TypeCheck.IsAssignable(e.Key,index)).ToArray();
        return matches.Length == 0 ? LuaType.Unknown : LuaType.UnionOf(matches.Select(e=>includeOptional && e.Optional ? LuaType.UnionOf(e.Value,LuaType.Nil) : e.Value).ToArray());
    }

    internal LuaType ValueShape(SyntaxNode expr)
    {
        if(expr.SyntaxKind is LuaSyntaxKind.TableObjectExpr or LuaSyntaxKind.TableArrayExpr or LuaSyntaxKind.TableEmptyExpr)
        {
            var state=new State();
            return InitializeTable(expr,state,state);
        }
        return InferExpr(expr,_root.InnermostAt(expr.Start));
    }

    internal bool CheckContract(LuaType target,LuaType source)
    {
        if(TypeCheck.IsAssignable(target,source)) return true;
        // Keep the named recursion boundary when either side is already expanded.
        var expected=ResolveAlias(target);
        if(TypeCheck.IsAssignable(expected,source)) return true;
        var actual=ResolveAlias(source);
        return TypeCheck.IsAssignable(target,actual) || SatisfiesBound(expected,actual);
    }

    internal string DescribeType(LuaType type)
    {
        static string Render(LuaType value) => value is GenericType instance && instance.Args.Any(a=>a is FunctionType {Params.Count:>0,Returns.Count:0} f && f.Params.All(p=>p.Type.Equals(LuaType.Unknown)))
            ? instance.Base.HumanizeType()+"<"+string.Join(",",instance.Args.Select(a=>a is FunctionType {Params.Count:>0,Returns.Count:0} f && f.Params.All(p=>p.Type.Equals(LuaType.Unknown)) ? "fun("+string.Join(", ",f.Params.Select(p=>p.Name))+") -> any" : a.HumanizeType()))+">"
            : value is ObjectType {Fields.Count: > 5, PrototypeClass: null} obj
            ? "{\n" + string.Concat(obj.Fields.Select(f => $"    {f},\n")) + "}" : value.HumanizeType();
        var name = (type is GenericType g ? g.Base : type) as NamedType;
        if (name == null || FindTypeAlias(name.Name) is not {} alias) return Render(type);
        var args = (type as GenericType)?.Args ?? [];
        if (args.Count < alias.Generics.Count && alias.Generics.Skip(args.Count).All(alias.GenericDefaults.ContainsKey))
        {
            var slots = alias.Generics.Zip(args).ToDictionary(p => p.First,p => p.Second);
            ClassMembers.FillGenericDefaults(alias.Generics,alias.GenericDefaults,slots);
            if (alias.Generics.All(slots.ContainsKey)) type = new GenericType(name,alias.Generics.Select(k=>slots[k]).ToArray());
        }
        var expanded = ResolveAlias(type);
        return expanded == null || expanded.Equals(type) ? Render(type) : Render(type) + " = " + Render(expanded);
    }

    private LuaType ResolveAlias(LuaType type)
    {
        var active = new HashSet<string>();
        LuaType Expand(LuaType t)
        {
            if (t == null) return null;
            if (StdLib.IsFfiIntrinsic(t) || StdLib.IsStandardSignature(t) || t is FunctionType { IsCFunctionPointer:true }) return t;
            if (t is MappedType mapped)
            {
                if (mapped.Keys is KeyOfType { Target:NamedType keySource } && Unbound(keySource)) return mapped;
                var domain = Expand(mapped.Keys);
                if (domain is KeyOfType or NamedType || domain.Equals(LuaType.Unknown)) return mapped;
                var fields = new List<ObjectField>();
                IEnumerable<LuaType> keysToMap = domain is UnionType union ? union.Types : [domain];
                foreach (var key in keysToMap)
                {
                    if (key.Equals(LuaType.Never)) continue;
                    var scope = new Dictionary<string,LuaType> { [mapped.Slot] = key };
                    var output = mapped.Rename == null ? key : Expand(ClassMembers.Replace(mapped.Rename,scope));
                    if (output.Equals(LuaType.Never)) continue;
                    var body = ClassMembers.Replace(mapped.Value,scope);
                    var source = mapped.Keys is KeyOfType origin ? Expand(origin.Target) : null;
                    var originalField = (source as ObjectType)?.Fields.FirstOrDefault(f =>
                        key is LiteralType literal ? Equals(FieldKey(f),literal.Value) : key.Equals(f.KeyType));
                    var classField = source is NamedType or GenericType && key is LiteralType { Value:string name }
                        ? ClassMembers.Resolve(source,n=>_globals?.FindClass(n) ?? _classByName.GetValueOrDefault(n),FindTypeAlias)
                            .FirstOrDefault(f=>f.Name == name) : null;
                    var optional = mapped.Optional ?? originalField?.Optional ?? classField?.Optional ?? false;
                    // Preserve explicit nil in the declared value, not the nil added by reading an absent field.
                    var value = body is IndexedType x && key.Equals(x.Index) && source != null && source.Equals(Expand(x.Target))
                        ? ProjectType(source,key,false) : Expand(body);
                    bool readOnly = mapped.ReadOnly ?? originalField?.ReadOnly ?? false;
                    IEnumerable<LuaType> outputs = output is UnionType keysOut ? keysOut.Types : [output];
                    foreach (var destination in outputs)
                    {
                        if (destination.Equals(LuaType.Never)) continue;
                        var previous = fields.FindIndex(f=>destination.Equals(FieldKey(f) is { } k ? new LiteralType(k) : f.KeyType));
                        var nameKey = (destination as LiteralType)?.Value as string;
                        var merged = previous < 0 ? value : LuaType.UnionOf(fields[previous].ValueType,value);
                        var priorField = previous < 0 ? null : fields[previous];
                        var field = new ObjectField(nameKey,merged,optional && (priorField?.Optional ?? true),
                            nameKey == null ? destination : null,readOnly || priorField?.ReadOnly == true)
                        {
                            // Renamed and many-to-one keys cannot safely share the source rename identity.
                            Definition = previous < 0 && destination.Equals(key)
                                ? originalField?.Definition ?? classField?.Definition : null
                        };
                        if (previous < 0) fields.Add(field);
                        else fields[previous] = field;
                    }
                }
                return new ObjectType(fields);
            }
            if (t is UnionType alternatives)
                return LuaType.UnionOf(alternatives.Types.Select(Expand).Where(v => !v.Equals(LuaType.Never)).ToArray());
            if (t is ConditionalType condition)
            {
                var subject = Expand(condition.Subject);
                if (subject is NamedType pending && !Hierarchy(pending.Name).Any()) return condition;
                if (condition.ConstructorPattern)
                {
                    var constructor = ClassCall(subject,null);
                    if (constructor == null) return Expand(condition.No);
                    subject = constructor;
                }
                var captures = new Dictionary<string,(LuaType Covariant,LuaType Contravariant)>();
                bool AcceptWrapped(LuaType pattern,LuaType actual,bool inverse)
                {
                    // A nil-compatible wrapped member keeps the original, unsplit binding.
                    if (!inverse && pattern.Equals(LuaType.Nil) && (actual is NullableType ||
                        actual is UnionType union && union.Types.Contains(LuaType.Nil))) return true;
                    return Accept(pattern,actual,inverse);
                }
                bool Accept(LuaType pattern,LuaType actual,bool inverse = false)
                {
                    if (pattern is InferSlot slot)
                    {
                        var (positive,negative) = captures.GetValueOrDefault(slot.Name);
                        if (!inverse) positive = positive == null ? actual : LuaType.UnionOf(positive,actual);
                        else if (negative == null || SatisfiesBound(negative,actual)) negative = actual;
                        else if (!SatisfiesBound(actual,negative)) negative = negative is PrimitiveType && actual is PrimitiveType
                            ? LuaType.Never : LuaType.IntersectionOf(negative,actual);
                        captures[slot.Name] = (positive,negative);
                        return true;
                    }
                    if (pattern is FunctionType signature && actual is FunctionType supplied)
                    {
                        for (int i=0;i<signature.Params.Count;i++)
                        {
                            var param = signature.Params[i];
                            if (param.Vararg)
                            {
                                var tail = supplied.Params.Skip(i).ToArray();
                                if (param.Type is InferSlot)
                                {
                                    LuaType pack = tail is [{ Vararg:true } rest] ? rest.Type :
                                        new TupleType(tail.Select(v=>v.Vararg ? new VariadicType(v.Type) : v.Type).ToArray());
                                    if (!Accept(param.Type,pack,!inverse)) return false;
                                }
                                else if (tail.Any(v=>!Accept(param.Type,v.Type,!inverse))) return false;
                                break;
                            }
                            if (i >= supplied.Params.Count)
                            {
                                if (param.Optional) continue;
                                return false;
                            }
                            if (!Accept(param.Type,supplied.Params[i].Type,!inverse)) return false;
                        }
                        if (signature.Returns.Skip(supplied.Returns.Count).Any(t=>!t.Equals(LuaType.Any))) return false;
                        return signature.Returns.Zip(supplied.Returns).All(pair=>Accept(pair.First,pair.Second,inverse));
                    }
                    if (pattern is TupleType tuple && actual is TupleType suppliedTuple)
                        return tuple.Elements.Count == suppliedTuple.Elements.Count &&
                            tuple.Elements.Zip(suppliedTuple.Elements).All(pair => AcceptWrapped(pair.First,pair.Second,inverse));
                    if (pattern is ArrayType array && actual is ArrayType input)
                        return Accept(array.Element,input.Element,inverse);
                    if (pattern is ObjectType obj)
                    {
                        foreach (var field in obj.Fields)
                        {
                            var key = FieldKey(field) is { } exact ? new LiteralType(exact) : field.KeyType;
                            if (key == null) return false;
                            var member = ProjectType(actual,key);
                            if (member.Equals(LuaType.Unknown) || member is IndexedType)
                            {
                                if (field.Optional) continue;
                                return false;
                            }
                            if (!AcceptWrapped(field.ValueType,member,inverse)) return false;
                        }
                        return true;
                    }
                    if (pattern is GenericType p && actual is GenericType a && p.Base.Equals(a.Base))
                        return p.Args.Count == a.Args.Count && p.Args.Zip(a.Args).All(pair=>Accept(pair.First,pair.Second,inverse));
                    if (!inverse && pattern is GenericType ancestor && actual is NamedType or GenericType or IntersectionType)
                    {
                        var matched = false;
                        foreach (var instance in AncestorInstances(actual,ancestor))
                        {
                            // A later argument can invalidate captures from earlier arguments.
                            var previous = captures;
                            captures = new(previous);
                            if (ancestor.Args.Count == instance.Args.Count &&
                                ancestor.Args.Zip(instance.Args).All(pair => Accept(pair.First,pair.Second))) matched = true;
                            else captures = previous;
                        }
                        if (matched) return true;
                    }
                    return inverse ? SatisfiesBound(actual,pattern) : SatisfiesBound(pattern,actual);
                }
                var targetPattern = Expand(condition.Pattern);
                if (targetPattern.Equals(LuaType.Unknown) && !subject.Equals(LuaType.Any)) return Expand(condition.Yes);
                if (subject.Equals(LuaType.Any) || subject.Equals(LuaType.Unknown) || subject.Equals(LuaType.Never))
                {
                    // Structural infer patterns are matched before the ordinary extends rules.
                    bool hasInfer = false;
                    LuaType Inspect(LuaType part)
                    {
                        if (part is InferSlot) hasInfer = true;
                        else if (!hasInfer && part is not ConditionalType) ClassMembers.MapChildren(part,Inspect);
                        return part;
                    }
                    Inspect(targetPattern);
                    if (!hasInfer)
                    {
                        if (subject.Equals(LuaType.Any)) return Expand(LuaType.UnionOf(condition.Yes,condition.No));
                        return Expand(subject.Equals(LuaType.Never) || targetPattern.Equals(LuaType.Any) ||
                            targetPattern.Equals(LuaType.Unknown) ? condition.Yes : condition.No);
                    }
                }
                return Expand(Accept(targetPattern,subject)
                    ? ClassMembers.Replace(condition.Yes,captures.ToDictionary(pair => pair.Key,
                        pair => pair.Value.Covariant ?? pair.Value.Contravariant)) : condition.No);
            }
            if (t is TypeArithmetic arithmetic)
            {
                var left=Expand(arithmetic.Left);
                var right=Expand(arithmetic.Right);
                if (Unbound(left) || Unbound(right)) return new TypeArithmetic(left,right,arithmetic.Remove);
                return arithmetic.Remove ? ApplyCast(left,right,-1) : LuaType.UnionOf(left,right);
            }
            if (t is GenericType { Base:NamedType { Name:"Merge" } } merge)
            {
                if (merge.Args.Count!=2) return LuaType.Unknown;
                var operands=merge.Args.Select(Expand).ToArray();
                if (operands.Any(Unbound)) return new GenericType(merge.Base,operands);
                var merged=new Dictionary<object,ObjectField>();
                bool known=false;
                foreach (var operand in operands)
                {
                    var seen=new HashSet<object>();
                    foreach(var member in MergeFields(operand))
                    {
                        known=true;
                        if(FieldKey(member) is {} key && seen.Add(key)) merged[key]=member;
                    }
                    known |= operand is ObjectType;
                }
                return known ? new ObjectType(merged.Values.ToArray()) : LuaType.Unknown;
            }
            bool Unbound(LuaType value) => value is NamedType slot && _classByName.GetValueOrDefault(slot.Name)==null &&
                _globals?.FindClass(slot.Name)==null && FindTypeAlias(slot.Name)==null && !_enums.Any(e=>e.Name==slot.Name);
            IEnumerable<ObjectField> MergeFields(LuaType value) => value switch
            {
                ObjectType obj => obj.Fields,
                IntersectionType parts => parts.Types.SelectMany(MergeFields),
                UnionType variants => variants.Types.SelectMany(MergeFields),
                TupleType tuple => tuple.Elements.Select((v,i)=>new ObjectField(null,v,keyType:new LiteralType((long)i+1))),
                NamedType or GenericType => ClassMembers.Resolve(value,k=>_classByName.GetValueOrDefault(k) ?? _globals?.FindClass(k),FindTypeAlias)
                    .Select(f=>new ObjectField(f.Name,f.Type,f.Optional)),
                _=>[]
            };
            if (t is KeyOfType keys) return ProjectType(Expand(keys.Target));
            if (t is IndexedType access) return ProjectType(Expand(access.Target),Expand(access.Index));
            var generic = t as GenericType;
            if ((generic?.Base ?? t) is not NamedType n) return ClassMembers.MapChildren(t, Expand);
            if (FindTypeAlias(n.Name) is not { } alias)
            {
                // Do not expand the base of an explicit instance as a second, bare instance.
                LuaType ExpandArgument(LuaType argument)
                {
                    if(argument is NamedType named)
                    {
                        if(FindTypeAlias(named.Name)?.Type is FunctionType)return argument;
                        var child=_classByName.GetValueOrDefault(named.Name)??_globals?.FindClass(named.Name);
                        if(child?.GenericDefaults.Values.OfType<NamedType>().Any(d=>d.Name==n.Name)==true)return argument;
                    }
                    return Expand(argument);
                }
                var args = generic?.Args.Select(ExpandArgument).ToArray() ?? [];
                var instance = generic == null ? t : new GenericType(n, args);
                var cls = _classByName.GetValueOrDefault(n.Name) ?? _globals?.FindClass(n.Name);
                if (cls == null || args.Length >= cls.Generics.Count || cls.GenericDefaults.Count == 0 ||
                    cls.Generics.Skip(args.Length).Any(key => !cls.GenericDefaults.ContainsKey(key))) return instance;
                if (!active.Add(n.Name)) return instance;
                try
                {
                    var slots = cls.Generics.Zip(args).ToDictionary(pair => pair.First, pair => pair.Second);
                    ClassMembers.FillGenericDefaults(cls.Generics, cls.GenericDefaults, slots);
                    var completed = new List<LuaType>(args);
                    foreach (var key in cls.Generics.Skip(args.Length))
                    {
                        var fallback = slots[key];
                        // Keep a named boundary for mutually recursive class defaults.
                        if (fallback is NamedType next && active.Contains(next.Name)) return instance;
                        completed.Add(Expand(fallback));
                    }
                    return new GenericType(n, completed);
                }
                finally { active.Remove(n.Name); }
            }
            if (active.Contains(n.Name)) return t;
            var map = new Dictionary<string, LuaType>();
            for (int i = 0; i < alias.Generics.Count; i++)
            {
                var key = alias.Generics[i];
                if (generic != null && i < generic.Args.Count) map[key] = Expand(generic.Args[i]);
            }
            ClassMembers.FillGenericDefaults(alias.Generics, alias.GenericDefaults, map);
            if (map.Count != alias.Generics.Count) return t;
            active.Add(n.Name);
            var result = Expand(ClassMembers.Replace(alias.Type, map));
            active.Remove(n.Name);
            return result;
        }
        return Expand(UnwrapModule(type));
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
                var symbol = ResolveValueDeclaration(node);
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

            if (ResolveValueDeclaration(nameExpr) is not null)
            {
                continue;
            }

            if (_globals?.FindValue(name) != null || IsBuiltin(name) || _emmyrc.LoadStandardLibrary && StdLib.IsLibrary(name, _emmyrc.RuntimeVersion) || _emmyrc.IsGlobal(name))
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

    private void CheckCallArgs(SyntaxNode call, FunctionType fn, Scope scope,IReadOnlyList<FunctionType> candidates=null)
    {
        candidates ??= fn.UnionBranches;
        var args = ArgumentSlots(call, scope, out var open);
        var required = fn.Params.ToList().FindLastIndex(RequiredParameter) + 1;
        if (!open && args.Length < required)
        {
            var range = call.FirstChild(LuaSyntaxKind.CallArgList)?.FirstToken(LuaTokenKind.TkRightParen)?.Range ?? call.Range;
            var names = fn.Params.Skip(args.Length).Where(RequiredParameter).Select(p => p.Name);
            ReportIssue("missing-parameter", range, $"Expected {required} argument(s), got {args.Length}. Missing: {string.Join(", ", names)}.");
        }
        var rest = fn.Params.Count > 0 && IsRest(fn.Params[^1]);
        for (int i = 0; i < args.Length; i++)
        {
            var (site, actual) = args[i];
            if (!rest && i >= fn.Params.Count)
            {
                ReportIssue("redundant-parameter", site.Range, $"Expected at most {fn.Params.Count} argument(s), got {args.Length}.");
                continue;
            }
            var p = fn.Params[Math.Min(i, fn.Params.Count - 1)];
            if (p.Optional && actual.Equals(LuaType.Nil)) continue;
            var expected = ResolveAlias(p.Type is VariadicType v ? v.Inner : p.Type);
            if (IsRest(p) && expected is TupleType tuple && i >= fn.Params.Count-1)
            {
                int position=i-fn.Params.Count+1;
                if (position>=tuple.Elements.Count && tuple.Elements.LastOrDefault() is not VariadicType)
                {
                    ReportIssue("redundant-parameter",site.Range,$"Expected at most {fn.Params.Count-1+tuple.Elements.Count} argument(s), got {args.Length}.");
                    continue;
                }
                expected = FunctionType.SlotAt(tuple.Elements,position);
            }
            if (expected is FunctionType && actual is UnionType flow && flow.Types.Contains(LuaType.Unknown) && site.SyntaxKind==LuaSyntaxKind.NameExpr &&
                VisibleDeclaration(site) is {} local && ResolveAlias(local.Type).Equals(expected) && flow.Types.All(t=>t.Equals(LuaType.Unknown)||t.Equals(LuaType.Nil)||t.Equals(expected))) continue;
            if (i == 0 && p.Name == "self" && expected is NamedType { Name: "self" } && ReceiverClassName(site) != null) continue;
            if (actual.Equals(LuaType.Table) && expected is UnionType variants && site.SyntaxKind==LuaSyntaxKind.NameExpr &&
                ReceiverClassName(site) is {} receiverClass && variants.Types.OfType<NamedType>().Any(t=>t.Name==receiverClass)) continue;
            if (actual is NamedType && !actual.Equals(expected)) actual = DiagnosticBound(actual, site);
            if (actual.Equals(LuaType.String) && site.SyntaxKind==LuaSyntaxKind.NameExpr &&
                VisibleDeclaration(site) is {} iteration && _iterationLiterals.TryGetValue(iteration,out var literals) &&
                StableBetween(iteration,iteration.Range.End,site.Start)) actual=literals;
            if (CheckContainerLiteral(site, expected, scope, "param-type-mismatch")) continue;
            if (expected is LiteralType literal && LiteralKey(site) is { } key && Equals(key,literal.Value)) continue;
            if (expected is NamedType or GenericType && actual is NamedType or GenericType or UnionType or IntersectionType && SatisfiesBound(expected, actual)) continue;
            if ((actual.Equals(LuaType.Never) && site.SyntaxKind==LuaSyntaxKind.CallExpr && !expected.Equals(LuaType.Never) && !expected.Equals(LuaType.Any) && !expected.Equals(LuaType.Unknown)) || !FitsDiagnostic(expected, actual, site))
            {
                var alternatives=candidates.Where(c=>c.Params.Count>i).Select(c=>c.Params[i].Type).ToArray();
                var contract=alternatives.Length>1 && alternatives.All(t=>!TypeCheck.IsAssignable(t,actual)) ? LuaType.UnionOf(alternatives) : expected;
                ReportIssue("param-type-mismatch", site.Range, $"Argument {i + 1} type '{TypeCheck.Display(actual)}' is not assignable to '{TypeCheck.Display(contract)}'.");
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
                var current = scope.InnermostAt(node.Range.Start);
                InferCall(node, current);
                if (node.SyntaxKind != LuaSyntaxKind.CallExpr || Operands(node).FirstOrDefault() is not { } target) continue;
                var type = target.SyntaxKind == LuaSyntaxKind.NameExpr ? VisibleDeclaration(target)?.Type : null;
                if (UnwrapModule(type ?? InferExpr(target, current)) is not FunctionType fn) continue;
                if (node.Parent?.SyntaxKind == LuaSyntaxKind.CallExprStat && fn.NoDiscardMessage is { } reason)
                    ReportIssue("discard-returns", target.Range, reason);
                if (!_emmyrc.IsDiagnosticEnabled("await-in-sync")) continue;
                var enclosing = node.Parent;
                while (enclosing != null && enclosing.SyntaxKind != LuaSyntaxKind.ClosureExpr) enclosing = enclosing.Parent;
                if (AsyncContext(enclosing)) continue;
                if (target.SyntaxKind==LuaSyntaxKind.NameExpr && target.NameText() is "pcall" or "xpcall" && VisibleDeclaration(target)==null &&
                    node.FirstChild(LuaSyntaxKind.CallArgList) is {} protectedArgs && Operands(protectedArgs).FirstOrDefault() is {} callback &&
                    InferExpr(callback,current) is FunctionType {Async:true}) ReportIssue("await-in-sync",callback.Range,"Async callback requires an async context.");
                var signature = Instantiate(fn, node, current);
                if (fn.Async || signature.Async) ReportIssue("await-in-sync", target.Range, "Async function can only be called in an async function.");
                if (node.FirstChild(LuaSyntaxKind.CallArgList) is { } args)
                    foreach (var (param, arg) in signature.Params.Zip(Operands(args)))
                        if (param.Type is FunctionType { Async: false } && UnwrapModule(InferExpr(arg, current)) is FunctionType { Async: true })
                            ReportIssue("await-in-sync", arg.Range, "Async callback passed to a synchronous parameter.");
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

        var names = Operands(node).TakeWhile(n=>n.Start<node.FirstToken(LuaTokenKind.TkAssign)?.Start).ToList();
        var values = CollectAssignValues(node);
        for (var i = 0; i < names.Count && i < values.Count; i++)
        {
            if(names[i].SyntaxKind!=LuaSyntaxKind.NameExpr) continue;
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

            var expected=_castContracts.GetValueOrDefault(names[i].Range,target.Type);
            if (CheckContainerLiteral(values[i], expected, scope, "assign-type-mismatch")) continue;
            var actual = InferExpr(values[i], scope);
            if (expected == LuaType.Nil && target.Syntax?.Parent is { } decl && TypeFromDocs(decl) == null && CollectAssignValues(decl).Count == 0) continue;
            if (!FitsDiagnostic(expected, actual, values[i]))
            {
                _diagnostics.Add(new SemanticDiagnostic
                {
                    Code = "assign-type-mismatch",
                    Message = $"cannot assign '{TypeCheck.Display(actual)}' to '{TypeCheck.Display(expected)}'",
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

        var tagged = ResolveAlias(TypeFromDocs(node));
        if (tagged is null)
        {
            if (FindLeadingDocs(node).SelectMany(d=>d.ChildrenOfKind(LuaSyntaxKind.DocTagClass)).LastOrDefault()?.NameText() is {} own &&
                CollectAssignValues(node).FirstOrDefault() is {} initial && initial.SyntaxKind is LuaSyntaxKind.NameExpr or LuaSyntaxKind.CallExpr)
            {
                var source=ReceiverClassName(initial) is {} cls ? new NamedType(cls) : InferExpr(initial,scope);
                if (source is NamedType or GenericType && ClassMembers.Name(source)!=own && !Hierarchy(own).Any(c=>c.Name==ClassMembers.Name(source) || c.Bases.Contains(ClassMembers.Name(source))) && _classByName.GetValueOrDefault(own)?.Bases.Contains(ClassMembers.Name(source))!=true && !SatisfiesBound(new NamedType(own),source) ||
                    source is PrimitiveType && !source.Equals(LuaType.Table) && !source.Equals(LuaType.Unknown) && !source.Equals(LuaType.Any) && !source.Equals(LuaType.Nil) && !FitsDiagnostic(new NamedType(own),source,initial))
                    ReportIssue("assign-type-mismatch",initial.Range,$"Cannot initialize '{own}' with '{source}'.");
            }
            return;
        }

        var values = CollectAssignValues(node);
        for(int index=0;index<values.Count;index++)
        {
            var value=values[index];
            if(index>0) tagged=ResolveAlias(AnnotationSlot(node,index,null));
            if(tagged==null) break;
            if (CheckContainerLiteral(value, tagged, scope, "assign-type-mismatch")) continue;
            var actual = InferExpr(value, scope);
            if (!FitsDiagnostic(tagged, actual, value))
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
                if (UnshadowedCall(typeCall) && literal is not null)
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

    private bool IsBuiltin(string name) => _emmyrc.LoadStandardLibrary && StdLib.FindGlobal(name, _emmyrc.RuntimeVersion) != null || name is "true" or "false" or "nil";
}
