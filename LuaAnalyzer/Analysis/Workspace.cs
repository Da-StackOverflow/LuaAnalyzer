using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public sealed class LuaFile
{
    public required string Path { get; init; }
    public required string Text { get; init; }
    public required SemanticModel Model { get; init; }
    public string ModuleName { get; init; } = "";
    public LuaType ExportType { get; set; } = LuaType.Unknown;
}

public sealed class Workspace
{
    public IReadOnlyList<string> Roots { get; }
    public IReadOnlyList<string> Patterns { get; }
    public ParserConfig ParserConfig { get; }
    public Emmyrc Config { get; }
    public IReadOnlyList<LuaFile> Files => _files;
    public IReadOnlyList<SemanticDiagnostic> Diagnostics { get; private set; } = [];

    private readonly List<LuaFile> _files = [];
    private readonly Dictionary<string, LuaFile> _byPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, LuaFile> _byModule = new(StringComparer.OrdinalIgnoreCase);

    public Workspace(
        IEnumerable<string> roots = null,
        IEnumerable<string> patterns = null,
        ParserConfig parserConfig = null,
        Emmyrc emmyrc = null)
    {
        Config = emmyrc ?? Emmyrc.Default;
        Roots = (roots ?? []).Select(NormalizeDir).Where(d => d.Length > 0).ToArray();
        Patterns = (patterns ?? Config.RequirePattern).ToArray();
        ParserConfig = parserConfig ?? Config.CreateParserConfig();
    }

    public static Workspace FromDirectory(string root, ParserConfig config = null, Emmyrc emmyrc = null) =>
        new([root], parserConfig: config, emmyrc: emmyrc);

    /// <summary>
    /// Open a LuaScripts-style tree using built-in .emmyrc defaults:
    /// workspaceRoots, library, ignore lists, Lua 5.3, moduleMap.
    /// </summary>
    public static Workspace OpenProject(string luaScriptsRoot, Emmyrc emmyrc = null)
    {
        var config = emmyrc ?? Emmyrc.Default;
        var baseDir = NormalizeDir(luaScriptsRoot);
        var roots = new List<string>();
        foreach (var name in config.WorkspaceRoots)
        {
            var dir = Path.Combine(baseDir, name);
            if (Directory.Exists(dir))
            {
                roots.Add(dir);
            }
        }

        if (roots.Count == 0)
        {
            roots.Add(baseDir);
        }

        var ws = new Workspace(roots, config.RequirePattern, config.CreateParserConfig(), config);
        foreach (var root in roots)
        {
            ws.AddDirectory(root);
        }

        foreach (var lib in config.Library)
        {
            var libPath = Path.GetFullPath(Path.Combine(baseDir, lib));
            if (Directory.Exists(libPath))
            {
                ws.AddDirectory(libPath);
            }
        }

        return ws;
    }

    public LuaFile AddFile(string path, string text, string moduleName = null)
    {
        var full = NormalizePath(path);
        var module = moduleName ?? InferModuleName(full);
        var model = SemanticModel.Analyze(text, ParserConfig, Config);
        var file = new LuaFile
        {
            Path = full,
            Text = text,
            Model = model,
            ModuleName = module,
        };
        file.ExportType = InferExportType(model);
        Upsert(file);
        return file;
    }

    public LuaFile AddFileFromDisk(string path)
    {
        var full = NormalizePath(path);
        return AddFile(full, File.ReadAllText(full));
    }

