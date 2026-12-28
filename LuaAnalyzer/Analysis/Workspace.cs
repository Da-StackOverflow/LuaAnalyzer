using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public sealed class LuaFile
{
    public required string Path { get; init; }
    public required string Text { get; init; }
    public required SemanticModel Model { get; set; }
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
        Emmyrc emmyrc = null, IEnumerable<string> libraryRoots = null)
    {
        _libraries = (libraryRoots ?? []).Select(NormalizeDir).Where(s => s.Length > 0).OrderByDescending(s => s.Length).ToArray();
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
        var config = emmyrc ?? ProjectConfig.Load(luaScriptsRoot) ?? Emmyrc.Default;
        var baseDir = NormalizeDir(luaScriptsRoot);
        string Resolve(string raw)
        {
            bool unresolved = false;
            var expanded = System.Text.RegularExpressions.Regex.Replace(raw, @"\$?\{(workspaceFolder|env:[^{}]+)\}", match =>
            {
                var key = match.Groups[1].Value;
                if (key == "workspaceFolder") return baseDir;
                var value = Environment.GetEnvironmentVariable(key[4..]);
                if (string.IsNullOrWhiteSpace(value)) unresolved = true;
                return value ?? "";
            });
            return unresolved || string.IsNullOrWhiteSpace(expanded) ? null : NormalizeDir(Path.Combine(baseDir, expanded));
        }
        var roots = new List<string>();
        foreach (var name in config.WorkspaceRoots)
        {
            var dir = Resolve(name);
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
        IEnumerable<Emmyrc.PathEntry> libraries = config.LibraryEntries.Count > 0 ? config.LibraryEntries :
            config.Library.Select(path => new Emmyrc.PathEntry(path, [], []));
        void Register(Emmyrc.PathEntry entry, bool package)
        {
            var path = Resolve(entry.Path);
            if (path == null) return;
            var parent = package ? Path.GetDirectoryName(path) : path;
            if (string.IsNullOrEmpty(parent)) return;
            ws._entries.Add(new(path, NormalizeDir(parent), entry));
        }
        foreach (var lib in libraries) Register(lib, false);
        foreach (var package in config.Packages) Register(package, true);
        ws._entries.Sort((a,b) => b.Directory.Length.CompareTo(a.Directory.Length));
        foreach (var root in roots.Concat(ws._entries.Select(e => e.Directory)).Distinct(StringComparer.OrdinalIgnoreCase))
            ws.AddDirectory(root);

        return ws;
    }

    public LuaFile AddFile(string path, string text, string moduleName = null)
    {
        var full = NormalizePath(path);
        var module = moduleName == null ? InferModuleName(full) : NormalizeModule(moduleName);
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
        return AddFile(full, ReadSource(full));
    }

    internal string ReadSource(string path)
    {
        var name = Config.WorkspaceEncoding?.Trim();
        var encoding = System.Text.Encoding.UTF8;
        if (!string.IsNullOrEmpty(name) && !name.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                encoding = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(name)
                    ?? System.Text.Encoding.GetEncoding(name);
            }
            catch (ArgumentException) { encoding = System.Text.Encoding.UTF8; }
            catch (NotSupportedException) { encoding = System.Text.Encoding.UTF8; }
        }
        return File.ReadAllText(path, encoding);
    }

    public void AddDirectory(string root)
    {
        var dir = NormalizeDir(root);
        if (dir.Length == 0 || !Directory.Exists(dir))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f => Config.Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)))
        {
            var full = NormalizePath(file);
            var entry = EntryFor(full);
            if (entry != null ? !SamePath(dir, entry.Directory) || entry.Excludes(full) : Config.ShouldIgnore(file))
            {
                continue;
            }

            AddFileFromDisk(file);
        }
    }

    public GlobalSymbolTable Symbols { get; private set; } = new();

    private Dictionary<LuaFile, LuaFile[]> _previousImports;
    private static bool HasDeclarations(LuaFile file) => file.Model.Classes.Count > 0 ||
        file.Model.Aliases.Count > 0 || file.Model.Enums.Count > 0;

    internal RequireIndex DynamicImports { get; private set; }
    public void Analyze() => AnalyzeCore(null);

    private static IEnumerable<List<LuaFile>> AnalysisGroups(HashSet<LuaFile> dirty,
        Dictionary<LuaFile, LuaFile[]> dependencies, Dictionary<LuaFile, List<LuaFile>> reverse)
    {
        // Iterative Kosaraju: finish on consumer edges, then collect components
        // on import edges. Long chains never consume the CLR call stack.
        var seen = new HashSet<LuaFile>();
        var finish = new Stack<LuaFile>();
        var walk = new Stack<(LuaFile File, int Next)>();
        var meta = dirty.Where(f => f.Model.SyntaxTree.Root.Descendants()
            .Any(n => n.SyntaxKind == LuaSyntaxKind.DocTagMeta)).ToHashSet();
        foreach (var root in dirty.OrderBy(meta.Contains).ThenByDescending(f => f.Path, StringComparer.Ordinal))
        {
            if (!seen.Add(root)) continue;
            walk.Push((root, 0));
            while (walk.TryPop(out var frame))
            {
                var edges = reverse[frame.File];
                if (frame.Next == edges.Count)
                {
                    finish.Push(frame.File);
                    continue;
                }
                walk.Push((frame.File, frame.Next + 1));
                var next = edges[frame.Next];
                if (dirty.Contains(next) && seen.Add(next)) walk.Push((next, 0));
            }
        }
        var pending = new Stack<LuaFile>();
        while (finish.TryPop(out var root))
        {
            if (!seen.Remove(root)) continue;
            var group = new List<LuaFile>();
            pending.Push(root);
            while (pending.TryPop(out var file))
            {
                group.Add(file);
                foreach (var import in dependencies[file])
                    if (seen.Remove(import)) pending.Push(import);
            }
            if (group.Count > 1) group.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
            yield return group;
        }
    }

    private void AnalyzeCore(string changedPath)
    {
        var globals = new GlobalSymbolTable();
        StdLib.Register(globals, Config.RuntimeVersion);
        foreach (var file in _files)
        {
            globals.AddFrom(file.Model, file.Path);
        }

        Symbols = globals;

        DynamicImports=new RequireIndex(_files);
        var dependencies = _files.ToDictionary(f => f, f => f.Model.SyntaxTree.Root.DescendantsAndSelf()
            .Where(n => n.SyntaxKind is LuaSyntaxKind.RequireCallExpr or LuaSyntaxKind.DocTagModule or LuaSyntaxKind.IndexExpr)
            .Select(n => n.SyntaxKind==LuaSyntaxKind.IndexExpr
                ? DynamicImports.Resolve(this,n,x=>f.Model.ResolveNameAt(x.Start) is {Kind:SymbolKind.Local or SymbolKind.Param})
                : (n.SyntaxKind==LuaSyntaxKind.DocTagModule ? AnnotationModule(n) : SemanticModel.ReadRequireModule(n)) is { } module ? FindModule(module) : null)
            .Where(d => d != null).Distinct().ToArray());
        var reverse = _files.ToDictionary(f => f, _ => new List<LuaFile>());
        foreach (var (file, imports) in dependencies)
        {
            foreach (var imported in imports) reverse[imported].Add(file);
        }

        // Compare resolved file identities, not just names: removal, replacement and
        // a newly preferred root can all redirect an otherwise unchanged import.
        var dirty = new HashSet<LuaFile>();
        if (changedPath == null || _previousImports == null ||
            _previousImports.Keys.Except(dependencies.Keys).Any(HasDeclarations) ||
            dependencies.Keys.Except(_previousImports.Keys).Any(HasDeclarations))
            dirty.UnionWith(_files);
        else
        {
            foreach (var (file, imports) in dependencies)
                if (SamePath(file.Path, changedPath) || !_previousImports.TryGetValue(file, out var prior) ||
                    !prior.SequenceEqual(imports)) dirty.Add(file);
            var affected = new Queue<LuaFile>(dirty);
            while (affected.TryDequeue(out var changed))
                foreach (var consumer in reverse[changed])
                    if (dirty.Add(consumer)) affected.Enqueue(consumer);
            // Global declaration users need not have an explicit import edge.
            if (dirty.Any(HasDeclarations)) dirty.UnionWith(_files);
        }
        foreach (var file in dirty) file.ExportType = LuaType.Unknown;
        foreach (var group in AnalysisGroups(dirty, dependencies, reverse))
        {
            // Consumers outside this component run only after its exports settle.
            // Recursive table expansion must not depend on unrelated workspace files.
            var cyclic = group.Count > 1 || dependencies[group[0]].Contains(group[0]);
            var limit = cyclic ? group.Count + 1 : 1;
            for (var pass = 0; pass < limit; pass++)
            {
                var changed = false;
                foreach (var file in group)
                {
                    file.Model = new SemanticBuilder(file.Model.SyntaxTree, Config).Build(this, Symbols, file.Path);
                    var export = InferExportType(file.Model);
                    if (export is ModuleType module) export = module.ExportType;
                    changed |= !file.ExportType.Equals(export);
                    file.ExportType = export;
                }
                if (!changed) break;
            }
        }
        var allDiagnostics = new List<SemanticDiagnostic>();
        foreach (var file in _files)
        {
            allDiagnostics.AddRange(file.Model.Diagnostics);
        }

        // Each model already applied its file overrides and scoped suppressions.
        Diagnostics = allDiagnostics.ToArray();
        _previousImports = dependencies;
    }

    public void AnalyzeFile(string path) => AnalyzeCore(NormalizePath(path));

    public LuaFile FindModule(string modulePath) => FindModule(modulePath,true);

    internal LuaFile FindModule(string modulePath,bool allowPathFallback)
    {
        if (string.IsNullOrEmpty(modulePath)) return null;
        var key = NormalizeModule(modulePath);
        if (key.Length == 0) return null;

        foreach (var candidate in ExpandModuleCandidates(key).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (_byModule.TryGetValue(candidate, out var file))
            {
                return file;
            }

            if (allowPathFallback && SelectModule(candidate,
                _files.Where(existing => MatchesPathPattern(existing.Path, candidate))) is { } match)
                return match;
        }

        return null;
    }

    public LuaFile FindFile(string path)
    {
        var full = NormalizePath(path);
        return _byPath.GetValueOrDefault(full);
    }

    private readonly string[] _libraries;
    private sealed record Entry(string Directory, string LibraryRoot, Emmyrc.PathEntry Rules)
    {
        public bool Excludes(string full)
        {
            var relative = full[(Directory.Length+1)..];
            var scoped = "/" + relative;
            return Rules.IgnoreDir.Any(d => scoped.Contains("/" + d.Replace('\\','/').Trim('/') + "/", StringComparison.OrdinalIgnoreCase)) ||
                Rules.IgnoreGlobs.Any(g => Emmyrc.GlobMatch(relative, g.Replace('\\','/')) || Emmyrc.GlobMatch(scoped, g.Replace('\\','/')));
        }
    }
    private readonly List<Entry> _entries = [];
    private Entry EntryFor(string full) => _entries.FirstOrDefault(e => full.StartsWith(e.Directory + "/", StringComparison.OrdinalIgnoreCase));
    internal string LibraryOf(string path)
    {
        if (path == null) return null;
        var full = NormalizePath(path);
        return EntryFor(full)?.LibraryRoot ?? _libraries.FirstOrDefault(root => full.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase));
    }
    internal static bool SamePath(string a, string b) => a != null && b != null &&
        string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);

    public string InferModuleName(string path)
    {
        var full = NormalizePath(path);
        var library = LibraryOf(full);
        foreach (var root in library == null ? Roots : new[] { library })
        {
            if (full.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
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

    internal static string AnnotationModule(SyntaxNode node) =>
        node.FirstToken(LuaTokenKind.TkString) is { } token ? SemanticModel.UnquoteLuaString(token.Text) : null;

    private void RefreshModule(string key)
    {
        if (key.Length == 0) return;
        var candidates = _files.Where(f => key.Equals(f.ModuleName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (candidates.Length == 0) { _byModule.Remove(key); return; }
        _byModule[key] = SelectModule(key, candidates);
    }

    private LuaFile SelectModule(string key, IEnumerable<LuaFile> candidates)
    {
        int Rank(string path, IEnumerable<string> suffixes, bool root)
        {
            int rank = 0;
            foreach (var item in suffixes)
            {
                if (root ? path.StartsWith(item + "/", StringComparison.OrdinalIgnoreCase)
                    : path.EndsWith("/" + item.Replace('\\', '/').Replace("?", key.Replace('.', '/')), StringComparison.OrdinalIgnoreCase)) return rank;
                rank++;
            }
            return rank;
        }
        return candidates.OrderBy(f => Rank(f.Path, Roots, true))
            .ThenBy(f => Rank(f.Path, Patterns, false)).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
    }

    // Remove the in-memory entry only. AnalyzeFile refreshes dependent models after a batch of edits.
    public bool RemoveFile(string path)
    {
        if (!_byPath.Remove(NormalizePath(path), out var file)) return false;
        _files.Remove(file);
        RefreshModule(file.ModuleName);
        return true;
    }

    private void Upsert(LuaFile file)
    {
        RemoveFile(file.Path);
        _files.Add(file);
        _byPath[file.Path] = file;
        if (file.ModuleName.Length > 0 && !_byModule.TryAdd(file.ModuleName, file)) RefreshModule(file.ModuleName);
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
            if (EntryFor(normalized) is { } entry)
            {
                var relative = normalized[(entry.LibraryRoot.Length + 1)..];
                if (relative.Equals(expected, StringComparison.OrdinalIgnoreCase)) return true;
                continue;
            }
            if (normalized.EndsWith("/" + expected, StringComparison.OrdinalIgnoreCase)
                || normalized.Equals(expected, StringComparison.OrdinalIgnoreCase))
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
        var exports = new List<LuaType>();
        foreach (var node in model.SyntaxTree.Root.DescendantsAndSelf())
        {
            if (node.SyntaxKind != LuaSyntaxKind.ReturnStat)
            {
                continue;
            }

            if (!IsChunkLevelReturn(node) || model.Builder.ReachableModuleReturns?.Contains(node.Start) == false)
            {
                continue;
            }

            var exprs = node.ChildNodes().Where(n => SemanticModel.IsExpression(n.SyntaxKind)).ToList();
            if (exprs.Count == 0)
            {
                exports.Add(LuaType.Nil);
                continue;
            }

            var result = AnnotateExport(model, exprs[0]);
            exports.Add(result is ModuleType module ? module.ExportType : result);
        }

        return exports.Count == 0 ? LuaType.Nil : LuaType.UnionOf(exports.ToArray());
    }

    private static LuaType AnnotateExport(SemanticModel model, SyntaxNode expr)
    {
        var inferred = model.InferExpression(expr);
        if (expr.SyntaxKind is LuaSyntaxKind.TableObjectExpr or LuaSyntaxKind.TableEmptyExpr)
        {
            var fields = new List<ObjectField>();
            foreach (var field in expr.ChildrenOfKind(LuaSyntaxKind.TableFieldAssign))
            {
                var token = SemanticBuilder.KeyToken(field);
                if (token == null) return LuaType.Table;
                if (token.TokenKind == LuaTokenKind.TkInt) continue;
                var value = field.ChildNodes().LastOrDefault(n => SemanticModel.IsExpression(n.SyntaxKind));
                if (value != null) fields.Add(new ObjectField(SemanticBuilder.MemberToken(token).Name, AnnotateExport(model, value))
                { Definition = token });
            }
            return new ObjectType(fields);
        }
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

                if (model.Builder.LocalExport(expr,expr.Start) is { } export) return export;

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

}
