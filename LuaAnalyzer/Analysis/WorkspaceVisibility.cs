using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private enum Access { Public, Internal, File }
    private readonly List<(string Name, Access Access, SourceRange Range)> _typeAccess = [];
    internal string TypeAccess(string name) => _typeAccess.FirstOrDefault(t=>t.Name==name).Access switch
    { Access.File => "file", Access.Internal => "internal", _ => null };
    internal ModuleVisibility ExportVisibility { get; private set; }
    internal bool HasModuleReturn { get; private set; }
    internal SyntaxNode SingleExport()
    {
        SyntaxNode first = null;
        Symbol binding = null;
        foreach (var ret in OwnReturns(_tree.Root))
        {
            if (ReachableModuleReturns?.Contains(ret.Start) == false) continue;
            var value = Operands(ret).FirstOrDefault();
            if (value == null) return null;
            var owner = value.SyntaxKind == NameExpr ? VisibleDeclaration(value) : null;
            if (first != null && (owner == null || owner != binding)) return null;
            first ??= value;
            binding = owner;
        }
        return first;
    }
    internal bool CanImport(Workspace workspace, string source, string target) =>
        ExportVisibility.Merge(workspace.FindFile(target)?.SourceVisibility ?? ModuleVisibility.Default)
            .Allows(workspace.LibraryOf(source) == workspace.LibraryOf(target));

    private void CheckWorkspaceVisibility(string path)
    {
        var space=_tree.Root.DescendantsAndSelf().LastOrDefault(t=>t.SyntaxKind==DocTagNamespace)?.FirstToken(TkName)?.Text;
        foreach (var tag in _tree.Root.DescendantsAndSelf())
        {
            if (tag.SyntaxKind == DocTagMeta && tag.GetText().Trim().Split((char[])null, StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) is "_" or "no-require")
                ExportVisibility = ModuleVisibility.Hide;
            if (tag.SyntaxKind is not (DocTagClass or DocTagInterface or DocTagAlias or DocTagEnum) || tag.FirstToken(TkName) is not { } token) continue;
            var flags = tag.FirstChild(DocTypeFlag)?.ChildTokens().Select(t => t.Text).ToHashSet() ?? [];
            var access = flags.Contains("file") ? Access.File : flags.Contains("internal") ? Access.Internal : Access.Public;
            var qualified=space==null || token.Text.StartsWith(space+".",StringComparison.Ordinal)?token.Text:space+"."+token.Text;
            _typeAccess.Add((qualified, access, token.Range));
        }
        foreach (var ret in OwnReturns(_tree.Root))
        {
            if (ReachableModuleReturns?.Contains(ret.Start) == false || Operands(ret).FirstOrDefault() is not { } value) continue;
            HasModuleReturn = true;
            var owner = value.SyntaxKind == NameExpr ? VisibleDeclaration(value)?.Syntax?.Parent : ret;
            if(owner==null) continue;
            foreach(var tag in FindLeadingDocs(owner).SelectMany(c=>c.ChildrenOfKind(DocTagVisibility)))
            {
                var access=tag.FirstToken(TkTagVisibility)?.Text;
                if(access is "internal" or "public")
                    ExportVisibility = ExportVisibility.Merge(access == "internal" ? ModuleVisibility.Internal : ModuleVisibility.Public);
            }
        }
        var library = _workspace?.LibraryOf(path);
        foreach (var group in _typeAccess.GroupBy(t => t.Name))
        {
            var modifiers = group.Select(t => t.Access).ToHashSet();
            if (_workspace != null)
            foreach (var file in _workspace.Files)
            {
                if (file.Model.SyntaxTree == _tree || Workspace.SamePath(file.Path, path)) continue;
                foreach (var decl in file.Model.Builder._typeAccess)
                    if (decl.Name == group.Key && (decl.Access == Access.Public || decl.Access == Access.Internal && library == _workspace.LibraryOf(file.Path)))
                        modifiers.Add(decl.Access);
            }
            if (modifiers.Count < 2) continue;
            var names = string.Join(", ", modifiers.Order().Select(m => m.ToString().ToLowerInvariant()));
            foreach (var decl in group) ReportIssue("inconsistent-type-access-modifier", decl.Range,
                $"Type '{group.Key}' has inconsistent access modifiers: {names}.");
        }
        if (_workspace == null) return;
        foreach (var call in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == RequireCallExpr))
        {
            var arg = call.FirstChild(CallArgList)?.ChildNodes().FirstOrDefault(n => IsExpr(n.SyntaxKind)) ?? call.FirstChild(LiteralExpr);
            if (arg == null || ShadowsRequire(call) || SemanticModel.ReadRequireModule(call) is not { } module) continue;
            var target = _workspace.FindModule(module);
            if (target == null)
            {
                if (!_emmyrc.LoadStandardLibrary || StdLib.BuiltinModule(module, _emmyrc.RuntimeVersion) == null)
                    ReportIssue("unresolved-require", arg.Range, $"Cannot resolve module `{module}`.");
                continue;
            }
            var info = target.Model.Builder;
            if (!info.CanImport(_workspace, path, target.Path))
                ReportIssue("require-module-not-visible", arg.Range, $"Module '{target.ModuleName}' visibility is not public.");
        }
    }
}