    public void AddDirectory(string root)
    {
        var dir = NormalizeDir(root);
        if (dir.Length == 0 || !Directory.Exists(dir))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(dir, "*.lua", SearchOption.AllDirectories))
        {
            if (Config.ShouldIgnore(file))
            {
                continue;
            }

            AddFileFromDisk(file);
        }
    }

    public GlobalSymbolTable Symbols { get; private set; } = new();

    public void Analyze()
    {
        var globals = new GlobalSymbolTable();
        StdLib.Register(globals);
        foreach (var file in _files)
        {
            globals.AddFrom(file.Model, file.Path);
        }

        Symbols = globals;

        foreach (var file in _files)
        {
            file.ExportType = InferExportType(file.Model);
        }

        var allDiagnostics = new List<SemanticDiagnostic>();
        foreach (var file in _files)
        {
            file.Model.AttachWorkspace(this, Symbols);
            file.ExportType = InferExportType(file.Model);
            allDiagnostics.AddRange(file.Model.Diagnostics);
            allDiagnostics.AddRange(CollectUnresolvedRequires(file));
        }

        Diagnostics = allDiagnostics.Where(d => Config.IsDiagnosticEnabled(d.Code)).ToArray();
    }

    public void AnalyzeFile(string path)
    {
        var full = NormalizePath(path);
        var file = FindFile(full);
        if (file is null)
        {
            Analyze();
            return;
        }

        StdLib.Register(Symbols);
        Symbols.AddFrom(file.Model, file.Path);
        file.Model.AttachWorkspace(this, Symbols);
        file.ExportType = InferExportType(file.Model);
        var extras = CollectUnresolvedRequires(file).Where(d => Config.IsDiagnosticEnabled(d.Code));
        Diagnostics = file.Model.Diagnostics.Concat(extras).Where(d => Config.IsDiagnosticEnabled(d.Code)).ToArray();
    }

    public LuaFile FindModule(string modulePath)
    {
        var key = NormalizeModule(modulePath);
        if (_byModule.TryGetValue(key, out var file))
        {
            return file;
        }

        foreach (var candidate in ExpandModuleCandidates(key))
        {
            if (_byModule.TryGetValue(candidate, out file))
            {
                return file;
            }

            foreach (var existing in _files)
            {
                if (existing.ModuleName.Equals(candidate, StringComparison.OrdinalIgnoreCase))
                {
                    return existing;
                }

                if (MatchesPathPattern(existing.Path, candidate))
                {
                    return existing;
                }
            }
        }

        return null;
    }

    public LuaFile FindFile(string path)
    {
        var full = NormalizePath(path);
        return _byPath.GetValueOrDefault(full);
    }

    public string InferModuleName(string path)
    {
        var full = NormalizePath(path);
        foreach (var root in Roots)
        {
            if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                var relative = full[root.Length..].TrimStart('/', '\\').Replace('\\', '/');
                var rootName = Path.GetFileName(root.TrimEnd('/', '\\'));
                var mapped = Config.ApplyModuleMap(rootName + "/" + relative);
                if (mapped == rootName + "/" + relative)
                {
                    mapped = Config.ApplyModuleMap(relative);
                }

                return PathToModule(mapped);
            }
        }

        return PathToModule(Path.GetFileName(full));
    }

    private void Upsert(LuaFile file)
    {
        if (_byPath.TryGetValue(file.Path, out var old))
        {
            _files.Remove(old);
        }

        _files.Add(file);
        _byPath[file.Path] = file;
        if (file.ModuleName.Length > 0)
        {
            _byModule[file.ModuleName] = file;
        }
    }

    private IEnumerable<string> ExpandModuleCandidates(string modulePath)
    {
        yield return modulePath;
        foreach (var pattern in Patterns)
        {
            var replaced = pattern.Replace("?", modulePath.Replace('.', '/'));
            yield return PathToModule(replaced);
        }
    }

    private bool MatchesPathPattern(string filePath, string modulePath)
    {
        foreach (var pattern in Patterns)
        {
            var expected = pattern.Replace("?", modulePath.Replace('.', '/'));
            expected = expected.Replace('\\', '/');
            var normalized = filePath.Replace('\\', '/');
            if (normalized.EndsWith("/" + expected, StringComparison.OrdinalIgnoreCase)
                || normalized.EndsWith(expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string PathToModule(string relative)
    {
        var value = relative.Replace('\\', '/');
        foreach (var suffix in new[] { "/init.lua", ".lua" })
        {
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                value = value[..^suffix.Length];
            }
        }

        return NormalizeModule(value.Replace('/', '.'));
    }

    private static string NormalizeModule(string module) =>
        module.Replace('\\', '/').Replace('/', '.').Trim('.');

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        var normalized = path.Replace('\\', '/');
        if (normalized.StartsWith("/proj/", StringComparison.Ordinal) || normalized == "/proj")
        {
            return normalized;
        }

        try
        {
            return Path.GetFullPath(path).Replace('\\', '/');
        }
        catch (Exception)
        {
            return normalized;
        }
    }

    private static string NormalizeDir(string path)
    {
        var full = NormalizePath(path);
        return full.TrimEnd('/');
    }

    public static LuaType InferExportType(SemanticModel model)
    {
        LuaType lastReturn = null;
        foreach (var node in model.SyntaxTree.Root.DescendantsAndSelf())
        {
            if (node.SyntaxKind != LuaSyntaxKind.ReturnStat)
            {
                continue;
            }

            if (!IsChunkLevelReturn(node))
            {
                continue;
            }

            var exprs = node.ChildNodes().Where(n => SemanticModel.IsExpression(n.SyntaxKind)).ToList();
            if (exprs.Count == 0)
            {
                lastReturn = LuaType.Nil;
                continue;
            }

            lastReturn = AnnotateExport(model, exprs[0]);
        }

        return lastReturn ?? LuaType.Nil;
    }

    private static LuaType AnnotateExport(SemanticModel model, SyntaxNode expr)
    {
        var inferred = model.InferExpression(expr);
        if (expr.SyntaxKind == LuaSyntaxKind.NameExpr)
        {
            var name = expr.NameText();
            if (name is not null)
            {
                var cls = model.FindClass(name);
                if (cls is not null)
                {
                    return LuaType.Named(cls.Name);
                }

                foreach (var c in model.Classes)
                {
                    return LuaType.Named(c.Name);
                }

                var tagged = model.FindSymbol(name);
                if (tagged?.Type is NamedType nt)
                {
                    return nt;
                }
            }
        }

        return inferred;
    }

    private static bool IsChunkLevelReturn(SyntaxNode node)
    {
        for (var p = node.Parent; p is not null; p = p.Parent)
        {
            if (p.SyntaxKind is LuaSyntaxKind.ClosureExpr or LuaSyntaxKind.FuncStat
                or LuaSyntaxKind.LocalFuncStat)
            {
                return false;
            }

            if (p.SyntaxKind == LuaSyntaxKind.Chunk)
            {
                return true;
            }
        }

        return true;
    }

    private IEnumerable<SemanticDiagnostic> CollectUnresolvedRequires(LuaFile file)
    {
        foreach (var call in file.Model.SyntaxTree.Root.DescendantsAndSelf()
                     .Where(n => n.SyntaxKind == LuaSyntaxKind.RequireCallExpr))
        {
            var module = SemanticModel.ReadRequireModule(call);
            if (module is null)
            {
                continue;
            }

            if (FindModule(module) is null)
            {
                yield return new()
                {
                    Code = "unresolved-require",
                    Message = $"cannot resolve module '{module}'",
                    Range = call.Range,
                };
            }
        }
    }
}
