using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public sealed class LuaFile
{
	public required string Path   { get; init; }
	public          int    FileId { get; internal set; }

	public FileIdentity Identity
	{
		get => new(checked((uint)FileId));
	}

	public string FileName
	{
		get => System.IO.Path.GetFileName(Path);
	}

	public Uri Uri
	{
		get => FileUriCodec.FromPath(Path);
	}

	public string Slice(SourceRange range)
	{
		return Text.Substring(range.Start, range.Length);
	}

	public ((int Line, int Col) Start, (int Line, int Col) End) DocumentRange
	{
		get => ((0, 0), (Lines.LineCount, 0));
	}

	public ((int Line, int Col) Start, (int Line, int Col) End)? ToPositions(SourceRange range)
	{
		return Lines.GetLineCol(range.Start, Text) is { } a && Lines.GetLineCol(range.End, Text) is { } b ? (a, b) : null;
	}

	public SourceRange FromPositions((int Line, int Col) start, (int Line, int Col) end)
	{
		int a = Lines.GetOffset(start.Line, start.Col, Text), b = Lines.GetOffset(end.Line, end.Col, Text);
		if (b < a)
		{
			throw new ArgumentException("Range end precedes start.", nameof(end));
		}

		return new(a, b - a);
	}

	private LineIndex _lines;

	public LineIndex Lines
	{
		get => _lines ??= LineIndex.Parse(Text);
	}

	public required string           Text             { get; init; }
	public required SemanticModel    Model            { get; set; }
	public          string           ModuleName       { get; init; } = "";
	public          LuaType          ExportType       { get; set; }  = LuaType.Unknown;
	public bool HasDetails { get; internal set; } = true;
	internal        bool             CompactData      { get; init; }
	internal        ModuleVisibility SourceVisibility { get; set; }

	public ModuleVisibility Visibility
	{
		get => Model.Builder.ExportVisibility.Merge(SourceVisibility);
	}

	public string ModuleLeaf
	{
		get => ModuleName[(ModuleName.LastIndexOf('.') + 1)..];
	}
}

public sealed class Workspace
{
	public IReadOnlyList<string> Roots        { get; }
	public IReadOnlyList<string> Patterns     { get; }
	public ParserConfig          ParserConfig { get; }
	public AnalyzerConfig                Config       { get; }

	public IReadOnlyList<LuaFile> Files
	{
		get => _files;
	}

	public IReadOnlyList<SemanticDiagnostic> Diagnostics { get; private set; } = [];

	private readonly List<LuaFile>           _files     = [];
	private readonly Dictionary<string, int> _fileIds   = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<int, string> _filePaths = [];
	private          int                     _nextId;

	public int GetOrCreateFileId(string path)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(path);
		var full = NormalizePath(path);
		if (_fileIds.TryGetValue(full, out var id))
		{
			return id;
		}

