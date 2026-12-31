using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private          LanguageService            _service;
	private readonly Dictionary<string, string> _openDocs = new(StringComparer.OrdinalIgnoreCase);
	private          bool                       _shutdown;
	public           int                        ExitCode { get; private set; }
	private          Stream                     _output;

	public static readonly string[] TokenTypes =
	[
		"namespace", "class", "enum", "interface", "type", "parameter", "variable",
		"property", "function", "keyword", "comment", "string", "number", "operator", "macro", "method", "enumMember",
	];

	public async Task RunAsync(Stream input, Stream output, CancellationToken ct = default)
	{
		_output = output;
		await PumpAsync(input, output, ct).ConfigureAwait(false);
	}

	private static bool IsString(JsonNode node, out string value)
	{
		value = null;
		return node is JsonValue v && v.TryGetValue(out value);
	}

	private static RpcMessage Failure(JsonNode id, int code, string message)
	{
		return new()
		{
			Id = id, Error = new() { Code = code, Message = message, },
		};
	}

	private sealed class UnknownRequest : Exception
	{
	}

	private readonly record struct QueryKey(string Method, string Uri, int Line, int Column);
	private readonly Dictionary<QueryKey, (object Version, JsonNode Result)> _recentQueries = new();

	private RpcMessage HandleRequest(RpcMessage msg)
	{
		try
		{
			if (_shutdown)
			{
				return Failure(msg.Id, -32600, "Server has shut down");
			}

			if (msg.Params is not (null or JsonObject))
			{
				return Failure(msg.Id, -32602, "Expected named parameters");
			}

			if (msg.Method == "luaAnalyzer/colorPalette")
			{
				return Ok(msg.Id, JsonSerializer.SerializeToNode(new { palette = EditorColors.Palette, legend = ProtoLegend }));
			}
			if (msg.Method == "luaAnalyzer/colorRows")
			{
				return Ok(msg.Id, ColorRows(msg.Params));
			}
			QueryKey? query = null;
			if (msg.Method.StartsWith("textDocument/", StringComparison.Ordinal))
			{
				if (msg.Params?["textDocument"] is not JsonObject doc || !IsString(doc["uri"], out var uri))
				{
					return Failure(msg.Id, -32602, "Expected textDocument.uri");
				}

				if (ProtoPath(uri) is { } protoPath)
				{
					return Ok(msg.Id, ProtoRequest(msg, protoPath));
				}

				_service = ServiceFor(uri);
				if (_service?.Workspace.LargeEditorWorkspace == true && _openDocs.ContainsKey(uri) &&
					msg.Method is not ("textDocument/formatting" or "textDocument/rangeFormatting" or "textDocument/onTypeFormatting" or
						"textDocument/codeAction" or "textDocument/inlineValue" or
						"textDocument/documentColor" or "textDocument/foldingRange" or "textDocument/selectionRange" or "textDocument/documentLink") &&
					UriToPath(uri) is { } queryPath)
				{
					var ws = _service.Workspace;
					var bindStart = _timing == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
					ws.BindOpenFile(queryPath);
					if (_timing != null)
					{
						_timing.Bind = System.Diagnostics.Stopwatch.GetElapsedTime(bindStart).TotalMilliseconds;
					}
					if (msg.Method is "textDocument/hover" or "textDocument/definition" or "textDocument/documentHighlight" &&
						msg.Params["position"] is JsonObject pos && pos["line"] is JsonValue line && line.TryGetValue<int>(out var row) &&
						pos["character"] is JsonValue character && character.TryGetValue<int>(out var column) &&
						ws.FindFile(queryPath) is { } source && source.Text == _openDocs[uri])
					{
						// Reuse navigation across different mouse positions within the same simple token.
						if (row >= 0 && column >= 0 && msg.Method != "textDocument/documentHighlight")
						{
							var offset = source.Lines.GetOffset(row, column, source.Text);
							SyntaxElement item = source.Model.SyntaxTree.Root;
							while (item is SyntaxNode node)
							{
								item = node.Children.FirstOrDefault(c => c.Start <= offset && offset < c.End);
							}

							if (item is SyntaxToken token && (token.TokenKind == LuaTokenKind.TkName ||
								token.TokenKind == LuaTokenKind.TkString && token.Parent?.Parent?.SyntaxKind == LuaSyntaxKind.IndexExpr &&
								offset > token.Start && offset < token.End - 1 && token.Text.AsSpan(1, token.Text.Length - 2).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_".AsSpan()) < 0))
							{
								column -= offset - token.Start - (token.TokenKind == LuaTokenKind.TkString ? 1 : 0);
							}
						}
						var key = new QueryKey(msg.Method, uri, row, column);
						lock (_recentQueries)
						{
							if (_recentQueries.TryGetValue(key, out var hit) && hit.Version == ws.NavigationVersion)
							{
								if (_timing != null)
								{
									_timing.Cache = "hit";
								}
								return Ok(msg.Id, hit.Result.DeepClone());
							}
						}
						query = key;
					}
				}
			}

			if (msg.Method is "emmy/syntaxTree" or "emmy/annotator" or "emmy/gutter" && !IsString(msg.Params?["uri"], out _))
			{
				return Failure(msg.Id, -32602, "Expected uri");
			}

			if (msg.Method == "emmy/gutter/detail" && !IsString(msg.Params?["data"], out _))
			{
				return Failure(msg.Id, -32602, "Expected data");
			}

			var options = _service?.Workspace.Config;
			var queryStart = _timing == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
			var result = msg.Method switch
			{
				"textDocument/hover" when options?.HoverEnabled == false                                                                                                           => null,
				"textDocument/codeLens" when options?.CodeLensEnabled == false                                                                                                     => new JsonArray(),
				"textDocument/inlineValue" when options?.InlineValuesEnabled == false                                                                                              => new JsonArray(),
				"textDocument/documentColor" or "textDocument/colorPresentation" when options?.DocumentColorEnabled == false                                                       => new JsonArray(),
				"textDocument/references" when options?.ReferencesEnabled == false                                                                                                 => new JsonArray(),
				"textDocument/semanticTokens/full" or "textDocument/semanticTokens/full/delta" or "textDocument/semanticTokens/range" when options?.SemanticTokensEnabled == false => new JsonObject { ["data"] = new JsonArray(), },
				"initialize"                                                                                                                                                       => Initialize(msg.Params),
				"emmy/syntaxTree" or "emmy/annotator" or "emmy/gutter"                                                                                                             => EmmyDocument(msg.Method, msg.Params),
				"emmy/gutter/detail"                                                                                                                                               => GutterDetail(msg.Params),
				"textDocument/completion"                                                                                                                                          => Completion(msg.Params),
				"completionItem/resolve"                                                                                                                                           => ResolveCompletion(msg.Params),
				"textDocument/definition"                                                                                                                                          => DefinitionResult(Definition(msg.Params)),
				"textDocument/inlineValue"                                                                                                                                         => InlineValues(msg.Params),
				"textDocument/formatting" or "textDocument/rangeFormatting"                                                                                                        => FormatDocument(msg.Params),
				"textDocument/onTypeFormatting"                                                                                                                                    => FormatDocument(msg.Params, true),
				"textDocument/implementation"                                                                                                                                      => Implementations(msg.Params),
				"textDocument/codeLens" or "textDocument/prepareCallHierarchy" or "callHierarchy/incomingCalls" or "callHierarchy/outgoingCalls"                                   => FunctionNavigation(msg.Method, msg.Params),
				"textDocument/hover"                                                                                                                                               => Hover(msg.Params),
				"textDocument/signatureHelp"                                                                                                                                       => Signature(msg.Params),
				"textDocument/references"                                                                                                                                          => References(msg.Params),
				"textDocument/documentHighlight"                                                                                                                                   => Highlights(msg.Params),
				"textDocument/selectionRange"                                                                                                                                      => SyntaxRanges(msg.Params, true),
				"textDocument/foldingRange"                                                                                                                                        => SyntaxRanges(msg.Params, false),
				"textDocument/rename"                                                                                                                                              => Rename(msg.Params),
				"textDocument/semanticTokens/full"                                                                                                                                 => SemanticTokens(msg.Params),
				"textDocument/semanticTokens/full/delta"                                                                                                                           => SemanticTokens(msg.Params, delta: true),
				"textDocument/semanticTokens/range"                                                                                                                                => SemanticTokens(msg.Params, true),
				"textDocument/documentSymbol"                                                                                                                                      => DocumentSymbol(msg.Params),
				"workspace/symbol"                                                                                                                                                 => WorkspaceSymbols(msg.Params),
				"workspace/executeCommand"                                                                                                                                         => CommandEdit(msg.Params),
				"textDocument/diagnostic"                                                                                                                                          => PullDocument(msg.Params),
				"workspace/diagnostic"                                                                                                                                             => PullWorkspace(msg.Params),
				"textDocument/documentLink"                                                                                                                                        => DocumentLinks(msg.Params),
				"documentLink/resolve" or "codeLens/resolve"                                                                                                                       => ResolveNavigation(msg.Method, msg.Params),
				"textDocument/documentColor"                                                                                                                                       => DocumentColors(msg.Params),
				"textDocument/colorPresentation"                                                                                                                                   => ColorPresentation(msg.Params),
				"textDocument/inlayHint"                                                                                                                                           => InlayHint(msg.Params),
				"inlayHint/resolve"                                                                                                                                                => ResolveHint(msg.Params),
				"textDocument/codeAction"                                                                                                                                          => CodeAction(msg.Params),
				"textDocument/prepareRename"                                                                                                                                       => PrepareRename(msg.Params),
				"shutdown"                                                                                                                                                         => Shutdown(),
				_                                                                                                                                                                  => throw new UnknownRequest(),
			};
			if (_timing != null)
			{
				_timing.Query = System.Diagnostics.Stopwatch.GetElapsedTime(queryStart).TotalMilliseconds;
				_timing.Cache = query.HasValue ? "miss" : "-";
			}
			if (query is { } keyToSave && result != null && !_requestToken.IsCancellationRequested)
			{
				var owner = _service.Workspace;
				lock (_recentQueries)
				{
					if (_recentQueries.Count >= 256)
					{
						_recentQueries.Remove(_recentQueries.Keys.First());
					}
					_recentQueries[keyToSave] = (owner.NavigationVersion, result.DeepClone());
				}
			}
			return Ok(msg.Id, result);
		}
		catch (UnknownRequest)
		{
			return Failure(msg.Id, -32601, "Method not found: " + msg.Method);
		}
		catch (JsonException)
		{
			return Failure(msg.Id, -32602, "Invalid params");
		}
		catch (Exception ex)
		{
			return new()
			{
				JsonRpc = "2.0",
				Id      = msg.Id,
				Error   = new() { Code = -32603, Message = ex.Message, },
			};
		}
	}

	private Dictionary<string, LanguageService> _projects = new(StringComparer.OrdinalIgnoreCase);

	private static string Folder(string path)
	{
		return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
	}

	private static string Owner(string path, IEnumerable<string> roots)
	{
		return path == null
			? null
			: roots
			  .Where(r => Path.GetRelativePath(r, path) is var rel && !Path.IsPathRooted(rel) && rel != ".." && !rel.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
			  .MaxBy(r => r.Length);
	}

	private LanguageService ServiceFor(string uri)
	{
		var path = UriToPath(uri);
		if (path == null)
		{
			return null;
		}

		if (Owner(path, _projects.Keys) is { } key)
		{
			return _projects[key];
		}

		return _projects.Values.Select(s => (Service: s, Root: Owner(path, s.Workspace.WatchRoots)))
						.Where(p => p.Root != null).OrderByDescending(p => p.Root.Length).FirstOrDefault().Service;
	}

	private          bool                       _dynamicWatch, _initialized, _diagnosticVersions;
	private const    string                     WatchMethod = "workspace/didChangeWatchedFiles";
	private          string                     _activeWatch,         _pendingWatch;
	private          string[]                   _activePatterns = [], _pendingPatterns = [];
	private readonly Dictionary<string, string> _retiring       = new();
	private readonly HashSet<string>            _retryRetire    = new();

	private readonly Dictionary<string, long> _watchStarts = new();
	public           TimeSpan                 WatchReplyTimeout { get; init; } = TimeSpan.FromSeconds(30);
	private          bool                     _watchRetried;

	private void ClearWatchRequests()
	{
		_watchStarts.Clear();
		_retiring.Clear();
		_retryRetire.Clear();
		_pendingWatch   = _activeWatch     = null;
		_activePatterns = _pendingPatterns = [];
		_watchRetried   = false;
	}

	private async Task ExpireWatch(string id)
	{
		if (_retiring.Remove(id, out var retired))
		{
			_retryRetire.Add(retired);
			return;
		}

		if (id != _pendingWatch || _shutdown)
		{
			return;
		}

		_pendingWatch = null;
		// An acknowledgement may have been lost after the client installed the watcher.
		await RetireAsync(id);
		if (_watchRetried)
		{
			return;
		}

		_watchRetried = true;
		await RegisterWatchersAsync();
	}

	private async Task RetireAsync(string registration)
	{
		var id = "lua-unwatch-" + Guid.NewGuid().ToString("N");
		_retiring[id]    = registration;
		_watchStarts[id] = System.Diagnostics.Stopwatch.GetTimestamp();
		// LSP 3.x spells this property 'unregisterations' on the wire.
		var entry = new { id = registration, method = WatchMethod, };
		await LspIo.WriteMessageAsync(_output, new()
		{
			Id     = id, Method = "client/unregisterCapability",
			Params = JsonSerializer.SerializeToNode(new { unregisterations = new[] { entry, }, }),
		}, CancellationToken.None);
	}

	private async Task WatchReplyAsync(JsonObject reply)
	{
		if (_shutdown || !IsString(reply["jsonrpc"], out var version) || version != "2.0" || !IsString(reply["id"], out var id))
		{
			return;
		}

		_watchStarts.Remove(id);
		if (_retiring.Remove(id, out var retired))
		{
			if (reply["error"] != null)
			{
				_retryRetire.Add(retired);
			}

			return;
		}

		if (id != _pendingWatch)
		{
			return;
		}

		_pendingWatch = null;
		if (reply["error"] != null)
		{
			return;
		}

		_watchRetried = false;
		var previous = _activeWatch;
		_activeWatch    = id;
		_activePatterns = _pendingPatterns;
		if (previous != null)
		{
			await RetireAsync(previous);
		}

		await RegisterWatchersAsync();
	}

	private async Task RegisterWatchersAsync()
	{
		if (!_initialized || !_dynamicWatch || _pendingWatch != null)
		{
			return;
		}

		foreach (var old in _retryRetire.ToArray())
		{
			_retryRetire.Remove(old);
			await RetireAsync(old);
		}

		var globs = _projects.Values.SelectMany(s => s.Workspace.Config.Extensions).Select(ext => "**/*" + ext)
							 .Concat(_projects.Values.SelectMany(s => s.Workspace.WatchRoots.Where(r => Owner(r, _projects.Keys) == null)
																	   .SelectMany(r => s.Workspace.Config.Extensions.Select(ext => r.Replace('\\', '/').TrimEnd('/') + "/**/*" + ext))))
							 .Concat(_clientId == "vscode" ? Array.Empty<string>() : ["**/.emmyrc.json", "**/.emmyrc.jsonc", "**/.emmyrc", "**/.luarc.json", "**/.emmyrc.lua",])
							 .Distinct().Order(StringComparer.Ordinal).ToArray();
		if (_projects.Count == 0)
		{
			if (_activeWatch != null)
			{
				await RetireAsync(_activeWatch);
			}

			_activeWatch    = null;
			_activePatterns = [];
			return;
		}

		if (globs.SequenceEqual(_activePatterns))
		{
			return;
		}

		var id           = "lua-watch-" + Guid.NewGuid().ToString("N");
		var watchers     = globs.Select(globPattern => new { globPattern, kind = 7, }).ToArray();
		var registration = new { id, method = "workspace/didChangeWatchedFiles", registerOptions = new { watchers, }, };
		await LspIo.WriteMessageAsync(_output, new()
		{
			Id     = id, Method = "client/registerCapability",
			Params = JsonSerializer.SerializeToNode(new { registrations = new[] { registration, }, }),
		}, CancellationToken.None);
		_pendingPatterns = globs;
		_pendingWatch    = id;
		_watchStarts[id] = System.Diagnostics.Stopwatch.GetTimestamp();
	}

	private JsonObject                     _settings = new();
	private bool                           _pullConfiguration;
	private long                           _configurationSequence;
	private string                         _pendingConfiguration;
	private string[]                       _configurationRoots = [];
	private Dictionary<string, JsonObject> _scopedSettings     = new(StringComparer.OrdinalIgnoreCase);

	private async Task RequestConfigurationAsync()
	{
		_pendingConfiguration = null;
		if (!_initialized || !_pullConfiguration || (_projects.Count == 0 && _startupFolders == null) || _shutdown)
		{
			return;
		}

		_configurationRoots   = _startupFolders?.ToArray() ?? _projects.Keys.ToArray();
		_pendingConfiguration = $"config-{++_configurationSequence}";
		var sections = _clientId switch { "neovim" => new[] { "Lua", "emmylua", }, "vscode" => new[] { "emmylua", "files", }, _ => new[] { "emmylua", }, };
		var items    = _configurationRoots.SelectMany(root => sections.Select(section => new { scopeUri = PathToUri(root), section, }));
		await LspIo.WriteMessageAsync(_output, new()
		{
			Id     = _pendingConfiguration, Method = "workspace/configuration",
			Params = JsonSerializer.SerializeToNode(new { items, }),
		}, CancellationToken.None);
	}

	private async Task ApplyConfigurationAsync(JsonObject reply)
	{
		_pendingConfiguration = null;
		if (_shutdown || reply.ContainsKey("error") || reply["result"] is not JsonArray entries ||
			entries.Any(e => e is not (null or JsonObject)))
		{
			return;
		}

		var stride = _clientId is "vscode" or "neovim" ? 2 : 1;
		if (entries.Count != stride * _configurationRoots.Length)
		{
			return;
		}

		static void RemoveNulls(JsonObject obj)
		{
			foreach (var (key, value) in obj.ToArray())
			{
				if (value == null)
				{
					obj.Remove(key);
				}
				else if (value is JsonObject child)
				{
					RemoveNulls(child);
				}
			}
		}

		var scoped = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
		for (var i = 0; i < _configurationRoots.Length; i++)
		{
			var settings = entries[i * stride] as JsonObject;
			if (_clientId == "neovim")
			{
				settings = entries[i * stride + 1] as JsonObject ?? settings;
			}

			if (_clientId == "vscode" && entries[i * stride + 1] is JsonObject files)
			{
				settings ??= new();

				void Append(string section, string name, IEnumerable<string> values)
				{
					var group = settings[section] as JsonObject;
					if (group == null)
					{
						settings[section] = group = new();
					}

					var list = group[name] as JsonArray;
					if (list == null)
					{
						group[name] = list = new();
					}

					foreach (var value in values)
					{
						list.Add(value);
					}
				}

				if (files["exclude"] is JsonObject exclude)
				{
					Append("workspace", "ignoreGlobs", exclude.Where(p => p.Value is not JsonValue flag || !flag.TryGetValue<bool>(out var enabled) || enabled).Select(p => p.Key));
				}

				if (files["associations"] is JsonObject assoc)
				{
					Append("runtime", "extensions", assoc.Where(p => p.Value?.ToString() is "lua" or "Lua").Select(p => p.Key));
				}

				if (IsString(files["encoding"], out var encoding))
				{
					if (settings["workspace"] is not JsonObject)
					{
						settings["workspace"] = new JsonObject();
					}

					settings["workspace"]["encoding"] ??= encoding;
				}
			}

			if (settings != null)
			{
				RemoveNulls(settings);
				scoped[_configurationRoots[i]] = settings;
			}
		}

		if (_startupFolders != null)
		{
			_scopedSettings = scoped;
			return;
		}

		await ReloadAsync(scoped: scoped);
	}

	private Dictionary<string, LanguageService> BuildProjects(IEnumerable<string> roots, JsonObject settings, bool initial = false, Dictionary<string, JsonObject> scoped = null)
	{
		var projects   = new Dictionary<string, LanguageService>(StringComparer.OrdinalIgnoreCase);
		var enumerable = roots as string[] ?? [.. roots,];
		var folders    = enumerable.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
		// VS Code owns the scan roots. One index must see all folders and unsaved buffers.
		if (_clientId == "vscode" && folders.Any(Directory.Exists))
		{
			var options = AnalyzerConfig.Editor;

			var shared = new Workspace(folders, analyzerConfig: options.WithStandardLibrary(LoadStandardLibrary));
			if (_activeLoad != null)
			{
				shared.LoadProgress = ReportLoad;
			}

			ReportLoad(1, "扫描工作区目录");
			shared.IndexEditorFolders(folders);
			foreach (var (uri, text) in _openDocs.Where(pair => ProtoPath(pair.Key) == null))
			{
				if (UriToPath(uri) is { } path && Owner(path, folders) != null && (shared.FindFile(path) is not { CompactData: false, } existing || existing.Text != text))
				{
					shared.AddFile(path, text);
				}
			}

			ReportLoad(48, $"建立符号定义索引 · {shared.Files.Count} 个文件");
			shared.Analyze();
			foreach (var uri in _openDocs.Keys)
			{
				if (UriToPath(uri) is { } openedPath)
				{
					shared.BindOpenFile(openedPath);
				}
			}

			shared.LoadProgress = null;
			ReportLoad(97, "建立符号索引");
			var service = new LanguageService(shared);
			foreach (var dir in folders)
			{
				projects[dir] = service;
			}

			return projects;
		}

		foreach (var folder in folders)
		{
			var    root = ProjectConfig.Find(folder) != null ? folder : GuessLuaRoot(folder);
			AnalyzerConfig config;
			try
			{
				config = ProjectConfig.Load(root, scoped?.GetValueOrDefault(folder) ?? settings);
			}
			catch (Exception e) when (initial && e is JsonException or ArgumentException or InvalidOperationException or IOException or FormatException)
			{
				config = AnalyzerConfig.AnalyzerDefaults(new ParserConfig().Level);
			}

			var ws = Workspace.OpenProject(root, config.WithStandardLibrary(LoadStandardLibrary));
			foreach (var (uri, text) in _openDocs.Where(pair => ProtoPath(pair.Key) == null))
			{
				if (UriToPath(uri) is { } path && (Owner(path, enumerable) == folder || Owner(path, ws.WatchRoots) != null))
				{
					ws.AddFile(path, text);
				}
			}

			ws.Analyze();
			projects[folder] = new(ws);
		}

		return projects;
	}

	private          HashSet<string>                  _startupFolders;
	private volatile TaskCompletionSource<bool>       _startupAck;
	private volatile TaskCompletionSource<JsonObject> _startupConfig;
	private          object                           _activeLoad;
	private          int                              _loadPercent;
	private          long                             _lastReport;

	private void BeginLoad(object token)
	{
		_activeLoad  = token;
		_loadPercent = 0;
		_lastReport  = 0;
		ClientEvent("$/progress", new { token, value = new { kind = "begin", title = "EmmyLua", message = "加载工作区 0%", percentage = 0, cancellable = false, }, }).GetAwaiter().GetResult();
	}

	private void ReportLoad(int percent, string phase)
	{
		if (_activeLoad == null)
		{
			return;
		}

		var now = Environment.TickCount64;
		percent = Math.Clamp(percent, _loadPercent, 100);
		if (percent == _loadPercent && now - _lastReport < 500)
		{
			return;
		}

		_lastReport  = now;
		_loadPercent = percent;
		ClientEvent("$/progress", new { token = _activeLoad, value = new { kind = "report", percentage = percent, message = $"{percent}% · {phase}", }, }).GetAwaiter().GetResult();
	}

	private void EndLoad()
	{
		var token = _activeLoad;
		_activeLoad = null;
		if (token != null)
		{
			ClientEvent("$/progress", new { token, value = new { kind = "end", }, }).GetAwaiter().GetResult();
		}
	}

	private void LoadStartup(object token)
	{
		var folders = _startupFolders;
		_startupFolders = null;
		if (token != null)
		{
			BeginLoad(token);
		}

		try
		{
			_projects = BuildProjects(folders, _settings, true, _scopedSettings);
			_service  = _projects.Values.FirstOrDefault();
			ReportLoad(100, "工作区加载完成");
		}
		finally
		{
			EndLoad();
		}
	}

	private async Task StartEditorAsync()
	{
		var ack = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		_startupAck = ack;
		string token = null;
		try
		{
			await PrepareProgress();
			if (await ack.Task.WaitAsync(TimeSpan.FromSeconds(5)))
			{
				token = _pendingProgress;
			}
		}
		catch (TimeoutException)
		{
			/* A missing client reply must not prevent indexing. */
		}
		finally
		{
			_startupAck      = null;
			_pendingProgress = null;
		}

		// Pull scoped settings before building the initial index, not immediately after it.
		if (_pullConfiguration)
		{
			var config = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
			_startupConfig = config;
			try
			{
				await RequestConfigurationAsync();
				await ApplyConfigurationAsync(await config.Task.WaitAsync(TimeSpan.FromSeconds(3)));
			}
			catch (TimeoutException)
			{
				/* A late reply is processed by the regular dispatcher. */
			}
			finally
			{
				_startupConfig = null;
			}
		}

		LoadStartup(token);
	}

	private bool   _workProgress;
	private long   _progressSequence;
	private string _pendingProgress, _progressToken;

	private Task ClientEvent(string method, object payload, string id = null)
	{
		return LspIo.WriteMessageAsync(_output,
			new() { Method = method, Id = id == null ? null : JsonValue.Create(id), Params = JsonSerializer.SerializeToNode(payload), }, CancellationToken.None);
	}

	private async Task PrepareProgress()
	{
		if (!_workProgress || !_initialized || _shutdown || _pendingProgress != null || _progressToken != null)
		{
			return;
		}

		_pendingProgress = $"workspace-progress-{++_progressSequence}";
		await ClientEvent("window/workDoneProgress/create", new { token = _pendingProgress, }, _pendingProgress);
	}

	private async Task ReloadAsync(JsonObject settings = null, HashSet<string> folders = null, Dictionary<string, JsonObject> scoped = null)
	{
		// Watch and folder events must still reload disk content even when settings match.
		if (folders == null && (settings != null || scoped != null) && _projects.Keys.All(root =>
			JsonNode.DeepEquals(_scopedSettings.GetValueOrDefault(root) ?? _settings,
				scoped?.GetValueOrDefault(root) ?? settings ?? _settings)))
		{
			_scopedSettings = scoped ?? new(StringComparer.OrdinalIgnoreCase);
			if (settings != null)
			{
				_settings = settings;
			}

			await RegisterWatchersAsync();
			return;
		}

		var token = _progressToken;
		_progressToken = null;
		if (token != null && _clientId == "vscode")
		{
			BeginLoad(token);
		}
		else if (token != null)
		{
			await ClientEvent("$/progress", new { token, value = new { kind = "begin", title = "Lua workspace", cancellable = false, }, });
		}

		try
		{
			await ReloadProjectsAsync(settings, folders, scoped, token);
		}
		finally
		{
			if (token != null)
			{
				if (_activeLoad != null)
				{
					EndLoad();
				}
				else
				{
					await ClientEvent("$/progress", new { token, value = new { kind = "end", }, });
				}

				await PrepareProgress();
			}
		}
	}

	private async Task ReloadProjectsAsync(JsonObject settings, HashSet<string> folders, Dictionary<string, JsonObject> scoped, string token)
	{
		try
		{
			scoped          ??= settings == null ? _scopedSettings : new(StringComparer.OrdinalIgnoreCase);
			_projects       =   BuildProjects(folders ?? (IEnumerable<string>)_projects.Keys, settings ?? _settings, scoped: scoped);
			_scopedSettings =   scoped;
			foreach (var removed in scoped.Keys.Except(_projects.Keys, StringComparer.OrdinalIgnoreCase).ToArray())
			{
				scoped.Remove(removed);
			}

			_service = _projects.Values.FirstOrDefault();
			if (_background != null || _standardPush)
			{
				if (_standardPush)
				{
					_background?.Stop();
					_background = null;
					await _publishGate.WaitAsync();
					try
					{
						foreach (var uri in _publishedUris)
						{
							await ClientEvent("textDocument/publishDiagnostics", new { uri, diagnostics = Array.Empty<DiagnosticDto>() });
						}
						_publishedUris.Clear();
					}
					finally
					{
						_publishGate.Release();
					}
				}
				StartDiagnostics();
			}
			if (settings != null)
			{
				_settings = settings;
			}
		}
		catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException or FormatException)
		{
			await Console.Error.WriteLineAsync($"Workspace reload failed: {e.Message}");
			if (_initialized && !_shutdown)
			{
				await ClientEvent("window/showMessage", new { type = 1, message = "Workspace reload failed: " + e.Message, });
			}

			return;
		}

		if (_activeLoad != null)
		{
			ReportLoad(100, "工作区加载完成");
		}
		else if (token != null)
		{
			await ClientEvent("$/progress", new { token, value = new { kind = "report", message = $"{_projects.Count} workspace(s) loaded", }, });
		}

		_due.Clear();
		_renameOffer = null;
		await RegisterWatchersAsync();
		if (_pullDiagnostics)
		{
			await RefreshPull();
		}
		else
		{
			foreach (var uri in _openDocs.Keys)
			{
				await PublishDiagnosticsAsync(uri);
			}
		}
	}

	private static bool IsEditorConfigFile(string path)
	{
		return Path.GetFileName(path)?.ToLowerInvariant() is ".emmyrc" or ".emmyrc.json" or ".emmyrc.jsonc" or ".emmyrc.lua" or ".luarc.json" or "emmy_rc.json";
	}

	private async Task<bool> ApplyEditorChanges(JsonArray changes)
	{
		if (_clientId != "vscode" || _service?.Workspace is not { LargeEditorWorkspace: true, } ws)
		{
			return false;
		}

		var open  = _openDocs.Keys.Select(UriToPath).Where(p => p != null).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
		var edits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		try
		{
			foreach (var change in changes)
			{
				if (UriToPath((string)change?["uri"]) is not { } path)
				{
					return false;
				}

				if (IsEditorConfigFile(path))
				{
					continue;
				}

				if (!ws.IsSourcePath(path) || open.Contains(Path.GetFullPath(path)))
				{
					continue;
				}

				var prior = ws.FindFile(path);
				if (prior == null && File.Exists(path))
				{
					if (_background == null)
					{
						return false;
					}
					if (ws.AcceptEditorFile(path))
					{
						edits[path] = ws.ReadSource(path);
					}
				}

				if (prior == null)
				{
					continue;
				}

				var text = File.Exists(path) ? ws.ReadSource(path) : null;
				if (text != prior.Text)
				{
					// VSCode normalizes mixed line endings on open. Retain the editor's offsets on close.
					if (text != null && SameEditorLines(text, prior.Text))
					{
						continue;
					}
					edits[path] = text;
				}
			}
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException)
		{
			return false;
		}

		if (edits.Count == 0)
		{
			return true;
		}

		foreach (var (path, text) in edits)
		{
			if (text == null)
			{
				ws.RemoveFile(path);
			}
			else
			{
				ws.AddFile(path, text);
			}
		}

		ws.AnalyzeFiles(edits.Keys);
		foreach (var path in edits.Keys)
		{
			QueueDiagnostic(PathToUri(path));
		}

		_service.RebuildIndex();
		_renameOffer = null;
		if (_pullDiagnostics)
		{
			await RefreshPull();
		}

		return true;
	}

	private async Task HandleNotification(RpcMessage msg)
	{
		switch (msg.Method)
		{
			case "luaAnalyzer/startDiagnostics":
				if (_background == null && !_standardPush)
				{
					StartDiagnostics();
				}
				break;
			case "initialized":
				if (!_initialized)
				{
					_initialized = true;
					await RegisterProtoAsync();
					var deferred = _startupFolders != null;
					if (deferred)
					{
						await StartEditorAsync();
					}

					if (_standardPush && _background == null)
					{
						StartDiagnostics();
					}
					await PrepareProgress();
					if (!deferred)
					{
						await RequestConfigurationAsync();
					}
				}

				await RegisterWatchersAsync();
				break;
			case "workspace/didChangeWorkspaceFolders":
				var folders = _projects.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
				foreach (var change in new[] { "removed", "added", })
				{
					if (msg.Params?["event"]?[change] is JsonArray entries)
					{
						foreach (var entry in entries)
						{
							if (UriToPath(entry?["uri"]?.GetValue<string>()) is { } path)
							{
								if (change == "removed")
								{
									folders.Remove(Folder(path));
								}
								else
								{
									folders.Add(Folder(path));
								}
							}
						}
					}
				}

				if (_clientId == "vscode" && folders.SetEquals(_projects.Keys))
				{
					break;
				}

				await ReloadAsync(folders: folders);
				await RequestConfigurationAsync();
				break;
			case "workspace/didChangeConfiguration":
				if (_clientId == "vscode" && _projects.Keys.Any(Directory.Exists))
				{
					break;
				}

				_pendingConfiguration = null;
				var settings = msg.Params?["settings"] as JsonObject;
				if (_pullConfiguration && settings is null or { Count: 0, })
				{
					await RequestConfigurationAsync();
				}
				else
				{
					await ReloadAsync(settings?["emmylua"] as JsonObject ?? settings?["Lua"] as JsonObject ?? settings);
				}

				break;
			case "workspace/didChangeWatchedFiles":
				if (msg.Params?["changes"] is JsonArray { Count: > 0 } batch)
				{
					var count = 0;
					foreach (var item in batch)
					{
						if (ProtoPath((string)item?["uri"]) is { } changedProto)
						{
							_proto.Invalidate(changedProto);
							count++;
						}
					}
					if (count == batch.Count)
					{
						break;
					}
				}
				if (msg.Params?["changes"] is JsonArray { Count: > 0, } changes &&
					(_clientId != "vscode" || changes.Any(change => !IsEditorConfigFile(UriToPath((string)change?["uri"])))) &&
					!await ApplyEditorChanges(changes))
				{
					await ReloadAsync();
				}

				break;
			case "workspace/didRenameFiles":
				if (msg.Params?["files"] is JsonArray { Count: > 0, } files)
				{
					await FilesRenamed(files);
				}

				break;
			case "textDocument/didSave":
				if (msg.Params?["textDocument"] is JsonObject saved && IsString(saved["uri"], out var savedUri) && _openDocs.ContainsKey(savedUri) && ProtoPath(savedUri) == null)
				{
					if (UriToPath(savedUri) is { } savedPath && ServiceFor(savedUri) is { } owner && owner.Workspace.LargeEditorWorkspace)
					{
						if (_background == null)
						{
							owner.UpdateDocument(savedPath, _openDocs[savedUri]);
						}
					}

					await ChangedAsync(savedUri, false, true);
				}

				break;
			case "textDocument/didOpen":
			case "textDocument/didChange":
				if (msg.Params?["textDocument"] is not JsonObject document || !IsString(document["uri"], out var changed) || string.IsNullOrWhiteSpace(changed))
				{
					break;
				}

				var opening = msg.Method == "textDocument/didOpen";
				if (opening)
				{
					if (!IsString(document["text"], out _))
					{
						break;
					}

					DidOpen(msg.Params);
				}
				else if (!DidChange(msg.Params))
				{
					break;
				}

				_renameOffer = null;
				if (ProtoPath(changed) == null)
				{
					await ChangedAsync(changed, opening);
				}
				break;
			case "textDocument/didClose":
				if (msg.Params?["textDocument"] is not JsonObject closing || !IsString(closing["uri"], out var closed) || !_openDocs.ContainsKey(closed))
				{
					break;
				}

				DidClose(msg.Params);
				if (ProtoPath(closed) is { } proto)
				{
					_proto.Invalidate(proto, true);
					break;
				}
				_due.Remove(closed);
				if (_background == null)
				{
					await PublishDiagnosticsAsync(closed, true);
				}
				else
				{
					QueueDiagnostic(closed);
				}
				if (await ApplyEditorChanges(new(new JsonObject { ["uri"] = closed, })))
				{
					break;
				}

				await ReloadAsync();
				break;
			case "exit":
				_shutdown = true;
				break;
		}
	}

	private string _hoverFormat = "markdown", _completionFormat = "plaintext";

	private static string PreferredFormat(JsonNode formats, string fallback)
	{
		if (formats is JsonArray choices)
		{
			foreach (var choice in choices)
			{
				if (IsString(choice, out var value) && value is "markdown" or "plaintext")
				{
					return value;
				}
			}
		}

		return fallback;
	}

	public   bool                  LoadStandardLibrary { get; init; } = true;
	internal StandardDocumentation StandardDocs        { get; init; }
	public   string                Editor              { get; init; }
	private  string                _clientId;

	private static string IdentifyClient(string name)
	{
		return name switch
		{
			"Neovim" or "coc.nvim"                                                                                                                 => "neovim",
			"Cursor" or "Windsurf" or "Trae" or "Qoder"                                                                                            => "vscode",
			null                                                                                                                                   => "other",
			_ when new[] { "Visual Studio Code", "Code - OSS", "VSCodium", "Antigravity", }.Any(name.Contains)                                     => "vscode",
			_ when new[] { "IntelliJ", "JetBrains", "IDEA", "PyCharm", "CLion", "GoLand", "Rider", "Fleet", "Android Studio", }.Any(name.Contains) => "intellij",
			_ when name.Contains("Zed")                                                                                                            => "zed",
			_                                                                                                                                      => "other",
		};
	}

	private string _locale;

	private string StandardNote(LuaType type, string name, string format, LanguageService service)
	{
		if (type is not FunctionType || !StdLib.IsStandardSignature(type))
		{
			return null;
		}

		var note = (StandardDocs ?? StandardDocumentation.Builtin).ForSignature(type, name, _locale, service.Workspace.Config.RuntimeVersion);
		return note == null ? null : RenderDescription(note, format);
	}

	private JsonNode Initialize(JsonNode @params)
	{
		_applyEdits = @params?["capabilities"]?["workspace"]?["applyEdit"]?.GetValue<bool>() == true;
		_structure = @params?["capabilities"]?["experimental"] is JsonObject experimental && experimental["luaAnalyzerStructure"]?.GetValue<bool>() == true;
		_clientId   = Editor ?? IdentifyClient(@params?["clientInfo"]?["name"]?.GetValue<string>());
		_locale     = @params?["locale"]?.GetValue<string>();
		var client = @params?["capabilities"]?["textDocument"];
		_pullDiagnostics    = client?["diagnostic"] is JsonObject;
		_refreshDiagnostics = @params?["capabilities"]?["workspace"]?["diagnostics"]?["refreshSupport"]?.GetValue<bool>() == true;
		_definitionLinks    = client?["definition"]?["linkSupport"]?.GetValue<bool>() == true;
		_parameterOffsets   = client?["signatureHelp"]?["signatureInformation"]?["parameterInformation"]?["labelOffsetSupport"]?.GetValue<bool>() == true;
		_diagnosticVersions = client?["publishDiagnostics"]?["versionSupport"]?.GetValue<bool>() == true;
		_snippetSupport     = client?["completion"]?["completionItem"]?["snippetSupport"]?.GetValue<bool>() == true;
		_hoverFormat        = PreferredFormat(client?["hover"]?["contentFormat"],                                        "markdown");
		_completionFormat   = PreferredFormat(client?["completion"]?["completionItem"]?["documentationFormat"],          "plaintext");
		_signatureFormat    = PreferredFormat(client?["signatureHelp"]?["signatureInformation"]?["documentationFormat"], "plaintext");
		var init      = @params.Deserialize<InitializeParams>(LspJson.Options) ?? new InitializeParams();
		var folderUri = init.WorkspaceFolders?.FirstOrDefault()?.Uri;
		var root = UriToPath(init.RootUri)
			?? init.RootPath
			?? UriToPath(folderUri)
			?? Directory.GetCurrentDirectory();
		if (@params != null)
		{
			_workProgress      = @params["capabilities"]?["window"]?["workDoneProgress"]?.GetValue<bool>() == true;
			_progressToken     = null;
			_pendingProgress   = null;
			_pullConfiguration = _clientId != "vscode" && @params["capabilities"]?["workspace"]?["configuration"]?.GetValue<bool>() == true;
			_protoCapabilities = @params["capabilities"]?["textDocument"];
			_dynamicWatch      = @params["capabilities"]?["workspace"]?["didChangeWatchedFiles"]?["dynamicRegistration"]?.GetValue<bool>() == true;
			var roots = init.WorkspaceFolders?.Select(f => UriToPath(f.Uri)).Where(p => p != null).Select(Folder).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? new(StringComparer.OrdinalIgnoreCase);
			if (roots.Count == 0)
			{
				roots.Add(Folder(root));
			}

			_startupFolders = _workProgress && _clientId == "vscode" ? roots : null;
			_projects       = _startupFolders == null ? BuildProjects(roots, _settings, true) : new(StringComparer.OrdinalIgnoreCase);
			_service        = _projects.Values.FirstOrDefault();
			if (_startupFolders != null && @params["workDoneToken"] is JsonValue supplied &&
				(supplied.TryGetValue<string>(out _) || supplied.TryGetValue<int>(out _)))
			{
				LoadStartup(supplied.DeepClone());
			}
		}

		_tokenSnapshots.Clear();
		_deltaSupport = client?["semanticTokens"]?["requests"]?["full"] is JsonObject full && full["delta"]?.GetValue<bool>() == true;
		var response = JsonNode.Parse("""
            {
              "capabilities": {
                "positionEncoding": "utf-16",
                "workspace": { "workspaceFolders": { "supported": true, "changeNotifications": true },
                  "fileOperations": { "didRename": { "filters": [{ "scheme":"file", "pattern":{"glob":"**/*","options":{"ignoreCase":true}} }] } } },
                "textDocumentSync": { "openClose": true, "change": 2, "save": { "includeText": false } },
                "completionProvider": { "resolveProvider": true, "triggerCharacters": [".", ":", "(", "[", "\"", "'", " ", "@", "\\", "/", "|", "#", "?"] },
                "hoverProvider": true,
                "definitionProvider": true,
                "codeLensProvider": { "resolveProvider": true },
                "callHierarchyProvider": true,
                "inlineValueProvider": true,
                "documentFormattingProvider": true,
                "documentRangeFormattingProvider": true,
                "documentOnTypeFormattingProvider": { "firstTriggerCharacter": "\n" },
                "implementationProvider": true,
                "referencesProvider": true,
                "documentHighlightProvider": true,
                "selectionRangeProvider": true,
                "foldingRangeProvider": true,
                "renameProvider": { "prepareProvider": true },
                "documentSymbolProvider": true,
                "workspaceSymbolProvider": true,
                "executeCommandProvider": { "commands": ["emmy.add.doctag", "emmy.disable.code", "emmy.auto.require", "emmy.fix.format"] },
                "diagnosticProvider": { "identifier": "EmmyLua", "interFileDependencies": true, "workspaceDiagnostics": true },
                "documentLinkProvider": { "resolveProvider": true },
                "colorProvider": true,
                "codeActionProvider": true,
                "inlayHintProvider": { "resolveProvider": true },
                "signatureHelpProvider": { "triggerCharacters": ["(", ","], "retriggerCharacters": ["(", ","] },
                "semanticTokensProvider": {
                  "legend": {
                    "tokenTypes": ["namespace","class","enum","interface","type","parameter","variable","property","function","keyword","comment","string","number","operator","macro","method","enumMember"],
                    "tokenModifiers": ["declaration","definition","readonly","static","deprecated","defaultLibrary","documentation"]
                  },
                  "full": true,
                  "range": true
                }
              },
              "serverInfo": { "name": "emmylua-cs", "version": "0.2.0" }
            }
            """)!;
		_standardPush = _clientId == "vscode" && (_pullDiagnostics || client?["publishDiagnostics"] is JsonObject) &&
			(_startupFolders != null || _service?.Workspace.LargeEditorWorkspace == true);
		if (_standardPush)
		{
			response["capabilities"].AsObject().Remove("diagnosticProvider");
			_pullDiagnostics = false;
		}
		if (_deltaSupport)
		{
			response["capabilities"]["semanticTokensProvider"]["full"] = new JsonObject { ["delta"] = true, };
		}

		return response;
	}

	private JsonNode Completion(JsonNode @params)
	{
		var p = @params.Deserialize<CompletionParams>(LspJson.Options);
		if (p is null || _service is null)
		{
			return EmptyCompletion();
		}

		var (text, path) = Doc(p.TextDocument.Uri);
		var offset  = ToOffset(text, p.Position);
		var service = ServiceFor(p.TextDocument.Uri) ?? _service;
		if (!service.Workspace.Config.CompletionEnabled)
		{
			return EmptyCompletion();
		}

		var items  = service.CompleteInText(text, offset, path);
		var source = path == null ? null : service.Workspace.FindFile(path);
		var trigger = source?.Model.SyntaxTree.Root.DescendantsAndSelf()
							.Where(n => n.SyntaxKind == LuaSyntaxKind.NameExpr).Select(n => n.FirstToken(LuaTokenKind.TkName))
							.FirstOrDefault(t => t != null && t.Start < offset && offset <= t.End);
		var inName     = trigger != null;
		var candidates = items.Where(i => !inName || i.Kind != CompletionItemKind.Module).ToArray();
		var list       = new CompletionListDto { Items = candidates.Select(ToDto).ToList(), };
		var response   = JsonSerializer.SerializeToNode(list, LspJson.Options);
		if (_snippetSupport && source != null && TryArrayAppend(source, service.Workspace, offset) is { } append)
		{
			response["items"] = new JsonArray(append);
			return response;
		}

		if (_snippetSupport)
		{
			FillSnippets(response["items"].AsArray(), candidates, service.Workspace.Config, text, offset);
		}

		if (source?.Model != null && @params["context"]?["triggerKind"] is JsonValue triggerValue && triggerValue.TryGetValue<int>(out var kind))
		{
			CompleteContext(service, source, offset, response["items"].AsArray(), candidates, kind);
		}

		foreach (var entry in response["items"].AsArray())
		{
			entry["data"] = new JsonObject { ["uri"] = p.TextDocument.Uri, ["offset"] = offset, };
		}

		if (_snippetSupport && source != null)
		{
			AddPostfix(response["items"].AsArray(), source, offset, service.Workspace.Config.Postfix);
		}

		if (inName && service.Workspace.Config.AutoRequire)
		{
			AddImports(response["items"].AsArray(), service.Workspace, source, p.TextDocument.Uri, offset, trigger);
		}

		return response;
	}

	private JsonNode ResolveCompletion(JsonNode request)
	{
		var item = request.DeepClone();
		if (item["data"]?["uri"]?.GetValue<string>() is not string uri || ServiceFor(uri) is not { } service ||
			item["data"]?["offset"]?.GetValue<int>() is not int offset || item["label"]?.GetValue<string>() is not string label)
		{
			return item;
		}

		var path = UriToPath(uri);
		if (path == null || service.Workspace.FindFile(path)?.Model is not { } model)
		{
			return item;
		}

		var text = model.SyntaxTree.Root.GetText();
		if (offset < 0 || offset > text.Length)
		{
			return item;
		}

		if (item["data"]["module"] is JsonValue module)
		{
			return ResolveImport(item.AsObject(), service.Workspace, uri, text, offset, label, module.GetValue<string>());
		}

		var candidate = service.CompleteInText(text, offset, path).FirstOrDefault(c => c.Label == label);
		var prefix    = text[(text[..offset].LastIndexOf('\n') + 1)..offset].TrimStart();
		var note = prefix.StartsWith("---", StringComparison.Ordinal) && prefix[3..].TrimStart().StartsWith('@') && !prefix.TrimEnd().Split('@').Last().Any(char.IsWhiteSpace)
			? ToolLocales.Lookup("tags", label.TrimStart('@'), _locale)
			: candidate?.Kind == CompletionItemKind.Keyword || item["kind"]?.ToString() == "14"
				? ToolLocales.Lookup("keywords", label, _locale)
				: null;
		if (note != null)
		{
			item["documentation"] = new JsonObject { ["kind"] = _completionFormat, ["value"] = note, };
			return item;
		}

		if (_clientId == "vscode" && ResolveRichCompletion(service, model, text, offset, item.AsObject(), label, candidate))
		{
			return item;
		}

		if (candidate == null)
		{
			return item;
		}

		var signature = candidate.Type?.DisplayName ?? candidate.Detail;
		if (signature == null)
		{
			return item;
		}

		item["detail"] = signature;
		var documentation = CompletionSignature(label, candidate.Type, signature);
		var memberDocs    = candidate.Type is FunctionType ? MemberDocumentation(service.Workspace, model, offset, label, _completionFormat) : null;
		// Keep overloaded builtins as a compact signature list. Hover still shows the full note.
		if (candidate.Type is FunctionType { Overloads.Count: 0, })
		{
			memberDocs ??= StandardNote(candidate.Type, label, _completionFormat, service);
		}

		documentation         = memberDocs != null ? documentation + "\n\n" + memberDocs : WithDocumentation(documentation, _completionFormat, text, path, candidate.FilePath, candidate.Range);
		item["documentation"] = new JsonObject { ["kind"] = _completionFormat, ["value"] = documentation, };
		return item;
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
		var loc    = _service.GotoDefinitionInText(text, offset, path);
		if (path != null && DefinitionOrigins(_service.Workspace.FindFile(path), offset, loc) is { } origins)
		{
			return origins;
		}

		if (loc is null)
		{
			var members = _service.MemberDefinitionsInText(text, offset, path);
			if (members.Count < 2)
			{
				return null;
			}

			return JsonSerializer.SerializeToNode(members.Select(m => new LocationDto
			{
				Uri   = PathToUri(m.FilePath),
				Range = ToRange(FileText(m.FilePath, text, path), m.Range),
			}).ToArray(), LspJson.Options);
		}

		if (string.IsNullOrEmpty(loc.FilePath))
		{
			return null;
		}

		var locText = FileText(loc.FilePath, text, path);
		var dto = new LocationDto
		{
			Uri   = PathToUri(loc.FilePath),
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

		var (text, path) = Doc(p.TextDocument.Uri);
		var offset  = ToOffset(text, p.Position);
		var service = ServiceFor(p.TextDocument.Uri) ?? _service;
		var hover = path != null && service.Workspace.FindFile(path)?.Text == text
			? service.Hover(path, offset)
			: service.HoverInText(text, offset);
		if (hover is null)
		{
			if (path != null && service.Workspace.FindFile(path)?.Model?.SyntaxTree.Root.Descendants().FirstOrDefault(n => n.SyntaxKind == LuaSyntaxKind.LiteralExpr && n.Parent?.SyntaxKind == LuaSyntaxKind.IndexExpr && n.Start <= offset && offset <= n.End) is { } literal)
			{
				return JsonSerializer.SerializeToNode(new HoverDto { Contents = new() { Kind = _hoverFormat, Value = literal.GetText(), }, }, LspJson.Options);
			}

			return null;
		}

		var scalar = service.Workspace.LargeEditorWorkspace && path != null && service.Workspace.FindFile(path) is { } document && document.Text == text
			? ScalarHover(service.Workspace, document, offset, hover)
			: null;
		var contents = scalar == null ? hover.Contents : "```lua\n" + scalar + "\n```";
		const string prefix   = "```lua\n", suffix = "\n```";
		if (_hoverFormat == "plaintext" && contents.StartsWith(prefix, StringComparison.Ordinal) && contents.EndsWith(suffix, StringComparison.Ordinal))
		{
			contents = contents[prefix.Length..^suffix.Length];
		}

		var memberDocs = hover.Type is FunctionType && path != null && service.Workspace.FindFile(path) is { } source && source.Text == text
			? MemberDocumentation(service.Workspace, source.Model, offset, hover.Name, _hoverFormat)
			: null;
		memberDocs ??= StandardNote(hover.Type, hover.Name, _hoverFormat, service);
		if (memberDocs != null)
		{
			contents += "\n\n" + memberDocs;
		}
		else if (hover.Location is { } location)
		{
			contents = WithDocumentation(contents, _hoverFormat, text, path, location.FilePath, location.Range);
		}

		if (scalar == null && _hoverFormat == "markdown" && path != null && service.Workspace.FindFile(path) is { Model: not null, } current && current.Text == text)
		{
			contents = PresentHover(service, current, offset, hover, contents);
		}

		var dto = new HoverDto
		{
			Contents = new() { Kind = _hoverFormat, Value = contents, },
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

		var (text, path) = Doc(p.TextDocument.Uri);
		var offset  = ToOffset(text, p.Position);
		var service = ServiceFor(p.TextDocument.Uri) ?? _service;
		var help = path != null && service.Workspace.FindFile(path)?.Text == text
			? service.SignatureHelp(path, offset)
			: service.SignatureHelpInText(text, offset);
		if (help is null)
		{
			return null;
		}

		var docs = SignatureDocs(help);
		var dto = new SignatureHelpDto
		{
			ActiveParameter = help.ActiveParameter,
			ActiveSignature = help.ActiveSignature,
			Signatures = help.Candidates.DefaultIfEmpty(help).Select((candidate, index) => new SignatureInformationDto
			{
				Label         = help.Callee != null && candidate.Label.StartsWith("fun(", StringComparison.Ordinal) ? help.Callee + candidate.Label[3..] : candidate.Label,
				Documentation = docs.ForCandidate(index, help.Candidates.Count),
				Parameters = candidate.Parameters.Select(x => new ParameterInformationDto
				{
					Label         = x.Label,
					Documentation = docs.Parameters.GetValueOrDefault(x.Name ?? "") ?? x.Documentation,
				}).ToList(),
			}).ToList(),
		};
		var result = JsonSerializer.SerializeToNode(dto, LspJson.Options);
		foreach (var signature in result["signatures"].AsArray())
		{
			var parameters = signature["parameters"].AsArray();
			signature["activeParameter"] = Math.Min(help.ActiveParameter, Math.Max(0, parameters.Count - 1));
			if (help.ProtectedCallback is { } callback && parameters.Count > 0 && (string)parameters[0]["label"] == "f: function")
			{
				parameters[0]["label"] = "f: " + (callback.Async ? "" : "sync ") + callback.DisplayName;
				var returns = callback.Returns.Count == 0 ? "" : ", " + string.Join(", ", callback.Returns.Select(t => t.DisplayName));
				signature["label"] = "pcall(" + string.Join(", ", parameters.Select(x => (string)x["label"])) + "): (true|false)" + returns;
			}
		}

		if (_parameterOffsets)
		{
			foreach (var signature in result["signatures"].AsArray())
			{
				var label  = (string)signature["label"];
				var cursor = label.IndexOf('(') + 1;
				foreach (var parameter in signature["parameters"].AsArray())
				{
					var part = (string)parameter["label"];
					if (string.IsNullOrEmpty(part))
					{
						continue;
					}

					var start = label.IndexOf(part, cursor, StringComparison.Ordinal);
					if (start < 0)
					{
						continue;
					}

					cursor             = start + part.Length;
					parameter["label"] = new JsonArray(start, cursor);
				}
			}
		}

		return result;
	}

	private JsonNode DefinitionResult(JsonNode result)
	{
		if (!_definitionLinks || result == null)
		{
			return result;
		}

		var links = new JsonArray();
		foreach (var location in result as JsonArray ?? new JsonArray(result))
		{
			links.Add(new JsonObject { ["targetUri"] = location["uri"].DeepClone(), ["targetRange"] = location["range"].DeepClone(), ["targetSelectionRange"] = location["range"].DeepClone(), });
		}

		return links;
	}

	private JsonNode Highlights(JsonNode args)
	{
		var p = args.Deserialize<TextDocumentPositionParams>(LspJson.Options);
		var (text, path) = Doc(p.TextDocument.Uri);
		var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
		var ranges = _service.FindDocumentReferences(text, ToOffset(text, p.Position), path)
							 .Where(r => string.IsNullOrEmpty(r.FilePath) || string.Equals(r.FilePath.Replace('\\', '/'), path.Replace('\\', '/'), comparison))
							 .Select(r => r.Range).Distinct().OrderBy(r => r.Start);
		return JsonSerializer.SerializeToNode(ranges.Select(r => new { range = ToRange(text, r), kind = 1, }), LspJson.Options);
	}

	private JsonNode SyntaxRanges(JsonNode args, bool selection)
	{
		var (text, path) = Doc(args["textDocument"]["uri"].GetValue<string>());
		var file = _service.Workspace.FindFile(path);
		var cached = file != null && file.Text == text && (!file.CompactData || file.HasDetails);
		var root = cached ? file.Model.SyntaxTree.Root : LuaParser.Parse(text, _service.Workspace.ParserConfig).Root;
		var lines = cached ? file.Lines : LineIndex.Parse(text);
		var result = new JsonArray();
		if (selection)
		{
			foreach (var pos in args["positions"].Deserialize<Position[]>(LspJson.Options))
			{
				var           offset   = lines.GetOffset(pos.Line, pos.Character, text);
				JsonNode      parent   = null;
				SourceRange?  previous = null;
				SyntaxElement current  = root;
				while (current != null)
				{
					if (!current.Range.Equals(previous))
					{
						var item = new JsonObject { ["range"] = JsonSerializer.SerializeToNode(ToRange(text, current.Range), LspJson.Options), };
						if (parent != null)
						{
							item["parent"] = parent;
						}

						parent   = item;
						previous = current.Range;
					}

					current = (current as SyntaxNode)?.Children.FirstOrDefault(c => c.Start <= offset && offset < c.End);
				}

				result.Add(parent);
			}

			return result;
		}

		var seen    = new HashSet<(int, int)>();
		var regions = new Stack<int>();
		foreach (var marker in root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.Comment).SelectMany(n => n.ChildTokens()))
		{
			if (marker.TokenKind == LuaTokenKind.TkDocRegion)
			{
				regions.Push(marker.Start);
			}
			else if (marker.TokenKind == LuaTokenKind.TkDocEndRegion && regions.TryPop(out var at) &&
				lines.GetLineCol(at, text) is { } first && lines.GetLineCol(marker.End, text) is { } lastMarker &&
				lastMarker.Line > first.Line && seen.Add((first.Line, lastMarker.Line)))
			{
				result.Add(new JsonObject
				{
					["startLine"] = first.Line, ["startCharacter"]    = first.Col,
					["endLine"]   = lastMarker.Line, ["endCharacter"] = lastMarker.Col, ["kind"] = "region", ["collapsedText"] = "region",
				});
			}
		}

		foreach (var n in root.DescendantsAndSelf())
		{
			if (n.SyntaxKind is not (LuaSyntaxKind.ClosureExpr or LuaSyntaxKind.IfStat or LuaSyntaxKind.ForStat
									 or LuaSyntaxKind.ForRangeStat or LuaSyntaxKind.WhileStat or LuaSyntaxKind.DoStat or LuaSyntaxKind.RepeatStat
									 or LuaSyntaxKind.TableArrayExpr or LuaSyntaxKind.TableObjectExpr or LuaSyntaxKind.TableEmptyExpr or LuaSyntaxKind.Comment))
			{
				continue;
			}

			var start = lines.GetLineCol(n.Start, text);
			var last  = Math.Min(n.End, text.Length);
			while (last > n.Start && char.IsWhiteSpace(text[last - 1]))
			{
				last--;
			}

			var end = lines.GetLineCol(last, text);
			if (start is not { } a || end is not { } b || b.Line <= a.Line || !seen.Add((a.Line, b.Line)))
			{
				continue;
			}

			var fold = new JsonObject { ["startLine"] = a.Line, ["endLine"] = b.Line, };
			if (_clientId == "intellij")
			{
				fold["startCharacter"] = a.Col + 1;
				fold["endCharacter"]   = b.Col;
			}

			if (n.SyntaxKind == LuaSyntaxKind.Comment)
			{
				fold["kind"] = "comment";
			}

			result.Add(fold);
		}

		return result;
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
		var refs   = _service.FindReferencesInText(text, offset, path);
		if (path != null)
		{
			refs = ExportReferences(_service.Workspace.FindFile(path), offset, refs);
		}

		if (@params["context"]?["includeDeclaration"]?.GetValue<bool>() == false)
		{
			if (refs.Any(r => r.IsDeclaration))
			{
				refs = refs.Where(r => !r.IsDeclaration).ToArray();
			}
			else if (_service.GotoDefinitionInText(text, offset, path) is { } definition)
			{
				refs = refs.Where(r => !r.Range.Equals(definition.Range) ||
					!string.Equals(r.FilePath, definition.FilePath, StringComparison.OrdinalIgnoreCase)).ToArray();
			}
		}

		var dtos = refs.Select(r =>
		{
			var locText = FileText(r.FilePath, text, path);
			return new LocationDto
			{
				Uri   = PathToUri(string.IsNullOrEmpty(r.FilePath) ? path : r.FilePath),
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
		var edit   = _service.RenameInText(text, offset, p.NewName, path);
		if (edit is null)
		{
			return null;
		}

		var dto = new WorkspaceEditDto();
		foreach (var (file, changes) in edit.Changes)
		{
			var uri     = PathToUri(string.IsNullOrEmpty(file) ? path : file);
			var locText = FileText(string.IsNullOrEmpty(file) ? path : file, text, path);
			dto.Changes[uri] = changes.Select(c => new TextEditDto
			{
				Range   = ToRange(locText, c.Range),
				NewText = c.NewText,
			}).ToList();
		}

		return JsonSerializer.SerializeToNode(dto, LspJson.Options);
	}

	private bool _deltaSupport;

	private sealed record TokenSnapshot(string Id, List<int> Data);

	private readonly Dictionary<string, TokenSnapshot> _tokenSnapshots = new(StringComparer.Ordinal);

	private JsonNode TokenResponse(string uri, List<int> data, string previous)
	{
		_tokenSnapshots.TryGetValue(uri, out var baseline);
		var      resultId = Guid.NewGuid().ToString("N");
		JsonNode response;
		if (baseline != null && baseline.Id == previous)
		{
			// Compare encoded tuples: changing one line also affects the next relative position.
			var old   = baseline.Data;
			int start = 0, oldEnd = old.Count, newEnd = data.Count;

			bool Same(int a, int b)
			{
				_requestToken.ThrowIfCancellationRequested();
				for (var k = 0; k < 5; k++)

				{
					if (old[a + k] != data[b + k])

					{
						return false;
					}
				}

				return true;
			}

			while (start < oldEnd && start < newEnd && Same(start, start))
			{
				start += 5;
			}

			while (oldEnd > start && newEnd > start && Same(oldEnd - 5, newEnd - 5))
			{
				oldEnd -= 5;
				newEnd -= 5;
			}

			var edits = new JsonArray();
			if (oldEnd != start || newEnd != start)
			{
				edits.Add(JsonSerializer.SerializeToNode(new { start, deleteCount = oldEnd - start, data = data.GetRange(start, newEnd - start), }, LspJson.Options));
			}

			response = new JsonObject { ["resultId"] = resultId, ["edits"] = edits, };
		}
		else
		{
			response = JsonSerializer.SerializeToNode(new { resultId, data, }, LspJson.Options);
		}

		_requestToken.ThrowIfCancellationRequested();
		if (baseline == null && _tokenSnapshots.Count >= 128)
		{
			_tokenSnapshots.Remove(_tokenSnapshots.Keys.First());
		}

		_tokenSnapshots[uri] = new(resultId, data);
		return response;
	}

	private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SemanticModel, List<int>> _encodedColors = new();

	private JsonNode SemanticTokens(JsonNode @params, bool rangeOnly = false, bool delta = false)
	{
		if (@params is not JsonObject obj || obj["textDocument"] is not JsonObject doc || doc["uri"] is not JsonValue uri || !uri.TryGetValue<string>(out var id) || string.IsNullOrWhiteSpace(id))
		{
			throw new JsonException();
		}

		string previous = null;
		if (delta && (obj["previousResultId"] is not JsonValue value || !value.TryGetValue<string>(out previous)))
		{
			throw new JsonException();
		}

		var p = @params.Deserialize<SemanticTokensParams>(LspJson.Options);
		if (p is null || _service is null)
		{
			return JsonSerializer.SerializeToNode(new SemanticTokensDto(), LspJson.Options);
		}

		var (text, path) = Doc(p.TextDocument.Uri);
		var service = ServiceFor(p.TextDocument.Uri) ?? _service;
		if (!rangeOnly && service.Workspace.LargeEditorWorkspace && path != null &&
			service.Workspace.FindFile(path) is { HasDetails: true } file && file.Text == text)
		{
			var encoded = _encodedColors.GetValue(file.Model, _ => EncodeTokens(text, service.SemanticTokens(path, _requestToken)));
			return _deltaSupport || delta ? TokenResponse(id, encoded, previous)
				: JsonSerializer.SerializeToNode(new SemanticTokensDto { Data = encoded, }, LspJson.Options);
		}

		var tokens = path != null && service.Workspace.FindFile(path)?.Text == text
			? service.SemanticTokens(path, _requestToken)
			: service.SemanticTokensInText(text, _requestToken);
		int from = 0, to = text.Length;
		if (rangeOnly)
		{
			Position ReadPoint(string key)
			{
				if (@params["range"] is not JsonObject range || range[key] is not JsonObject point ||
					point["line"] is not JsonValue l || !l.TryGetValue<int>(out var line) || line < 0 ||
					point["character"] is not JsonValue c || !c.TryGetValue<int>(out var column) || column < 0)
				{
					throw new JsonException();
				}

				return new() { Line = line, Character = column, };
			}

			var start  = ReadPoint("start");
			var finish = ReadPoint("end");
			if ((start.Line, start.Character).CompareTo((finish.Line, finish.Character)) > 0)
			{
				throw new JsonException();
			}

			from = ToOffset(text, start);
			to   = ToOffset(text, finish);
		}

		var data = EncodeTokens(text, tokens, from, to);
		if (!rangeOnly && (_deltaSupport || delta))
		{
			return TokenResponse(id, data, previous);
		}

		return JsonSerializer.SerializeToNode(new SemanticTokensDto { Data = data, }, LspJson.Options);
	}

	private JsonNode DocumentColors(JsonNode parameters)
	{
		var results = new JsonArray();
		if (_service == null || parameters?["textDocument"]?["uri"]?.GetValue<string>() is not string uri)
		{
			return results;
		}

		var (text, path) = Doc(uri);
		var root = _service.Workspace.SyntaxRoot(path, text);
		foreach (var token in root.DescendantsAndSelf().SelectMany(n => n.ChildTokens()).Where(t => t.TokenKind is LuaTokenKind.TkString or LuaTokenKind.TkLongString).OrderBy(t => t.Start))
		{
			var s = token.Text;
			for (var i = 0; i < s.Length;)
			{
				if (!char.IsAsciiHexDigit(s[i]) || (i > 0 && char.IsAsciiLetterOrDigit(s[i - 1])))
				{
					i++;
					continue;
				}

				var first = i;
				while (i < s.Length && char.IsAsciiHexDigit(s[i]))
				{
					i++;
				}

				if (i - first is not (6 or 8))
				{
					continue;
				}

				double Channel(int offset)
				{
					return Convert.ToByte(s.Substring(first + offset, 2), 16) / 255d;
				}

				var color = new { red = Channel(0), green = Channel(2), blue = Channel(4), alpha = i - first == 8 ? Channel(6) : 1d, };
				var start = first > 0 && s[first - 1] == '#' ? first - 1 : first;
				var range = ToRange(text, new(token.Start + start, i - start));
				results.Add(JsonSerializer.SerializeToNode(new { range, color, }, LspJson.Options));
			}
		}

		return results;
	}

	private JsonNode ColorPresentation(JsonNode parameters)
	{
		if (parameters?["range"]?.Deserialize<Range>(LspJson.Options) is not { } range || parameters["color"] is not JsonObject color ||
			parameters["textDocument"]?["uri"]?.GetValue<string>() is not string uri)
		{
			return new JsonArray();
		}

		var (text, _) = Doc(uri);
		int start = ToOffset(text, range.Start), end = ToOffset(text, range.End);
		if (start < 0 || end > text.Length || end - start is < 6 or > 9)
		{
			return new JsonArray();
		}

		var label = text[start..end];
		var hex   = label.StartsWith('#') ? label[1..] : label;
		if (hex.Length is not (6 or 8) || !hex.All(char.IsAsciiHexDigit))
		{
			return new JsonArray();
		}

		var newText = label.StartsWith('#') ? "#" : "";
		foreach (var name in new[] { "red", "green", "blue", "alpha", }.Take(hex.Length / 2))
		{
			if (color[name] is not JsonValue v || !v.TryGetValue<double>(out var channel) || channel is < 0 or > 1)
			{
				return new JsonArray();
			}

			newText += ((int)Math.Round(channel * 255, MidpointRounding.AwayFromZero)).ToString("X2");
		}

		return JsonSerializer.SerializeToNode(new[] { new { label, textEdit = new { range, newText, }, }, }, LspJson.Options);
	}

	private JsonNode DocumentLinks(JsonNode parameters)
	{
		var links = new JsonArray();
		if (parameters?["textDocument"]?["uri"]?.GetValue<string>() is not string uri || ServiceFor(uri)?.Workspace is not { } workspace)
		{
			return links;
		}

		var (text, path) = Doc(uri);
		var root = workspace.SyntaxRoot(path, text);
		foreach (var node in root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.LiteralExpr))
		{
			var token = node.FirstToken(LuaTokenKind.TkString) ?? node.FirstToken(LuaTokenKind.TkLongString);
			if (token == null)
			{
				continue;
			}

			var    value  = SemanticModel.UnquoteLuaString(token.Text);
			string target = null;
			if (node.Parent?.Parent is { SyntaxKind: LuaSyntaxKind.RequireCallExpr, } call)
			{
				if (SemanticModel.ReadRequireModule(call) == value)
				{
					target = workspace.FindModule(value)?.Path;
				}
			}
			else if (value.IndexOfAny(['/', '\\',]) >= 0 && !value.StartsWith("\\\\") && !value.StartsWith("//"))
			{
				try
				{
					var folder = Path.GetDirectoryName(path);
					if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(folder))
					{
						continue;
					}

					var file = Path.GetFullPath(value, folder);
					if (workspace.FindFile(file) != null || File.Exists(file))
					{
						target = file;
					}
				}
				catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException)
				{
					continue;
				}
			}

			if (target != null)
			{
				links.Add(JsonSerializer.SerializeToNode(new { range = ToRange(text, token.Range), target = PathToUri(target), data = new { uri, name = value, }, }, LspJson.Options));
			}
		}

		var markup       = new DocumentationMarkup(text, _requestToken);
		var descriptions = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.DocDescription).ToArray();
		markup.IndexReferences(text, descriptions);
		foreach (var description in descriptions)

		{
			foreach (var (name, site) in markup.Links(description.GetText(), description.Start))
			{
				string target;
				if (site.Start >= 7 && text.AsSpan(0, site.Start).TrimEnd().EndsWith("{@link", StringComparison.Ordinal) && !name.Contains("://"))
				{
					var reference = name.Replace('#', '.');
					var matches = workspace.Files.SelectMany(file => file.Model.Classes.SelectMany(c =>
																			 c.Fields.Select(f => (Name: c.Name + "." + f.Name, Range: f.Range)).Append((Name: c.Name, Range: c.Range)))
																		 .Concat(file.Model.Aliases.Select(a => (Name: a.Name, Range: a.Range)))
																		 .Concat(file.Model.Enums.Select(e => (Name: e.Name, Range: e.Range)))
																		 .Where(s => s.Name == reference).Select(s => (File: file, Site: s.Range))).Take(2).ToArray();
					if (matches.Length != 1)
					{
						continue;
					}

					var match = matches[0];
					target = PathToUri(match.File.Path) + "#L" + (ToRange(match.File.Text, match.Site).Start.Line + 1);
				}
				else if (Uri.TryCreate(name, UriKind.Absolute, out var url))
				{
					if (url.Scheme is not ("http" or "https") || url.UserInfo.Length != 0)
					{
						continue;
					}

					target = url.AbsoluteUri;
				}
				else
				{
					if (name.StartsWith('/') || name.Contains('\\') || string.IsNullOrEmpty(path))
					{
						continue;
					}

					var split    = name.IndexOf('#');
					var relative = split < 0 ? name : name[..split];
					var fragment = split < 0 ? "" : name[split..];
					if (relative.Length == 0)
					{
						target = uri + fragment;
					}
					else
					{
						try
						{
							var decoded = Uri.UnescapeDataString(relative);
							if (Path.IsPathRooted(decoded) || decoded.Contains(':'))
							{
								continue;
							}

							var file = Path.GetFullPath(decoded, Path.GetDirectoryName(path));
							if (workspace.FindFile(file) == null)
							{
								continue;
							}

							target = PathToUri(file) + fragment;
						}
						catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
						{
							continue;
						}
					}
				}

				links.Add(JsonSerializer.SerializeToNode(new { range = ToRange(text, site), target, data = new { uri, name, markdown = true, }, }, LspJson.Options));
			}
		}

		return links;
	}

	private JsonNode DocumentSymbol(JsonNode @params)
	{
		var p = @params.Deserialize<SemanticTokensParams>(LspJson.Options);
		if (p is null || _service is null)
		{
			return JsonSerializer.SerializeToNode(Array.Empty<DocumentSymbolDto>(), LspJson.Options);
		}

		var (text, path) = Doc(p.TextDocument.Uri);
		if (_service.Workspace.LargeEditorWorkspace && path != null &&
			_service.Workspace.FindFile(path) is { HasDetails: true } file && file.Text == text)
		{
			if (_structure)
			{
				return _outlines.GetValue(file.Model, _ => LuaOutline(file)).DeepClone();
			}
			return _outlines.GetValue(file.Model, _ => JsonSerializer.SerializeToNode(
				_service.DocumentSymbols(path).Select(s => ToDto(s, text)).ToList(), LspJson.Options)).DeepClone();
		}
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

		var uri = p.TextDocument.Uri;
		var (text, path) = Doc(uri);
		var index = path != null && _service.Workspace.FindFile(path) is { } file && file.Text == text ? file.Lines : LineIndex.Parse(text);
		var result = new JsonArray();
		foreach (var hint in DocumentHints(_service, path))
		{
			_requestToken.ThrowIfCancellationRequested();
			if (index.GetLineCol(hint.Offset, text) is not { } lc)
			{
				continue;
			}

			if (@params["range"] != null && (lc.CompareTo((p.Range.Start.Line, p.Range.Start.Character)) < 0 ||
				lc.CompareTo((p.Range.End.Line, p.Range.End.Character)) >= 0))
			{
				continue;
			}

			object label = hint.Location == null ? hint.Label : new[] { new { value = hint.Label, location = hint.Location, }, };
			result.Add(JsonSerializer.SerializeToNode(new
			{
				position    = new { line = lc.Item1, character = lc.Item2, }, label,
				kind        = hint.Kind, paddingRight                                                         = (hint.Kind == 2 && hint.Label.EndsWith(':')) || hint.Label is "new" or "await",
				paddingLeft = (hint.Kind == 2 && !hint.Label.EndsWith(':')) || hint.Label == "override", data = new { uri, offset = hint.Offset, },
			}, LspJson.Options));
		}

		return result;
	}

	private sealed record HintView(int Offset, string Label, int Kind, string Tooltip, object Location = null);

	private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SemanticModel, JsonNode> _outlines = new();
	private sealed record HintSnapshot(object Version, HintView[] Items);
	private readonly System.Runtime.CompilerServices.ConditionalWeakTable<SemanticModel, HintSnapshot> _hintSnapshots = new();

	private IEnumerable<HintView> DocumentHints(LanguageService service, string path)
	{
		var ws = service.Workspace;
		if (!ws.LargeEditorWorkspace || path == null || ws.FindFile(path) is not { HasDetails: true } file)
		{
			return ComputeHints(service, path);
		}
		if (_hintSnapshots.TryGetValue(file.Model, out var cached) && cached.Version == ws.NavigationVersion)
		{
			return cached.Items;
		}
		var hints = ComputeHints(service, path).ToArray();
		_requestToken.ThrowIfCancellationRequested();
		_hintSnapshots.AddOrUpdate(file.Model, new(ws.NavigationVersion, hints));
		return hints;
	}

	private IEnumerable<HintView> ComputeHints(LanguageService service, string path)
	{
		var ws = service.Workspace;
		if (!ws.Config.HintsEnabled)
		{
			yield break;
		}

		if (_clientId == "vscode" && ws.FindFile(path) is { Model: not null, } file)
		{
			foreach (var hint in LinkedHints(service, file))
			{
				yield return hint;
			}
		}
		else

		{
			foreach (var h in service.InlayHints(path).OrderBy(h => h.Offset))

			{
				yield return new(h.Offset, h.Label, h.Kind, h.Tooltip);
			}
		}

		if (!ws.Config.HintsEnabled || !ws.Config.OverrideHint || ws.FindFile(path)?.Model is not { } model)
		{
			yield break;
		}

		foreach (var node in model.SyntaxTree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.FuncStat))
		{
			_requestToken.ThrowIfCancellationRequested();
			if (node.FirstChild(LuaSyntaxKind.IndexExpr) is not { } index || SemanticBuilder.NavigationKey(index) is not { } key ||
				node.FirstChild(LuaSyntaxKind.ClosureExpr)?.FirstChild(LuaSyntaxKind.ParamList)?.FirstToken(LuaTokenKind.TkRightParen) is not { } close)
			{
				continue;
			}

			var site = model.Builder.MethodSites.FirstOrDefault(s => s.Range.Start == key.Start);
			if (site.Class == null || BaseMethod(ws, site.Class, site.Member) is not { } parent)
			{
				continue;
			}

			yield return new(close.End, "override", 1, $"{site.Class}.{site.Member} overrides a base member", new { uri = PathToUri(parent.Path), range = parent.Range, });
		}
	}

	private JsonNode ResolveHint(JsonNode args)
	{
		if (args is not JsonObject item || item["data"] is not JsonObject data || !IsString(data["uri"], out var uri) ||
			data["offset"] is not JsonValue off || !off.TryGetValue<int>(out var offset) ||
			!IsString(item["label"] is JsonArray { Count: 1, } parts ? parts[0]?["value"] : item["label"], out var label))
		{
			throw new JsonException();
		}

		var result = (JsonObject)item.DeepClone();
		result.Remove("tooltip");
		var service = ServiceFor(uri);
		var path    = UriToPath(uri);
		if (service?.Workspace.FindFile(path)?.Model is not { } model)
		{
			return result;
		}

		var text = model.SyntaxTree.Root.GetText();
		if (offset < 0 || offset > text.Length || item["position"]?.Deserialize<Position>(LspJson.Options) is not { } pos || ToOffset(text, pos) != offset)
		{
			return result;
		}

		var hint = DocumentHints(service, path).FirstOrDefault(h => h.Offset == offset && h.Label == label && h.Kind == (int)item["kind"]);
		if (hint != null)
		{
			result["tooltip"] = hint.Tooltip;
		}

		if (result["label"] is JsonArray { Count: 1, } labels && labels[0] is JsonObject part)
		{
			part.Remove("location");
			if (hint?.Location != null)
			{
				part["location"] = JsonSerializer.SerializeToNode(hint.Location, LspJson.Options);
			}
		}

		return result;
	}

	private JsonNode CodeAction(JsonNode @params)
	{
		var p = @params.Deserialize<CodeActionParams>(LspJson.Options);
		if (p is null || _service is null)
		{
			return JsonSerializer.SerializeToNode(Array.Empty<CodeActionDto>(), LspJson.Options);
		}

		var (text, path) = Doc(p.TextDocument.Uri);
		var lines = path != null && _service.Workspace.FindFile(path) is { } file && file.Text == text ? file.Lines : LineIndex.Parse(text);
		int Offset(Position pos) => lines.GetOffset(pos.Line, pos.Character, text);
		var start = Offset(p.Range.Start);
		var end = Offset(p.Range.End);
		var configActions = _clientId != "vscode" || !_projects.Keys.Any(Directory.Exists);
		var diags = p.Context.Diagnostics.Select(d => new
		{
			Code = d.Code ?? "unknown",
			d.Data,
			Range = SourceRange.FromStartEnd(Offset(d.Range.Start), Offset(d.Range.End)),
		});
		var actions = new JsonArray();
		var uri     = p.TextDocument.Uri;
		if (@params["context"]?["only"] is JsonArray { Count: > 0, } only && !only.Any(v => (string)v == "quickfix"))
		{
			return actions;
		}

		void Command(string title, string command, params object[] arguments)
		{
			actions.Add(JsonSerializer.SerializeToNode(new { title, kind = "quickfix", command = new { title, command, arguments, }, }, LspJson.Options));
		}

		foreach (var d in diags.Where(d => d.Range.End >= start && d.Range.Start <= end))
		{
			_requestToken.ThrowIfCancellationRequested();
			var range = SiteRange(lines, text, d.Range);
			var code  = d.Code;
			if (code == "preferred-local-alias" && d.Data is JsonObject data && IsString(data["preferredAlias"], out var alias))

			{
				actions.Add(JsonSerializer.SerializeToNode(new { title = ToolLocales.Action("Replace with local alias '%{name}'", alias, _locale), kind = "quickfix", edit = new { changes = new Dictionary<string, object> { { uri, new[] { new { range, newText = alias, }, } }, }, }, }, LspJson.Options));
			}

			if (DiagnosticCodes.Parse(code) == DiagnosticCode.DuplicateIndex &&
				DuplicateLiteralEdit(_service.Workspace.SyntaxRoot(path, text), text, d.Range) is { } redundant)
			{
				var remove = SiteRange(lines, text, redundant);
				var changes = new Dictionary<string, object> { [uri] = new[] { new { range = remove, newText = "" } } };
				actions.Add(JsonSerializer.SerializeToNode(new { title = "移除重复的相同常量字段", kind = "quickfix", edit = new { changes } }, LspJson.Options));
			}

			if (code == "need-check-nil")
			{
				var at = d.Range.Start;
				if (at < text.Length && text[at] is not (':' or '.' or '['))
				{
					at = d.Range.End;
				}

				var insert = ToRange(text, new(at, 0));
				actions.Add(JsonSerializer.SerializeToNode(new { title = ToolLocales.Lookup("action", "use cast to remove nil", _locale), kind = "quickfix", edit = new { changes = new Dictionary<string, object> { { uri, new[] { new { range = insert, newText = "--[[@cast -?]]", }, } }, }, }, }, LspJson.Options));
			}

			if (code == "unknown-doc-tag")
			{
				var line  = text.LastIndexOf('\n', Math.Max(0, d.Range.Start - 1)) + 1;
				var match = System.Text.RegularExpressions.Regex.Match(text[line..].Split('\n')[0], @"@([\w-]+)");
				if (configActions && match.Success)
				{
					Command("Add @" + match.Groups[1].Value + " to the list of known tags", "emmy.add.doctag", match.Groups[1].Value, uri);
				}
			}

			Command(ToolLocales.Action("Disable current line diagnostic (%{name})",            code, _locale), "emmy.disable.code", "line",    uri, range, code);
			Command(ToolLocales.Action("Disable all diagnostics in current file (%{name})",    code, _locale), "emmy.disable.code", "file",    uri, range, code);
			if (configActions)
			{
				Command(ToolLocales.Action("Disable all diagnostics in current project (%{name})", code, _locale), "emmy.disable.code", "project", uri, range, code);
			}
		}

		return actions;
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
		var loc    = _service.GotoDefinitionInText(text, offset, path);
		if (loc is null)
		{
			return null;
		}

		var selection = _service.FindDocumentReferences(text, offset, path)
								.FirstOrDefault(r => (string.IsNullOrEmpty(r.FilePath) || Workspace.SamePath(r.FilePath, path)) &&
									r.Range.Start <= offset && offset < r.Range.End);
		if (selection == null && ((!string.IsNullOrEmpty(loc.FilePath) && !Workspace.SamePath(loc.FilePath, path)) || offset < loc.Range.Start || offset > loc.Range.End))
		{
			return null;
		}
		return JsonSerializer.SerializeToNode(ToRange(text, selection?.Range ?? loc.Range), LspJson.Options);
	}

	private static DocumentSymbolDto ToDto(DocumentSymbol symbol, string text)
	{
		return new()
		{
			Name           = symbol.Name,
			Kind           = symbol.Kind,
			Range          = ToRange(text, symbol.Range),
			SelectionRange = ToRange(text, symbol.SelectionRange),
			Children       = symbol.Children?.Select(c => ToDto(c, text)).ToList(),
		};
	}

	private static RpcMessage Ok(JsonNode id, JsonNode result)
	{
		return new()
		{
			JsonRpc   = "2.0",
			Id        = id,
			Result    = result ?? JsonValue.Create((object)null),
			HasResult = true,
		};
	}

	private JsonNode Shutdown()
	{
		_background?.Stop();
		_tokenSnapshots.Clear();
		_shutdown = true;
		return JsonValue.Create((string)null);
	}

	private static bool SameEditorLines(string disk, string buffer)
	{
		if (!disk.Contains("\r\n", StringComparison.Ordinal) || disk.Length == buffer.Length)
		{
			return false;
		}
		var newline = buffer.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
		return disk.Replace("\r\n", "", StringComparison.Ordinal).Contains('\n') && disk.ReplaceLineEndings(newline) == buffer;
	}

	private void DidOpen(JsonNode @params)
	{
		var p = @params.Deserialize<DidOpenTextDocumentParams>(LspJson.Options);
		if (p is null)
		{
			return;
		}

		_versions[p.TextDocument.Uri] = p.TextDocument.Version;
		_openDocs[p.TextDocument.Uri] = p.TextDocument.Text;
		var path = UriToPath(p.TextDocument.Uri);
		if (ProtoPath(p.TextDocument.Uri) is { } proto)
		{
			_proto.Update(proto, p.TextDocument.Text);
			return;
		}
		if (path is not null)
		{
			var service = ServiceFor(p.TextDocument.Uri);
			if (_background != null)
			{
				service?.UpdateBuffer(path, p.TextDocument.Text);
				return;
			}
			if (service?.Workspace.FindFile(path) is not { CompactData: false, } existing || existing.Text != p.TextDocument.Text)

			{
				service?.UpdateDocument(path, p.TextDocument.Text);
			}
			else
			{
				service?.Workspace.BindOpenFile(path);
			}
		}
	}

	private bool DidChange(JsonNode @params)
	{
		if (@params?["textDocument"] is not JsonObject doc || !IsString(doc["uri"], out var uri) ||
			doc["version"] is not JsonValue number || !number.TryGetValue<int>(out var version) ||
			!_openDocs.TryGetValue(uri, out var current) || !_versions.TryGetValue(uri, out var previous) ||
			version <= previous || @params["contentChanges"] is not JsonArray { Count: > 0, } changes)
		{
			return false;
		}

		// Each range is relative to the preceding edit. Commit only after the entire batch validates.
		foreach (var item in changes)
		{
			if (item is not JsonObject edit || !IsString(edit["text"], out var replacement))
			{
				return false;
			}

			if (edit["range"] == null)
			{
				current = replacement;
				continue;
			}

			if (edit["range"] is not JsonObject range)
			{
				return false;
			}

			var index = LineIndex.Parse(current);

			bool Offset(JsonNode point, out int offset)
			{
				offset = 0;
				if (point is not JsonObject pos || pos["line"] is not JsonValue l || pos["character"] is not JsonValue c ||
					!l.TryGetValue<int>(out var line) || !c.TryGetValue<int>(out var col) ||
					line < 0 || line >= index.LineCount || col < 0)
				{
					return false;
				}

				offset = index.GetOffset(line, col, current);
				return offset == 0 || offset == current.Length || !char.IsSurrogatePair(current, offset - 1);
			}

			if (!Offset(range["start"], out var start) || !Offset(range["end"], out var end) || start > end)
			{
				return false;
			}

			if (edit["rangeLength"] != null && (edit["rangeLength"] is not JsonValue length || !length.TryGetValue<int>(out var units) || units != end - start))
			{
				return false;
			}

			current = current[..start] + replacement + current[end..];
		}

		_versions[uri] = version;
		_openDocs[uri] = current;
		if (ProtoPath(uri) is { } proto)
		{
			_proto.Update(proto, current);
		}
		else if (UriToPath(uri) is { } path)
		{
			ServiceFor(uri)?.UpdateBuffer(path, current);
		}

		return true;
	}

	private void DidClose(JsonNode @params)
	{
		var p = @params.Deserialize<DidCloseTextDocumentParams>(LspJson.Options);
		if (p is null)
		{
			return;
		}

		_versions.Remove(p.TextDocument.Uri);
		_openDocs.Remove(p.TextDocument.Uri);
		_tokenSnapshots.Remove(p.TextDocument.Uri);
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
			return (ServiceFor(uri)?.Workspace.ReadSource(path) ?? File.ReadAllText(path), path);
		}

		return ("", path);
	}

	private string FileText(string path, string currentText, string currentPath)
	{
		if (string.IsNullOrEmpty(path) || string.Equals(path, currentPath, StringComparison.OrdinalIgnoreCase))

		{
			return currentText;
		}

		var uri = PathToUri(path);
		if (_openDocs.TryGetValue(uri, out var buffer))
		{
			return buffer;
		}

		var workspace = ServiceFor(uri)?.Workspace;
		if (workspace?.FindFile(path) is { } file)
		{
			return file.Text;
		}

		return File.Exists(path) ? workspace?.ReadSource(path) ?? File.ReadAllText(path) : currentText;
	}

	private static CompletionItemDto ToDto(CompletionItem item)
	{
		return new()
		{
			Label = item.Label,
			Kind = item.Kind switch
			{
				CompletionItemKind.Function  => 3,
				CompletionItemKind.Field     => 5,
				CompletionItemKind.Variable  => 6,
				CompletionItemKind.Class     => 7,
				CompletionItemKind.Interface => 8,
				CompletionItemKind.Module    => 9,
				CompletionItemKind.Enum      => 13,
				CompletionItemKind.Keyword   => 14,
				CompletionItemKind.Alias     => 25,
				_                            => 1,
			},
			Detail     = item.Detail,
			InsertText = item.InsertText,
		};
	}

	private static JsonNode EmptyCompletion()
	{
		return JsonSerializer.SerializeToNode(new CompletionListDto(), LspJson.Options)!;
	}

	private static int ToOffset(string text, Position position)
	{
		var index = LineIndex.Parse(text);
		return index.GetOffset(position.Line, position.Character, text);
	}

	private static Range ToRange(string text, SourceRange range)
	{
		var index  = LineIndex.Parse(text);
		var start  = index.GetLineCol(range.Start, text) ?? (0, 0);
		var endOff = Math.Min(range.End, text.Length);
		var end    = index.GetLineCol(endOff, text) ?? start;
		return new()
		{
			Start = new() { Line = start.Line, Character = start.Col, },
			End   = new() { Line = end.Line, Character   = end.Col, },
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
			// VS Code percent-encodes the drive colon; LocalPath can yield /d:/...
			return OperatingSystem.IsWindows() ? FileUriCodec.ToPath(parsed) : parsed.LocalPath;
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

	private async Task PublishDiagnosticsAsync(string uri, bool clear = false)
	{
		if (_background != null || ProtoPath(uri) != null)
		{
			return;
		}

		if (_pullDiagnostics)
		{
			return;
		}

		var service = ServiceFor(uri);
		clear |= service == null;
		if (_output is null)
		{
			return;
		}

		var (text, path) = clear ? (string.Empty, null) : Doc(uri);
		if (!clear && _openDocs.ContainsKey(uri) && path != null)
		{
			service.Workspace.BindOpenFile(path);
		}

		var file = clear ? null : service.Workspace.FindFile(path);
		var diags = clear || service.Workspace.LibraryOf(path) != null
			? []
			: file?.Model != null && file.Text == text
				? file.Model.Diagnostics
				: service.DiagnosticsInText(text, path);
		var dto = new PublishDiagnosticsParams
		{
			Uri         = uri,
			Version     = _diagnosticVersions && _versions.TryGetValue(uri, out var version) ? version : null,
			Diagnostics = DiagnosticItems(text, diags),
		};
		var msg = new RpcMessage
		{
			JsonRpc = "2.0",
			Method  = "textDocument/publishDiagnostics",
			Params  = JsonSerializer.SerializeToNode(dto, LspJson.Options),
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
		var end   = index.GetOffset(change.Range.End.Line,   change.Range.End.Character,   text);
		return TextEditUtil.ApplyIncrementalChange(text, SourceRange.FromStartEnd(start, end), change.Text);
	}

	public static List<int> EncodeTokens(string text, IReadOnlyList<SemanticToken> tokens)
	{
		return EncodeTokens(text, tokens, 0, text.Length);
	}

	private static List<int> EncodeTokens(string text, IReadOnlyList<SemanticToken> tokens, int from, int to)
	{
		var index    = LineIndex.Parse(text);
		var data     = new List<int>(tokens.Count * 5);
		var lastLine = 0;
		var lastChar = 0;
		foreach (var token in tokens)
		{
			int start = Math.Max(from, token.Range.Start), end = Math.Min(to, token.Range.End);
			while (start < end)
			{
				var length = text.AsSpan(start, end - start).IndexOfAny('\r', '\n');
				if (length < 0)
				{
					length = end - start;
				}

				if (length > 0 && index.GetLineCol(start, text) is { } point)
				{
					var (line, col) = point;
					data.Add(line - lastLine);
					data.Add(line == lastLine ? col - lastChar : col);
					data.Add(length);
					data.Add((int)token.Type);
					data.Add((int)token.Modifier);
					lastLine = line;
					lastChar = col;
				}

				start += length;
				while (start < end && text[start] is '\r' or '\n')
				{
					start++;
				}
			}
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
