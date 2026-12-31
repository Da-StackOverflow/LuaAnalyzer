using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private DiagnosticRunner _background;
	private int _session;
	private bool _standardPush;
	private readonly HashSet<string> _publishedUris = new(StringComparer.OrdinalIgnoreCase);
	private readonly SemaphoreSlim _publishGate = new(1, 1);

	private async Task PushReport(DiagnosticRunner owner, string uri, int? version, List<DiagnosticDto> items)
	{
		await _publishGate.WaitAsync();
		try
		{
			if (owner != _background || _shutdown)
			{
				return;
			}
			if (items.Count == 0)
			{
				_publishedUris.Remove(uri);
			}
			else
			{
				_publishedUris.Add(uri);
			}
			var report = new PublishDiagnosticsParams { Uri = uri, Version = _diagnosticVersions ? version : null, Diagnostics = items };
			await ClientEvent("textDocument/publishDiagnostics", JsonSerializer.SerializeToNode(report, LspJson.Options));
		}
		finally
		{
			_publishGate.Release();
		}
	}

	private void StartDiagnostics()
	{
		_background?.Stop();
		_background = null;
		if (_service?.Workspace is not { LargeEditorWorkspace: true } ws)
		{
			return;
		}
		var runner = _background = new DiagnosticRunner(this, ws, ++_session);
		foreach (var uri in _openDocs.Keys)
		{
			QueueDiagnostic(uri);
		}
		runner.Start();
	}

	private void QueueDiagnostic(string uri)
	{
		if (_background != null && UriToPath(uri) is { } path && ProtoPath(uri) == null)
		{
			var file = _service.Workspace.FindFile(path);
			_background.Change(file?.Path ?? Path.GetFullPath(path).Replace('\\', '/'), file, _versions.TryGetValue(uri, out var v) ? v : null);
		}
	}

	private sealed class DiagnosticRunner
	{
		private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
		private readonly LspServer _server;
		private readonly int _id;
		private readonly Workspace _ws;
		private readonly LuaFile[] _initial;
		private readonly CancellationTokenSource _stop = new();
		private readonly Channel<ChangeSet> _changes = Channel.CreateUnbounded<ChangeSet>();
		private readonly Dictionary<string, int?> _versions = new(Paths);
		private readonly Dictionary<string, List<DiagnosticDto>> _cache = new(Paths);
		private readonly Dictionary<string, HashSet<string>> _users = new();
		private readonly Dictionary<string, HashSet<string>> _reads = new(Paths);
		private readonly HashSet<string> _urgent = new(Paths), _affected = new(Paths), _cold = new(Paths);
		private readonly int _workers = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
		private readonly record struct ChangeSet(string Path, LuaFile Source, int? Version);
		private long _generation;
		private readonly object _gate = new();
		private CancellationTokenSource _active;
		private readonly Dictionary<string, string> _latest = new(Paths);
		private int _failures;

		internal DiagnosticRunner(LspServer server, Workspace source, int id)
		{
			_server = server;
			_id = id;
			_ws = source.DiagnosticWorkspace();
			_initial = source.Files.ToArray();
			foreach (var file in _initial)
			{
				_latest[file.Path] = file.Text;
			}
		}

		internal void Change(string path, LuaFile source, int? version)
		{
			lock (_gate)
			{
				_changes.Writer.TryWrite(new(path, source, version));
				if (_latest.GetValueOrDefault(path) != source?.Text)
				{
					if (source == null)
					{
						_latest.Remove(path);
					}
					else
					{
						_latest[path] = source.Text;
					}
					Interlocked.Increment(ref _generation);
					if (_active is { IsCancellationRequested: false } active)
					{
						try
						{
							active.Cancel();
						}
						catch (ObjectDisposedException) { }
					}
				}
			}
		}

		internal void Start() => _ = Task.Run(Run);
		internal void Stop() => _stop.Cancel();

		private Task Send(object payload)
		{
			_stop.Token.ThrowIfCancellationRequested();
			if (_server._standardPush)
			{
				return JsonSerializer.SerializeToNode(payload)?["error"] is { } error
					? _server.ClientEvent("window/logMessage", new { type = 1, message = "Background diagnostics: " + error })
					: Task.CompletedTask;
			}
			return _server.ClientEvent("luaAnalyzer/diagnostics", payload);
		}

		private readonly Dictionary<string, Dictionary<string, string>> _interfaces = new(Paths);
		private readonly HashSet<string> _touched = new(Paths);
		private bool _startup = true;

		// Compare semantic exports, never source positions or whole file text.
		private static Dictionary<string, string> Surface(LuaFile file, SemanticModel model, LuaType export)
		{
			var result = new Dictionary<string, string>();
			void Add(string name, string value)
			{
				result[name] = result.GetValueOrDefault(name) + "|" + value;
			}
			var module = export.DisplayName;
			Add("@" + file.Path, module);
			Add("module:" + file.ModuleLeaf, module);
			foreach (var symbol in model.RootScope.Symbols.Where(s => s.Kind == SymbolKind.Global))
			{
				Add(symbol.Name, "global:" + symbol.Type.DisplayName);
			}
			foreach (var c in model.Classes)
			{
				Add(c.Name, "class:" + c.IsInterface + ":" + string.Join(',', c.BaseTypes.Select(t => t.DisplayName)) + ":" + string.Join(',', c.Generics));
				foreach (var f in c.Fields)
				{
					Add(c.Name, $"{f.Visibility}:{f.Name}:{f.Optional}:{f.Type.DisplayName}");
				}
			}
			foreach (var alias in model.Aliases)
			{
				Add(alias.Name, "alias:" + alias.Type.DisplayName);
			}
			foreach (var e in model.Enums)
			{
				Add(e.Name, "enum:" + e.BaseType?.DisplayName + string.Join(',', e.Fields.Select(f => f.Name)) + string.Join(',', e.Constants));
			}
			foreach (var method in model.Builder.GlobalMethods())
			{
				Add(method.Path.Split('.', ':')[0], method.Path + ":" + method.Signature.DisplayName);
			}
			return result;
		}

		private void CommitSurface(string path, Dictionary<string, string> current)
		{
			_interfaces.Remove(path, out var prior);
			if (current != null)
			{
				_interfaces[path] = current;
			}
			var edited = _touched.Remove(path);
			if (prior == null && !edited)
			{
				return;
			}
			prior ??= new();
			current ??= new();
			foreach (var key in prior.Keys.Union(current.Keys))
			{
				if (prior.GetValueOrDefault(key) == current.GetValueOrDefault(key) || !_users.TryGetValue(key, out var users))
				{
					continue;
				}
				foreach (var consumer in users)
				{
					if (!Paths.Equals(consumer, path) && !_cold.Contains(consumer) && !_urgent.Contains(consumer))
					{
						_affected.Add(consumer);
					}
				}
			}
		}

		private void Track(LuaFile file)
		{
			var keys = new HashSet<string>();
			foreach (var node in file.Model.SyntaxTree.Root.DescendantsAndSelf())
			{
				if (node.SyntaxKind is LuaSyntaxKind.NameExpr or LuaSyntaxKind.TypeName && node.NameText() is { } name)
				{
					keys.Add(name);
				}
				if (node.SyntaxKind == LuaSyntaxKind.Comment)
				{
					foreach (var match in System.Text.RegularExpressions.Regex.EnumerateMatches(node.GetText(), @"[\p{L}_][\p{L}\p{N}_]*"))
					{
						keys.Add(file.Text.Substring(node.Start + match.Index, match.Length));
					}
				}
				if (node.SyntaxKind == LuaSyntaxKind.RequireCallExpr && SemanticModel.ReadRequireModule(node) is { } module)
				{
					keys.Add("module:" + module.Split('.', '/', '\\')[^1]);
				}
			}
			foreach (var path in _ws.DiagnosticImports(file))
			{
				keys.Add("@" + path);
			}
			_reads[file.Path] = keys;
			foreach (var key in keys)
			{
				if (!_users.TryGetValue(key, out var users))
				{
					_users[key] = users = new(Paths);
				}
				users.Add(file.Path);
			}
		}

		private async Task Update()
		{
			var changes = new Dictionary<string, ChangeSet>(Paths);
			while (_changes.Reader.TryRead(out var change))
			{
				changes[change.Path] = change;
			}
			var dirty = new HashSet<string>(Paths);
			foreach (var (path, change) in changes)
			{
				_versions[path] = change.Version;
				var old = _ws.FindFile(path);
				if (old != null && change.Source?.Text == old.Text)
				{
					if (_cache.TryGetValue(path, out var cached) && !_affected.Contains(path) && !_urgent.Contains(path))
					{
						await Publish(path, cached);
					}
					else if (change.Version.HasValue)
					{
						_urgent.Add(path);
					}
					continue;
				}
				_touched.Add(path);
				if (old != null && !_interfaces.ContainsKey(path))
				{
					_interfaces[path] = Surface(old, old.Model, old.ExportType);
				}
				if (_reads.Remove(path, out var reads))
				{
					foreach (var key in reads)
					{
						if (_users[key].Remove(path) && _users[key].Count == 0)
						{
							_users.Remove(key);
						}
					}
				}
				dirty.Add(path);
				_cache.Remove(path);
				if (change.Source == null)
				{
					CommitSurface(path, null);
					_ws.RemoveFile(path);
					_urgent.Remove(path);
					_affected.Remove(path);
					_cold.Remove(path);
					await Publish(path, []);
				}
				else
				{
					_ws.AddDiagnosticSource(change.Source);
					_urgent.Add(path);
				}
			}
			if (dirty.Count == 0)
			{
				return;
			}
			_ws.AnalyzeFiles(dirty);
			foreach (var file in dirty.Select(_ws.FindFile).OfType<LuaFile>())
			{
				Track(file);
			}
		}

		private async Task Publish(string path, List<DiagnosticDto> items)
		{
			var uri = PathToUri(path);
			var version = _versions.GetValueOrDefault(path);
			if (_server._standardPush)
			{
				_stop.Token.ThrowIfCancellationRequested();
				await _server.PushReport(this, uri, version, items);
				return;
			}
			for (var i = 0; i == 0 || i < items.Count; i += 100)
			{
				var count = Math.Min(100, items.Count - i);
				await Send(new { session = _id, uri, version, offset = i, last = i + count == items.Count,
					items = JsonSerializer.SerializeToNode(items.GetRange(i, count), LspJson.Options) });
			}
		}

		private async Task Run()
		{
			var token = _stop.Token;
			try
			{
				await Send(new { session = _id, total = _initial.Length, workers = _workers, reset = true });
				foreach (var source in _initial)
				{
					token.ThrowIfCancellationRequested();
					_ws.AddDiagnosticSource(source);
					_cold.Add(source.Path);
				}
				Array.Clear(_initial);
				_ws.Analyze();
				var nextProgress = 0L;
				var completed = 0;
				while (!token.IsCancellationRequested)
				{
					await Update();
					var queue = _urgent.Count > 0 ? _urgent : _affected.Count > 0 ? _affected : _cold;
					var batch = queue.Take(_workers).Select(_ws.FindFile).OfType<LuaFile>().ToArray();
					// Avoid several large data tables allocating full syntax trees simultaneously.
					var large = Array.FindIndex(batch, f => f.Text.Length > 256000);
					if (large >= 0)
					{
						batch = batch[..Math.Max(1, large)];
					}
					if (batch.Length == 0 || Environment.TickCount64 >= nextProgress)
					{
						var remaining = _cold.Union(_urgent, Paths).Union(_affected, Paths).Count();
						await Send(new { session = _id, total = _startup ? _ws.Files.Count : completed + remaining, remaining, failed = _failures, incremental = !_startup, completed });
						if (remaining == 0)
						{
							_startup = false;
							completed = 0;
						}
						nextProgress = Environment.TickCount64 + 400;
					}
					if (batch.Length == 0)
					{
						await _changes.Reader.WaitToReadAsync(token);
						continue;
					}
					long generation;
					using var active = CancellationTokenSource.CreateLinkedTokenSource(token);
					lock (_gate)
					{
						if (_changes.Reader.TryPeek(out _))
						{
							continue;
						}
						_active = active;
						generation = _generation;
					}
					foreach (var file in batch)
					{
						if (!_reads.ContainsKey(file.Path))
						{
							Track(file);
						}
					}
					var results = new List<DiagnosticDto>[batch.Length];
					var surfaces = new Dictionary<string, string>[batch.Length];
					var exports = new LuaType[batch.Length];
					Parallel.For(0, batch.Length, new ParallelOptions { MaxDegreeOfParallelism = _workers, CancellationToken = token }, i =>
					{
						var file = batch[i];
						try
						{
							active.Token.ThrowIfCancellationRequested();
							var tree = file.CompactData ? LuaParser.Parse(file.Text, _ws.ParserConfig) : file.Model.SyntaxTree;
							var model = new SemanticBuilder(tree, _ws.Config) { BackgroundCancellation = active.Token }.Build(_ws, _ws.Symbols, file.Path);
							exports[i] = file.CompactData ? file.ExportType : Workspace.InferExportType(model);
							surfaces[i] = Surface(file, model, exports[i]);
							results[i] = _ws.LibraryOf(file.Path) == null ? _server.DiagnosticItems(file.Text, model.Diagnostics) : [];
						}
						catch (OperationCanceledException) when (active.IsCancellationRequested)
						{
							return;
						}
						catch (Exception ex) when (ex is not OperationCanceledException)
						{
							Console.Error.WriteLine($"Diagnosis failed: {file.Path}: {ex}");
						}
					});
					lock (_gate)
					{
						_active = null;
					}
					for (var i = 0; i < batch.Length && generation == Interlocked.Read(ref _generation); i++)
					{
						var path = batch[i].Path;
						_urgent.Remove(path);
						_affected.Remove(path);
						_cold.Remove(path);
						if (results[i] == null)
						{
							_failures++;
							await Send(new { session = _id, error = PathToUri(path) });
							continue;
						}
						completed++;
						batch[i].ExportType = exports[i];
						CommitSurface(path, surfaces[i]);
						if (results[i].Count > 0 || _cache.ContainsKey(path) || queue != _cold)
						{
							await Publish(path, results[i]);
						}
						_cache[path] = results[i];
					}
				}
			}
			catch (OperationCanceledException) when (token.IsCancellationRequested) { }
			catch (Exception ex)
			{
				Console.Error.WriteLine(ex);
				if (!token.IsCancellationRequested)
				{
					await Send(new { session = _id, error = ex.Message, stopped = true });
				}
			}
		}
	}
}