		id = checked(_nextId++);
		_fileIds.Add(full, id);
		_filePaths.Add(id, full);
		return id;
	}

	public int? FindFileId(string path)
	{
		return _fileIds.TryGetValue(NormalizePath(path), out var id) ? id : null;
	}

	public string GetFilePath(int id)
	{
		return _filePaths.GetValueOrDefault(id);
	}

	public LuaFile FileById(int id)
	{
		return GetFilePath(id) is { } path ? FindFile(path) : null;
	}

	public int SetFileContent(Uri uri, string content)
	{
		if (uri is not { IsAbsoluteUri: true, IsFile: true, })
		{
			throw new ArgumentException("Expected an absolute file URI.", nameof(uri));
		}

		var path = NormalizePath(FileUriCodec.ToPath(uri) ?? throw new ArgumentException("Invalid file URI encoding.", nameof(uri)));
		var id   = GetOrCreateFileId(path);
		if (content == null)
		{
			ClearContent(path);
		}
		else
		{
			AddFile(path, content, FindFile(path)?.ModuleName);
		}

		return id;
	}

	private readonly System.Text.RegularExpressions.Regex[]                              _extractPatterns;
	private readonly Dictionary<string, HashSet<LuaFile>>                                _candidates = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, HashSet<LuaFile>>                                _suffixes   = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, HashSet<LuaFile>>                                _pathLeaves = new(StringComparer.OrdinalIgnoreCase);
	private readonly System.Collections.Concurrent.ConcurrentDictionary<string, LuaFile> _lookups    = new(StringComparer.Ordinal);
	private readonly HashSet<string>                                                     _extensions;

	internal IEnumerable<string> WatchRoots
	{
		get => Roots.Concat(_libraries).Concat(_entries.Select(e => e.Directory)).Distinct(StringComparer.OrdinalIgnoreCase);
	}

	private readonly string[]                          _extractionRoots;
	private          bool                              _indexChanged = true;
	private readonly Dictionary<LuaFile, SyntaxNode[]> _importSites  = [];
	private readonly Dictionary<string, LuaFile>       _byPath       = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, LuaFile>       _byModule     = new(StringComparer.OrdinalIgnoreCase);

	public Workspace
	(
		IEnumerable<string> roots        = null,
		IEnumerable<string> patterns     = null,
		ParserConfig        parserConfig = null,
		AnalyzerConfig              analyzerConfig       = null,
		IEnumerable<string> libraryRoots = null
	)
	{
		_libraries = (libraryRoots ?? []).Select(NormalizeDir).Where(s => s.Length > 0).OrderByDescending(s => s.Length).ToArray();
		Config     = analyzerConfig ?? AnalyzerConfig.Default;
		Roots      = (roots ?? []).Select(NormalizeDir).Where(d => d.Length > 0).ToArray();
		var extensions = Config.Extensions.Select(e => e.TrimStart('*', '.')).Append("lua")
							   .Where(e => e.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		_extensions      = extensions.Select(e => "." + e).ToHashSet(StringComparer.OrdinalIgnoreCase);
		_extractionRoots = Roots.OrderByDescending(r => r.Length).ToArray();
		var configured = (patterns ?? Config.RequirePattern).Select(p => p.Replace('\\', '/'))
															.Where(p => p.Contains('?')).ToArray();
		Patterns = configured.Concat(extensions.Select(e => "?." + e))
							 .Concat(extensions.Where(e => configured.Length == 0 || configured.Contains("?/init.lua"))
											   .Select(e => "?/init." + e)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		_extractPatterns = Patterns.OrderByDescending(p => p.Length).Select(p => new System.Text.RegularExpressions.Regex(
			"^" + System.Text.RegularExpressions.Regex.Escape(p).Replace(@"\?", "(.*)") + "$",
			System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase |
			System.Text.RegularExpressions.RegexOptions.NonBacktracking)).ToArray();
		ParserConfig = parserConfig ?? Config.CreateParserConfig();
	}

	public static Workspace FromDirectory(string root, ParserConfig config = null, AnalyzerConfig analyzerConfig = null)
	{
		return new([root,], parserConfig: config, analyzerConfig: analyzerConfig);
	}

	/// <summary>
	/// Open a LuaScripts-style tree using built-in .emmyrc defaults:
	/// workspaceRoots, library, ignore lists, Lua 5.3, moduleMap.
	/// </summary>
	public static Workspace OpenProject(string luaScriptsRoot, AnalyzerConfig analyzerConfig = null)
	{
		return OpenProject(luaScriptsRoot, analyzerConfig, null);
	}

	internal static Workspace OpenProject(string luaScriptsRoot, AnalyzerConfig analyzerConfig, string configDirectory)
	{
		var config  = analyzerConfig ?? ProjectConfig.Load(luaScriptsRoot) ?? AnalyzerConfig.Default;
		var baseDir = NormalizeDir(configDirectory ?? luaScriptsRoot);

		string Resolve(string raw)
		{
			var unresolved = false;
			var expanded = System.Text.RegularExpressions.Regex.Replace(raw, @"\$?\{(workspaceFolder|env:[^{}]+)\}", match =>
			{
				var key = match.Groups[1].Value;
				if (key == "workspaceFolder")
				{
					return baseDir;
				}

				var value = Environment.GetEnvironmentVariable(key[4..]);
				if (string.IsNullOrWhiteSpace(value))
				{
					unresolved = true;
				}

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
			roots.Add(NormalizeDir(luaScriptsRoot));
		}

		var ws        = new Workspace(roots, config.RequirePattern, config.CreateParserConfig(), config);
		var libraries = config.LibraryEntries.Count > 0 ? config.LibraryEntries : config.Library.Select(path => new AnalyzerConfig.PathEntry(path, [], []));

		void Register(AnalyzerConfig.PathEntry entry, bool package)
		{
			var path = Resolve(entry.Path);
			if (path == null)
			{
				return;
			}

			var parent = package ? Path.GetDirectoryName(path) : path;
			if (string.IsNullOrEmpty(parent))
			{
				return;
			}

			ws._entries.Add(new(path, NormalizeDir(parent), entry));
		}

		foreach (var lib in libraries)
		{
			Register(lib, false);
		}

		foreach (var package in config.Packages)
		{
			Register(package, true);
		}

		ws._entries.Sort((a, b) => b.Directory.Length.CompareTo(a.Directory.Length));
		foreach (var root in roots.Concat(ws._entries.Select(e => e.Directory)).Distinct(StringComparer.OrdinalIgnoreCase))

		{
			ws.AddDirectory(root);
		}

		return ws;
	}

	public LuaFile AddFile(string path, string text, string moduleName = null)
	{
		var full   = NormalizePath(path);
		var module = moduleName == null ? InferModuleName(full) : NormalizeModule(moduleName);
		if (LargeEditorWorkspace && FindFile(full) is { } existing && existing.Text == text && existing.ModuleName == module)
		{
			return existing;
		}

		var model = LargeEditorWorkspace ? IndexDeclarations(text) : SemanticModel.Analyze(text, ParserConfig, Config);
		var file = new LuaFile
		{
			Path       = full,
			Text       = text,
			Model      = model,
			HasDetails = !LargeEditorWorkspace,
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
		var name     = Config.WorkspaceEncoding?.Trim();
		var encoding = System.Text.Encoding.UTF8;
		if (!string.IsNullOrEmpty(name) && !name.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
		{
			try
			{
				encoding = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(name)
					?? System.Text.Encoding.GetEncoding(name);
			}
			catch (ArgumentException)
			{
				encoding = System.Text.Encoding.UTF8;
			}
			catch (NotSupportedException)
			{
				encoding = System.Text.Encoding.UTF8;
			}
		}

		return File.ReadAllText(path, encoding);
	}

	internal                Action<int, string>        LoadProgress { get; set; }
	private                 Dictionary<string, string> _editorSources;
	private static readonly ParallelOptions            EditorWorkers = new() { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 2, 1, 12), };

	public void IndexEditorFolders(IEnumerable<string> folders)
	{
		_editorSources = new(StringComparer.OrdinalIgnoreCase);
		var dirs = folders.ToArray();
		for (var i = 0; i < dirs.Length; i++)
		{
			LoadProgress?.Invoke(1 + 9 * i / dirs.Length, $"扫描目录 {i + 1}/{dirs.Length} · {Path.GetFileName(dirs[i])}");
			AddDirectory(dirs[i], true);
		}

		LoadProgress?.Invoke(10, $"发现 {_editorSources.Count} 个文件");
		var sources = _editorSources;
		_editorSources       = null;
		LargeEditorWorkspace = true;
		var paths        = sources.Keys.ToArray();
		var results      = new LuaFile[paths.Length];
		var done         = 0;
		var progressGate = new object();
		Parallel.For(0, paths.Length, EditorWorkers, i =>
		{
			var    path = paths[i];
			string text;
			try
			{
				text = ReadSource(path);
			}
			catch (IOException e)
			{
				throw new IOException(path, e);
			}

			var compact = text.Length >= 32768 ? DataIndex(text) : null;
			var model = IndexDeclarations(compact ?? text);
			results[i] = new() { Path = path, Text = text, CompactData = compact != null, HasDetails = false, ModuleName = InferModuleName(path), Model = model, ExportType = InferExportType(model), };
			lock (progressGate)
			{
				done++;
				LoadProgress?.Invoke(10 + 36 * done / paths.Length, $"并行解析 {done}/{paths.Length}");
			}
		});
		// File IDs and duplicate module precedence must not depend on worker timing.
		foreach (var file in results)
		{
			Upsert(file);
		}
	}

	// Keep the first row's shape and all top-level keys at original UTF-16 offsets.
	// Never compact a module with executable expressions or documentation.
	private string DataIndex(string text)
	{
		if (text.Contains("---@", StringComparison.Ordinal))
		{
			return null;
		}

		var errors = new List<LuaParseError>();
		var tokens = new LuaLexer(text, ParserConfig.LexerConfig, errors).Tokenize();
		if (errors.Count != 0)
		{
			return null;
		}

		tokens.RemoveAll(t => t.Kind is LuaTokenKind.TkWhitespace or LuaTokenKind.TkEndOfLine or LuaTokenKind.TkShortComment or LuaTokenKind.TkLongComment);
		if (tokens.Count < 10 || tokens[0].Kind != LuaTokenKind.TkLocal || tokens[1].Kind != LuaTokenKind.TkName || tokens[2].Kind != LuaTokenKind.TkAssign || tokens[3].Kind != LuaTokenKind.TkLeftBrace || tokens[^3].Kind != LuaTokenKind.TkRightBrace || tokens[^2].Kind != LuaTokenKind.TkReturn || tokens[^1].Kind != LuaTokenKind.TkName || text[tokens[1].Range.Start..tokens[1].Range.End] != text[tokens[^1].Range.Start..tokens[^1].Range.End])
		{
			return null;
		}

		var data  = text.ToCharArray();
		int depth = 1, start = 0, rows = 0;
		for (var i = 4; i < tokens.Count - 3; i++)
		{
			var t = tokens[i];
			switch (t.Kind)
			{
				case LuaTokenKind.TkLeftBrace:
					if (++depth == 2)
					{
						start = t.Range.End;
					}

					break;
				case LuaTokenKind.TkRightBrace:
					if (--depth < 1)
					{
						return null;
					}

					if (depth == 1 && ++rows > 1)

					{
						for (var j = start; j < t.Range.Start; j++)
						{
							if (data[j] is not ('\r' or '\n'))
							{
								data[j] = ' ';
							}
						}
					}

					break;
				case LuaTokenKind.TkName:
					if (tokens[i + 1].Kind != LuaTokenKind.TkAssign)
					{
						return null;
					}

					break;
				case LuaTokenKind.TkLeftBracket or LuaTokenKind.TkRightBracket or LuaTokenKind.TkAssign or LuaTokenKind.TkComma or LuaTokenKind.TkInt or LuaTokenKind.TkFloat or LuaTokenKind.TkString or LuaTokenKind.TkLongString or LuaTokenKind.TkMinus or LuaTokenKind.TkNil or LuaTokenKind.TkTrue or LuaTokenKind.TkFalse: break;
				default:                                                                                                                                                                                                                                                                                                          return null;
			}
		}

		return depth == 1 && rows > 1 ? new string(data) : null;
	}

	public void AddDirectory(string root)
	{
		AddDirectory(root, false);
	}

	internal void AddDirectory(string root, bool editorScan)
	{
		var dir = NormalizeDir(root);
		if (dir.Length == 0 || !Directory.Exists(dir))
		{
			return;
		}

		var options = new EnumerationOptions
		{
			RecurseSubdirectories = true, IgnoreInaccessible = true,
			AttributesToSkip      = FileAttributes.ReparsePoint,
		};
		foreach (var file in Directory.EnumerateFiles(dir, "*", options)
									  .Where(f => _extensions.Contains(Path.GetExtension(f)) && !Path.GetFileName(f).Equals(".emmyrc.lua", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase))
		{
			var full = NormalizePath(file);
			if (editorScan && Roots.Any(other => other.Length > dir.Length && full.StartsWith(other + "/", StringComparison.OrdinalIgnoreCase)))
			{
				continue;
			}

			var entry    = EntryFor(full);
			// Explicit scan roots override exclusions on ancestors, not exclusions inside the root.
			var relative = Path.GetRelativePath(dir, full).Replace('\\', '/');
			if ((entry != null && (!SamePath(dir, entry.Directory) || entry.Excludes(full))) ||
				Config.ShouldIgnore("/" + relative) || Config.IgnoreGlobs.Any(g => AnalyzerConfig.GlobMatch(full.Replace('\\', '/'), g) || AnalyzerConfig.GlobMatch(relative, g)) ||
				Config.IgnoreDir.Any(d => Path.IsPathFullyQualified(d) && Path.GetRelativePath(dir, d) is var sub && sub != "." && !sub.StartsWith("..", StringComparison.Ordinal) &&
					full.Replace('\\', '/').StartsWith(d.Replace('\\', '/').TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase)))
			{
				continue;
			}

			if (editorScan)
			{
				_editorSources[full] = null;
				continue;
			}

			AddFileFromDisk(file);
		}
	}

	public GlobalSymbolTable Symbols { get; private set; } = new();

	private Dictionary<LuaFile, LuaFile[]> _previousImports;

	private static bool HasDeclarations(LuaFile file)
	{
		return file.Model.Classes.Count > 0 ||
			file.Model.Aliases.Count > 0 || file.Model.Enums.Count > 0 ||
			file.Model.RootScope.Symbols.Any(s => s.Kind == SymbolKind.Global) || file.Model.Builder.GlobalMethods().Any();
	}

	internal RequireIndex DynamicImports { get; private set; }

	public IReadOnlyList<SemanticDiagnostic> DiagnoseFile(int fileId, CancellationToken cancellationToken = default)
	{
		if (!Config.DiagnosticsEnabled || cancellationToken.IsCancellationRequested || FileById(fileId) is not { } file || LibraryOf(file.Path) != null)
		{
			return null;
		}

		return file.Model?.Diagnostics;
	}

	public int ReindexCount { get; private set; }

	public IReadOnlyList<Uri> ReloadWorkspaceFiles
	(
		IEnumerable<(string Path, string Text)> files,
		IEnumerable<(Uri Uri, string Text)>     openFiles
	)
	{
		var pending = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (var (path, text) in files)
		{
			ArgumentException.ThrowIfNullOrWhiteSpace(path);
			pending[NormalizePath(path)] = text;
		}

		foreach (var (uri, text) in openFiles)
		{
			if (uri is not { IsAbsoluteUri: true, IsFile: true, } || text == null)
			{
				throw new ArgumentException("Invalid open document.");
			}

			pending[NormalizePath(FileUriCodec.ToPath(uri) ?? throw new ArgumentException("Invalid file URI."))] = text;
		}

		var reindex = _files.Count != 0;
		var stale   = _files.Where(f => !pending.ContainsKey(f.Path)).ToArray();
		var removed = stale.Select(f => f.Uri).ToArray();
		foreach (var file in stale)
		{
			RemoveFile(file.Path);
		}

		foreach (var (path, text) in pending)
		{
			if (text == null)
			{
				ClearContent(path);
			}
			else if (FindFile(path)?.Text != text)
			{
				AddFile(path, text, FindFile(path)?.ModuleName);
			}
		}

		if (reindex)
		{
			Analyze();
			ReindexCount++;
		}
		else
		{
			AnalyzeFiles(pending.Keys);
		}

		return removed;
	}

	public void Analyze()
	{
		AnalyzeCore(null);
	}

	private Dictionary<LuaFile, List<LuaFile>> _dependents = new();
	public  IReadOnlyList<string>              LastAnalysisOrder { get; private set; } = Array.Empty<string>();

	private static HashSet<LuaFile> ReachConsumers(IEnumerable<LuaFile> seeds, Dictionary<LuaFile, List<LuaFile>> reverse)
	{
		var result  = new HashSet<LuaFile>();
		var pending = new Queue<LuaFile>(seeds.Distinct());
		while (pending.TryDequeue(out var source))

		{
			if (reverse.TryGetValue(source, out var consumers))

			{
				foreach (var file in consumers)

				{
					if (result.Add(file))
					{
						pending.Enqueue(file);
					}
				}
			}
		}

		return result;
	}

	// Like collect_file_dependents, include a seed only when a cycle leads back to it.
	public IReadOnlyList<LuaFile> CollectDependents(IEnumerable<string> paths)
	{
		if (_indexChanged)
		{
			throw new InvalidOperationException("Analyze pending workspace edits before querying dependencies.");
		}

		if (_dependents == null)
		{
			var reverse = _files.ToDictionary(f => f, _ => new List<LuaFile>());
			foreach (var file in _files)
			{
				foreach (var dep in ResolveImportSites(file).OfType<LuaFile>().Distinct())
				{
					reverse[dep].Add(file);
				}
			}

			_dependents = reverse;
		}

		var matches = ReachConsumers(paths.Select(FindFile).OfType<LuaFile>(), _dependents);
		return _files.Where(matches.Contains).ToArray();
	}

	private IEnumerable<List<LuaFile>> AnalysisGroups
	(
		HashSet<LuaFile>                   dirty,
		Dictionary<LuaFile, LuaFile[]>     dependencies,
		Dictionary<LuaFile, List<LuaFile>> reverse
	)
	{
		// Iterative Kosaraju: finish on consumer edges, then collect components
		// on import edges. Long chains never consume the CLR call stack.
		var seen   = new HashSet<LuaFile>();
		var finish = new Stack<LuaFile>();
		var walk   = new Stack<(LuaFile File, int Next)>();
		var meta = dirty.Where(f => f.Model.SyntaxTree.Root.Descendants()
									 .Any(n => n.SyntaxKind == LuaSyntaxKind.DocTagMeta)).ToHashSet();
		// Drain the acyclic prefix in FIFO waves. Stable workspace slots act as file IDs.
		var degree = dirty.ToDictionary(f => f, f => dependencies[f].Count(dirty.Contains));

		IEnumerable<LuaFile> Ordered(IEnumerable<LuaFile> batch)
		{
			return batch.OrderByDescending(meta.Contains).ThenBy(f => f.FileId);
		}

		var ready     = new Queue<LuaFile>(Ordered(dirty.Where(f => degree[f] == 0)));
		var remaining = new HashSet<LuaFile>(dirty);
		while (ready.TryDequeue(out var nextFile))
		{
			remaining.Remove(nextFile);
			yield return [nextFile,];
			foreach (var consumer in Ordered(reverse[nextFile].Where(f => dirty.Contains(f) && --degree[f] == 0)))

			{
				ready.Enqueue(consumer);
			}
		}

		// Only cyclic components and consumers blocked by them need the SCC pass.
		foreach (var root in remaining.OrderBy(meta.Contains).ThenByDescending(f => f.Path, StringComparer.Ordinal))
		{
			if (!seen.Add(root))
			{
				continue;
			}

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
				if (remaining.Contains(next) && seen.Add(next))
				{
					walk.Push((next, 0));
				}
			}
		}

		var pending = new Stack<LuaFile>();
		while (finish.TryPop(out var root))
		{
			if (!seen.Remove(root))
			{
				continue;
			}

			var group = new List<LuaFile>();
			pending.Push(root);
			while (pending.TryPop(out var file))
			{
				group.Add(file);
				foreach (var import in dependencies[file])

				{
					if (seen.Remove(import))
					{
						pending.Push(import);
					}
				}
			}

			if (group.Count > 1)
			{
				group.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
			}

			yield return group;
		}
	}

	private LuaFile[] ResolveImportSites(LuaFile file)
	{
		if (!_importSites.TryGetValue(file, out var sites))

		{
			_importSites[file] = sites = file.Model.SyntaxTree.Root.DescendantsAndSelf()
											 .Where(n => n.SyntaxKind is LuaSyntaxKind.RequireCallExpr or LuaSyntaxKind.DocTagModule or LuaSyntaxKind.IndexExpr)
											 .ToArray();
		}

		LuaFile Resolve(SyntaxNode node)
		{
			if (node.SyntaxKind == LuaSyntaxKind.IndexExpr)

			{
				return DynamicImports.Resolve(this, node, x => file.Model.ResolveNameAt(x.Start) is { Kind: SymbolKind.Local or SymbolKind.Param, });
			}

			if (node.SyntaxKind == LuaSyntaxKind.DocTagModule)
			{
				return FindModule(AnnotationModule(node));
			}

			return file.Model.Builder.ShadowsRequire(node) ? null : FindModule(SemanticModel.ReadRequireModule(node));
		}

		return sites.Select(Resolve).ToArray();
	}

	internal bool LargeEditorWorkspace { get; private set; }

	internal bool IsSourcePath(string path)
	{
		return _extensions.Contains(Path.GetExtension(path));
	}

	internal Workspace DiagnosticWorkspace()
	{
		var copy = new Workspace(Roots, Config.RequirePattern, ParserConfig, Config, _libraries) { LargeEditorWorkspace = true };
		copy._entries.AddRange(_entries);
		return copy;
	}

	internal void AddDiagnosticSource(LuaFile source)
	{
		var model = new SemanticBuilder(source.Model.SyntaxTree, Config, true).Declarations();
		Upsert(new LuaFile { Path = source.Path, ModuleName = source.ModuleName, Model = model, Text = source.Text,
			HasDetails = false, CompactData = source.CompactData, ExportType = InferExportType(model), SourceVisibility = source.SourceVisibility });
	}

	internal IEnumerable<string> DiagnosticImports(LuaFile file)
	{
		return ResolveImportSites(file).OfType<LuaFile>().Select(f => f.Path);
	}

	internal bool AcceptEditorFile(string path)
	{
		var full = NormalizePath(path);
		var dir = WatchRoots.Where(r => full.StartsWith(r + "/", StringComparison.OrdinalIgnoreCase)).MaxBy(r => r.Length);
		if (dir == null || !IsSourcePath(full) || Path.GetFileName(full).Equals(".emmyrc.lua", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		var relative = Path.GetRelativePath(dir, full).Replace('\\', '/');
		return EntryFor(full)?.Excludes(full) != true && !Config.ShouldIgnore("/" + relative) &&
			!Config.IgnoreGlobs.Any(g => AnalyzerConfig.GlobMatch(full, g) || AnalyzerConfig.GlobMatch(relative, g)) &&
			!Config.IgnoreDir.Any(d => Path.IsPathFullyQualified(d) && Path.GetRelativePath(dir, d) is var sub && sub != "." && !sub.StartsWith("..", StringComparison.Ordinal) && full.StartsWith(NormalizeDir(d) + "/", StringComparison.OrdinalIgnoreCase));
	}

	private readonly object _editorGate = new();
	private readonly Dictionary<string, LuaFile> _indexed = new(CommandInputs.Paths);

	private SemanticModel IndexDeclarations(string text)
	{
		return new SemanticBuilder(LuaParser.Parse(text, ParserConfig), Config, true).Declarations();
	}

	internal void BindOpenFile(string path)
	{
		if (!LargeEditorWorkspace || FindFile(path) is not { } file)
		{
			return;
		}

		lock (_editorGate)
		{
			if (file.HasDetails)
			{
				return;
			}

			var tree = file.CompactData ? LuaParser.Parse(file.Text, ParserConfig) : file.Model.SyntaxTree;
			var model = new SemanticBuilder(tree, Config).Build(this, Symbols, file.Path);
			var export = InferExportType(model);
			Symbols.IndexValues(model, file.Path);
			file.ExportType = export;
			file.Model = model;
			file.HasDetails = true;
			NavigationVersion = new object();
		}
	}

	internal object NavigationVersion { get; private set; } = new();

	private void BindEditorIndex(IReadOnlySet<string> changedPaths)
	{
		NavigationVersion = new object();
		void Register(LuaFile file)
		{
			_indexed[file.Path] = file;
			Symbols.RegisterContext(file, LibraryOf(file.Path));
			Symbols.AddEditorFile(file, Config.MetaOverrideFileDefine);
		}

		if (DynamicImports == null || changedPaths == null)
		{
			Symbols = new();
			_indexed.Clear();
			if (Config.LoadStandardLibrary)
			{
				StdLib.Register(Symbols, Config.RuntimeVersion);
			}

			foreach (var file in _files)
			{
				Register(file);
			}

			LoadProgress?.Invoke(80, "索引动态模块声明");
			DynamicImports = new(_files);
		}
		else
		{
			foreach (var path in changedPaths)
			{
				var current = FindFile(path);
				var old = _indexed.GetValueOrDefault(path);
				if (current == old)
				{
					continue;
				}

				if (old != null)
				{
					Symbols.RemoveEditorFile(old, Config.MetaOverrideFileDefine);
					_indexed.Remove(path);
				}

				if (current != null)
				{
					Register(current);
				}

				DynamicImports.Replace(old, current, _files);
			}
		}

		_dependents = null;
		_indexChanged = false;
	}

	private void AnalyzeCore(IReadOnlySet<string> changedPaths)
	{
		if (!_indexChanged && changedPaths is { Count: 0, })
		{
			return;
		}

		if (LargeEditorWorkspace)
		{
			BindEditorIndex(changedPaths);
			return;
		}

		var rebuildGlobals = changedPaths == null || _previousImports == null ||
			_previousImports.Keys.Where(f => !_byPath.TryGetValue(f.Path, out var current) || current != f).Any(HasDeclarations) ||
			_files.Any(f => (!_previousImports.ContainsKey(f) || changedPaths.Contains(f.Path)) && HasDeclarations(f));
		if (rebuildGlobals)
		{
			var globals = new GlobalSymbolTable();
			if (Config.LoadStandardLibrary)
			{
				StdLib.Register(globals, Config.RuntimeVersion);
			}

			foreach (var file in _files)
			{
				globals.RegisterContext(file, LibraryOf(file.Path));
			}

			foreach (var file in _files)
			{
				globals.AddFrom(file.Model, file.Path, Config.MetaOverrideFileDefine);
			}

			Symbols = globals;
		}

		if (_indexChanged || changedPaths == null)
		{
			DynamicImports = new(_files);
		}

		// Keep unresolved positions in the snapshot: two sites can change targets
		// even if the set of imported files stays identical.
		var snapshot   = _files.ToDictionary(f => f, ResolveImportSites);
		// Global consumers also depend on providers that may themselves import modules.
		var providers  = Symbols.UniqueValues.ToDictionary(s => s.Name, s => FindFile(s.FilePath), StringComparer.Ordinal);
		var extensions = Symbols.UniqueExtensions.ToDictionary(e => e.Path, e => FindFile(e.File), StringComparer.Ordinal);

		IEnumerable<LuaFile> ValueDependencies(LuaFile file)
		{
			if (providers.Count == 0 && extensions.Count == 0)
			{
				yield break;
			}

			if (extensions.Count > 0)

			{
				foreach (var use in file.Model.SyntaxTree.Root.Descendants().Where(n => n.SyntaxKind == LuaSyntaxKind.IndexExpr))

				{
					if (file.Model.Builder.MethodPath(use) is { } path && extensions.TryGetValue(path, out var owner) && owner != null && owner != file &&
						file.Model.ResolveNameAt(use.Start)?.Kind is not (SymbolKind.Local or SymbolKind.Param))
					{
						yield return owner;
					}
				}
			}

			foreach (var use in file.Model.SyntaxTree.Root.Descendants().Where(n => n.SyntaxKind == LuaSyntaxKind.NameExpr))

			{
				if (use.NameText() is { } name && providers.TryGetValue(name, out var provider) && provider != null && provider != file &&
					file.Model.ResolveNameAt(use.Start)?.Kind is not (SymbolKind.Local or SymbolKind.Param))
				{
					yield return provider;
				}
			}
		}

		var dependencies = snapshot.ToDictionary(p => p.Key, p => p.Value.Where(d => d != null).Concat(ValueDependencies(p.Key)).Distinct().ToArray());
		var reverse      = _files.ToDictionary(f => f, _ => new List<LuaFile>());
		foreach (var (file, imports) in dependencies)
		{
			foreach (var imported in imports)
			{
				reverse[imported].Add(file);
			}
		}

		// Compare resolved file identities, not just names: removal, replacement and
		// a newly preferred root can all redirect an otherwise unchanged import.
		var dirty = new HashSet<LuaFile>();
		if (rebuildGlobals)

		{
			dirty.UnionWith(_files);
		}
		else
		{
			foreach (var (file, imports) in snapshot)

			{
				if (changedPaths.Contains(file.Path) || !_previousImports.TryGetValue(file, out var prior) ||
					!prior.SequenceEqual(imports))
				{
					dirty.Add(file);
				}
			}

			dirty.UnionWith(ReachConsumers(dirty, reverse));
			// Global declaration users need not have an explicit import edge.
			if (dirty.Any(HasDeclarations))
			{
				dirty.UnionWith(_files);
			}
		}

		foreach (var file in dirty)
		{
			file.ExportType = LuaType.Unknown;
		}

		var order = new List<string>(dirty.Count);
		foreach (var group in AnalysisGroups(dirty, dependencies, reverse))
		{
			order.AddRange(group.Select(f => f.Path));
			// Consumers outside this component run only after its exports settle.
			// Recursive table expansion must not depend on unrelated workspace files.
			var cyclic = group.Count > 1 || dependencies[group[0]].Contains(group[0]);
			var limit  = cyclic ? group.Count + 1 : 1;
			for (var pass = 0; pass < limit; pass++)
			{
				var changed = false;
				foreach (var file in group)
				{
					LoadProgress?.Invoke(55 + 40 * (order.Count - group.Count) / dirty.Count, $"语义分析 {order.Count - group.Count}/{dirty.Count} · {file.FileName}");
					file.Model = new SemanticBuilder(file.Model.SyntaxTree, Config).Build(this, Symbols, file.Path);
					// A component can publish globals without returning a module. Include
					// changes to those slots in the fixed point, even when exports stay nil.
					if (cyclic)

					{
						foreach (var value in file.Model.RootScope.Symbols.Where(s => s.Kind == SymbolKind.Global && s.Syntax != null))

						{
							if (Symbols.FindValue(value.Name) is { } prior && prior.FilePath == file.Path && !prior.Type.Equals(value.Type))

							{
								changed = true;
							}
						}
					}

					Symbols.IndexValues(file.Model, file.Path);
					var scopedSymbols = Symbols.ScopeFor(file);
					foreach (var cls in file.Model.Classes)

					{
						if (scopedSymbols.FindClass(cls.Name) is { } globalClass && CommandInputs.Paths.Equals(globalClass.FilePath, file.Path))

						{
							globalClass.Constructor = cls.Constructor;
						}
					}

					var export = InferExportType(file.Model);
					if (export is ModuleType module)
					{
						export = module.ExportType;
					}

					changed         |= !file.ExportType.Equals(export);
					file.ExportType =  export;
				}

				if (!changed)
				{
					break;
				}
			}
		}

		var allDiagnostics = new List<SemanticDiagnostic>();
		foreach (var file in _files)
		{
			if (LibraryOf(file.Path) == null)
			{
				allDiagnostics.AddRange(file.Model.Diagnostics);
			}
		}

		// Each model already applied its file overrides and scoped suppressions.
		Diagnostics       = allDiagnostics.ToArray();
		_dependents       = reverse;
		LastAnalysisOrder = order.AsReadOnly();
		_previousImports  = snapshot;
		_indexChanged     = false;
	}

	public void AnalyzeFile(string path)
	{
		AnalyzeFiles([path,]);
	}

	public void AnalyzeFiles(IEnumerable<string> paths)
	{
		ArgumentNullException.ThrowIfNull(paths);
		AnalyzeCore(paths.Select(NormalizePath).ToHashSet(StringComparer.OrdinalIgnoreCase));
	}

	public bool SetModuleVisibility(int fileId, ModuleVisibility visibility)
	{
		if (FileById(fileId) is not { } file || file.ModuleName.Length == 0)
		{
			return false;
		}

		if (file.SourceVisibility == visibility)
		{
			return true;
		}

		file.SourceVisibility = visibility;
		RefreshModule(file.ModuleName);
		_lookups.Clear();
		_indexChanged = true;
		return true;
	}

	public ModuleNode FindModuleNode(string path)
	{
		var name     = NormalizeModule(path);
		var prefix   = name.Length == 0 ? "" : name + ".";
		var children = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var key in _byModule.Keys)
		{
			if (!key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
			{
				continue;
			}

			var end = key.IndexOf('.', prefix.Length);
			children.Add(key[prefix.Length..(end < 0 ? key.Length : end)]);
		}

		var file = _byModule.GetValueOrDefault(name);
		return file == null && children.Count == 0 ? null : new(name, file, children);
	}

	public LuaFile FindModule(string modulePath)
	{
		if (string.IsNullOrWhiteSpace(modulePath))
		{
			return null;
		}

		var key = NormalizeModule(modulePath);
		if (key.Length == 0)
		{
			return null;
		}

		if (_byModule.TryGetValue(key, out var exact))
		{
			return exact;
		}

		if (_lookups.TryGetValue(key, out var cached))
		{
			return cached;
		}

		var mapped = RewriteModule(key);
		if (mapped.Length == 0 || string.Equals(mapped, key, StringComparison.OrdinalIgnoreCase))
		{
			mapped = null;
		}

		if (mapped != null && _byModule.TryGetValue(mapped, out var rewritten))
		{
			return rewritten;
		}

		if (Config.StrictRequirePath)
		{
			return null;
		}

		// Explicit rewrites precede fuzzy lookup. Cache misses as well as hits until the index changes.
		LuaFile Fallback(string name)
		{
			if (name == null)
			{
				return null;
			}

			if (_suffixes.TryGetValue(Leaf(name), out var bucket))
			{
				var best = bucket.Where(f => f.ModuleName.EndsWith("." + name, StringComparison.OrdinalIgnoreCase))
								 .OrderBy(f => f.ModuleName.Count(c => c == '.')).ThenBy(f => f.ModuleName, StringComparer.Ordinal).FirstOrDefault();
				if (best != null)
				{
					return _byModule[best.ModuleName];
				}
			}

			var path = name.Replace('.', '/');
			var candidates = Patterns.Select(pattern => Path.GetFileName(pattern.Replace("?", path)))
									 .Distinct(StringComparer.OrdinalIgnoreCase).Where(_pathLeaves.ContainsKey)
									 .SelectMany(leaf => _pathLeaves[leaf]).Distinct().Where(f => MatchesPathPattern(f.Path, name));
			return SelectModule(name, candidates);
		}

		var result = Fallback(mapped) ?? Fallback(key);
		if (_lookups.Count >= 8192)
		{
			_lookups.Clear();
		}

		return _lookups[key] = result;
	}

	internal SyntaxNode SyntaxRoot(string path, string text)
	{
		if (path != null && FindFile(path) is { } file && file.Text == text && (!file.CompactData || file.HasDetails))
		{
			return file.Model.SyntaxTree.Root;
		}

		return LuaParser.Parse(text, ParserConfig).Root;
	}

	public LuaFile FindFile(string path)
	{
		var full = NormalizePath(path);
		return _byPath.GetValueOrDefault(full);
	}

	private readonly string[] _libraries;

	private sealed record Entry(string Directory, string LibraryRoot, AnalyzerConfig.PathEntry Rules)
	{
		public bool Excludes(string full)
		{
			var relative = full[(Directory.Length + 1)..];
			var scoped   = "/" + relative;
			return Rules.IgnoreDir.Any(d => scoped.Contains("/" + d.Replace('\\', '/').Trim('/') + "/", StringComparison.OrdinalIgnoreCase)) ||
				Rules.IgnoreGlobs.Any(g => AnalyzerConfig.GlobMatch(relative, g.Replace('\\', '/')) || AnalyzerConfig.GlobMatch(scoped, g.Replace('\\', '/')));
		}
	}

	private readonly List<Entry> _entries = [];

	private Entry EntryFor(string full)
	{
		return _entries.FirstOrDefault(e => full.StartsWith(e.Directory + "/", StringComparison.OrdinalIgnoreCase));
	}

	public string LibraryOf(string path)
	{
		if (path == null)
		{
			return null;
		}

		var full = NormalizePath(path);
		return EntryFor(full)?.Directory ?? _libraries.FirstOrDefault(root => full.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase));
	}

	internal static bool SamePath(string a, string b)
	{
		return a != null && b != null &&
			string.Equals(NormalizePath(a), NormalizePath(b), StringComparison.OrdinalIgnoreCase);
	}

	public string InferModuleName(string path)
	{
		var full    = NormalizePath(path);
		// Import names are relative to a package's parent, not its access boundary.
		var library = EntryFor(full)?.LibraryRoot ?? LibraryOf(full);
		foreach (var root in library == null ? _extractionRoots : new[] { library, })
		{
			if (full.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase))
			{
				var relative  = full[root.Length..].TrimStart('/', '\\').Replace('\\', '/');
				var rootName  = Path.GetFileName(root.TrimEnd('/', '\\'));
				// Prefer the normalized module name. Legacy rules with a path separator
				// may also target the raw relative path or the workspace folder name.
				var extracted = PathToModule(relative);
				var rewritten = RewriteModule(extracted);
				if (rewritten != extracted || Config.ModuleMap.Count == 0)
				{
					return rewritten;
				}

				var mapped = Config.ApplyModuleMap(relative);
				if (mapped == relative)
				{
					var rooted = rootName + "/" + relative;
					var legacy = Config.ApplyModuleMap(rooted);
					if (legacy != rooted)
					{
						mapped = legacy;
					}
				}

				return mapped == relative ? extracted : PathToModule(mapped);
			}
		}

		return RewriteModule(PathToModule(Path.GetFileName(full)));
	}

	internal static string AnnotationModule(SyntaxNode node)
	{
		return node.FirstToken(LuaTokenKind.TkString) is { } token ? SemanticModel.UnquoteLuaString(token.Text) : null;
	}

	private void RefreshModule(string key)
	{
		if (key.Length == 0)
		{
			return;
		}

		if (!_candidates.TryGetValue(key, out var candidates))
		{
			_byModule.Remove(key);
			return;
		}

		_byModule[key] = candidates.Count == 1 ? candidates.First() : SelectModule(key, candidates);
	}

	private LuaFile SelectModule(string key, IEnumerable<LuaFile> candidates)
	{
		int Rank(string path, IEnumerable<string> suffixes, bool root)
		{
			var rank = 0;
			foreach (var item in suffixes)
			{
				if (root
					? path.StartsWith(item + "/", StringComparison.OrdinalIgnoreCase)
					: path.EndsWith("/" + item.Replace('\\', '/').Replace("?", key.Replace('.', '/')), StringComparison.OrdinalIgnoreCase))
				{
					return rank;
				}

				rank++;
			}

			return rank;
		}

		return candidates.OrderBy(f => f.Visibility == ModuleVisibility.Hide).ThenBy(f => Rank(f.Path, Roots,    true))
						 .ThenBy(f => Rank(f.Path,                                                     Patterns, false)).ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
	}

	// Remove the in-memory entry only. AnalyzeFile refreshes dependent models after a batch of edits.
	// Virtual edit only: callers own the physical filesystem and choose when to analyze a batch.
	public LuaFile RenameFile(string oldPath, string newPath, string moduleName = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(oldPath);
		ArgumentException.ThrowIfNullOrWhiteSpace(newPath);
		var previous = FindFile(oldPath) ?? throw new FileNotFoundException("Unknown workspace file", oldPath);
		var full     = NormalizePath(newPath);
		if (_byPath.TryGetValue(full, out var collision) && collision != previous)

		{
			throw new InvalidOperationException("The destination is already indexed.");
		}

		var next = new LuaFile
		{
			Path       = full, Text = previous.Text, Model = SemanticModel.Analyze(previous.Text, ParserConfig, Config),
			ModuleName = moduleName == null ? InferModuleName(full) : NormalizeModule(moduleName),
		};
		next.ExportType = InferExportType(next.Model);
		var index = _files.IndexOf(previous);
		if (_fileIds.TryGetValue(full, out var reserved) && reserved != previous.FileId)

		{
			throw new InvalidOperationException("The destination has a reserved file ID.");
		}

		next.FileId = previous.FileId;
		_fileIds.Remove(previous.Path);
		_fileIds[full]          = next.FileId;
		_filePaths[next.FileId] = full;
		_byPath.Remove(previous.Path);
		UpdateIndex(previous, false);
		_files[index] = next;
		_byPath.Add(full, next);
		UpdateIndex(next, true);
		return next;
	}

	private void ClearContent(string path)
	{
		if (!_byPath.Remove(path, out var file))
		{
			return;
		}

		_files.Remove(file);
		UpdateIndex(file, false);
	}

	public bool RemoveFile(string path)
	{
		var full = NormalizePath(path);
		if (!_fileIds.Remove(full, out var id))
		{
			return false;
		}

		_filePaths.Remove(id);
		ClearContent(full);
		return true;
	}

	private void Upsert(LuaFile file)
	{
		file.FileId = GetOrCreateFileId(file.Path);
		if (_byPath.TryGetValue(file.Path, out var old))
		{
			_files[_files.IndexOf(old)] = file;
			UpdateIndex(old, false);
		}
		else
		{
			_files.Add(file);
		}

		_byPath[file.Path] = file;
		UpdateIndex(file, true);
	}

	private static string Leaf(string name)
	{
		return name[(name.LastIndexOf('.') + 1)..];
	}

	private void UpdateIndex(LuaFile file, bool add)
	{
		_lookups.Clear();
		_indexChanged = true;
		if (!add)
		{
			_importSites.Remove(file);
		}

		Update(_pathLeaves, Path.GetFileName(file.Path));
		if (file.ModuleName.Length == 0)
		{
			return;
		}

		void Update(Dictionary<string, HashSet<LuaFile>> index, string name)
		{
			if (add)
			{
				if (!index.TryGetValue(name, out var entries))
				{
					index[name] = entries = [];
				}

				entries.Add(file);
			}
			else if (index.TryGetValue(name, out var existing) && existing.Remove(file) && existing.Count == 0)

			{
				index.Remove(name);
			}
		}

		Update(_candidates, file.ModuleName);
		// A package's directory name is a mandatory namespace, not a fuzzy prefix.
		if (EntryFor(file.Path) is not { } entry || SamePath(entry.Directory, entry.LibraryRoot))

		{
			Update(_suffixes, Leaf(file.ModuleName));
		}

		RefreshModule(file.ModuleName);
	}

	private string RewriteModule(string name)
	{
		foreach (var rule in Config.ModuleMap)
		{
			name = rule.Pattern.Replace(name, rule.Replace);
		}

		return NormalizeModule(name);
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
				if (relative.Equals(expected, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}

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

	private string PathToModule(string relative)
	{
		var value = relative.Replace('\\', '/');
		foreach (var pattern in _extractPatterns)
		{
			var match = pattern.Match(value);
			if (match.Success && match.Groups[1].Length > 0)

			{
				return NormalizeModule(match.Groups[1].Value);
			}
		}

		return NormalizeModule(value);
	}

	private static string NormalizeModule(string module)
	{
		return module.Replace('\\', '/').Replace('/', '.').Trim('.');
	}

	private static string NormalizePath(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
		{
			return path;
		}

		var normalized = path.Replace('\\', '/');
		// Virtual rooted paths must not acquire the current Windows drive letter.
		if (normalized.StartsWith('/') && !normalized.StartsWith("//", StringComparison.Ordinal))
		{
			var parts = new List<string>();
			foreach (var part in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
			{
				if (part == ".")
				{
					continue;
				}

				if (part == "..")
				{
					if (parts.Count > 0)
					{
						parts.RemoveAt(parts.Count - 1);
					}
				}
				else
				{
					parts.Add(part);
				}
			}

			return "/" + string.Join('/', parts);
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
				if (token == null)
				{
					return LuaType.Table;
				}

				if (token.TokenKind == LuaTokenKind.TkInt)
				{
					continue;
				}

				var value = field.ChildNodes().LastOrDefault(n => SemanticModel.IsExpression(n.SyntaxKind));
				if (value != null)
				{
					fields.Add(new(SemanticBuilder.MemberToken(token).Name, AnnotateExport(model, value))
						{ Definition = token, });
				}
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

				if (model.Builder.LocalExport(expr, expr.Start) is { } export)
				{
					return export;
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

	internal static bool IsChunkLevelReturn(SyntaxNode node)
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
