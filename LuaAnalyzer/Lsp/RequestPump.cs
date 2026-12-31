using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private CancellationToken _requestToken;

	private sealed record PendingEdit(JsonNode Id, string Key, long Started);

	private readonly Dictionary<string, PendingEdit> _pendingEdits = new();
	public           TimeSpan                        EditReplyTimeout { get; init; } = TimeSpan.FromSeconds(30);

	private async Task EndEdit(string id, Stream output, CancellationToken token, bool timeout)
	{
		if (!_pendingEdits.Remove(id, out var edit))
		{
			return;
		}

		await LspIo.WriteMessageAsync(output, new() { Method = "$/cancelRequest", Params = new JsonObject { ["id"] = id, }, }, token);
		var error = timeout
			? Failure(edit.Id, -32803, "Workspace edit acknowledgement timed out")
			: Failure(edit.Id, -32800, "Request cancelled");
		await LspIo.WriteMessageAsync(output, error, token);
	}

	private async IAsyncEnumerable<Frame> ReadWithDeadlines
	(
		ChannelReader<Frame> input,
		Stream               output,
		[System.Runtime.CompilerServices.EnumeratorCancellation]
		CancellationToken token
	)
	{
		while (true)
		{
			token.ThrowIfCancellationRequested();
			var due  = _due.Count == 0 ? default : _due.MinBy(x => x.Value);
			var wait = due.Key == null ? TimeSpan.MaxValue : TimeSpan.FromMilliseconds(due.Value - Environment.TickCount64);
			if (wait <= TimeSpan.Zero)
			{
				var timing = !DebugLogging ? null : new Timing { Started = Stopwatch.GetTimestamp() };
				await FlushDue(due.Key);
				_latency?.Record("diagnostics/flush", timing);
				continue;
			}

			if (_pendingEdits.Count == 0 && _watchStarts.Count == 0 && due.Key == null)
			{
				if (!await input.WaitToReadAsync(token))
				{
					yield break;
				}
			}
			else
			{
				var now = System.Diagnostics.Stopwatch.GetTimestamp();
				var oldest = _pendingEdits.Select(e => (e.Key, Remaining: EditReplyTimeout - System.Diagnostics.Stopwatch.GetElapsedTime(e.Value.Started, now)))
										  .Concat(_watchStarts.Select(w => (w.Key, Remaining: WatchReplyTimeout - System.Diagnostics.Stopwatch.GetElapsedTime(w.Value, now))))
										  .Append((Key: (string)null, Remaining: wait)).MinBy(e => e.Remaining);
				var remaining = oldest.Remaining;
				if (remaining <= TimeSpan.Zero)
				{
					if (_watchStarts.Remove(oldest.Key))
					{
						await ExpireWatch(oldest.Key);
					}
					else
					{
						await EndEdit(oldest.Key, output, token, true);
					}

					continue;
				}

				using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
				deadline.CancelAfter(TimeSpan.FromMilliseconds(Math.Clamp(Math.Ceiling(remaining.TotalMilliseconds), 1, int.MaxValue)));
				bool ready;
				try
				{
					ready = await input.WaitToReadAsync(deadline.Token);
				}
				catch (OperationCanceledException) when (!token.IsCancellationRequested)
				{
					continue;
				}

				if (!ready)
				{
					yield break;
				}
			}

			if (input.TryRead(out var frame))
			{
				yield return frame;
			}
		}
	}

	private async Task HandleClientReply(JsonObject reply, Stream output, CancellationToken ct)
	{
		if (!IsString(reply["jsonrpc"], out var version) || version != "2.0" || !IsString(reply["id"], out var id))
		{
			return;
		}

		if (id == _renameOffer?.Id)
		{
			await AnswerRename(reply);
			return;
		}

		if (id == _pendingProgress)
		{
			_pendingProgress = null;
			if (!_shutdown && !reply.ContainsKey("error") && reply.ContainsKey("result"))
			{
				_progressToken = id;
			}

			return;
		}

		if (id == _pendingConfiguration)
		{
			await ApplyConfigurationAsync(reply);
			return;
		}

		if (!_pendingEdits.Remove(id, out var edit))
		{
			await WatchReplyAsync(reply);
			return;
		}

		var commandId = edit.Id;
		var result    = reply["result"] as JsonObject;
		var error     = reply["error"] as JsonObject;
		var applied   = !reply.ContainsKey("error") && result?["applied"] is JsonValue v && v.TryGetValue<bool>(out var success) && success;
		var reason    = IsString(error?["message"] ?? result?["failureReason"], out var message) ? message : "Workspace edit not applied";
		await LspIo.WriteMessageAsync(output, applied ? Ok(commandId, null) : Failure(commandId, -32803, reason), ct);
	}

	private sealed record Frame(RpcMessage Message, JsonObject Reply = null, string Key = null, CancellationTokenSource Stop = null, Timing Time = null);

	private Frame CreateFrame(RpcMessage message, JsonObject reply = null, string key = null, CancellationTokenSource stop = null)
	{
		return new(message, reply, key, stop, _latency == null ? null : new Timing());
	}

	private static string RequestKey(JsonNode id)
	{
		return IsString(id, out var s)                          ? "s:" + s :
			id is JsonValue v && v.TryGetValue<long>(out var n) ? "n:" + n : null;
	}

	// Mutation frames are barriers. A batch shares a stable document generation, but
	// each worker owns its current service and cancellation token. Semantic caches
	// are exclusive per project; syntax-only queries need no semantic cache lock.
	private static bool ConcurrentQuery(Frame frame)
	{
		return frame.Stop != null && frame.Message.Method is
			"textDocument/hover" or "textDocument/completion" or "textDocument/definition" or
			"textDocument/references" or "textDocument/implementation" or "textDocument/signatureHelp" or
			"textDocument/documentSymbol" or "textDocument/inlayHint" or "textDocument/documentHighlight" or
			"textDocument/formatting" or "textDocument/rangeFormatting" or "textDocument/inlineValue" or
			"textDocument/foldingRange" or "textDocument/selectionRange" or "textDocument/documentColor";
	}

	private RpcMessage ReadSnapshot(Frame frame)
	{
		frame.Time?.Started = Stopwatch.GetTimestamp();
		var worker = (LspServer)MemberwiseClone();
		worker._timing = frame.Time;
		worker._requestToken = frame.Stop.Token;
		var msg = frame.Message;
		if (frame.Stop.IsCancellationRequested)
		{
			return Failure(msg.Id, -32800, "Request cancelled");
		}

		if (msg.Method is "textDocument/formatting" or "textDocument/rangeFormatting" or "textDocument/inlineValue" or "textDocument/documentColor")

		{
			return worker.HandleRequest(msg);
		}

		var service = msg.Params is JsonObject p && p["textDocument"] is JsonObject d && IsString(d["uri"], out var uri) ? ServiceFor(uri) : null;
		var wait = DebugLogging ? Stopwatch.GetTimestamp() : 0;
		lock ((object)service ?? this)
		{
			frame.Time?.Wait = Stopwatch.GetElapsedTime(wait).TotalMilliseconds;
			return frame.Stop.IsCancellationRequested ? Failure(msg.Id, -32800, "Request cancelled") : worker.HandleRequest(msg);
		}
	}

	// The reader can cancel queued and executing requests independently.
	private async Task PumpAsync(Stream input, Stream output, CancellationToken ct)
	{
		using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
		var       token    = lifetime.Token;
		var       pending  = new ConcurrentDictionary<string, CancellationTokenSource>();
		var       queue    = Channel.CreateBounded<Frame>(new BoundedChannelOptions(256) { SingleReader = true, SingleWriter = true, });

		async Task ReadFrames()
		{
			try
			{
				while (await LspIo.ReadMessageAsync(input, token).ConfigureAwait(false) is string raw)
				{
					JsonNode envelope;
					try
					{
						envelope = JsonNode.Parse(raw, new JsonNodeOptions(), new() { AllowDuplicateProperties = false, });
					}
					catch (JsonException)
					{
						await queue.Writer.WriteAsync(CreateFrame(Failure(null, -32700, "Parse error")), token);
						continue;
					}

					if (envelope is JsonObject reply && !reply.ContainsKey("method") && reply.ContainsKey("id") &&
						(reply.ContainsKey("result") || reply.ContainsKey("error")))
					{
						// The dispatcher may be waiting for the startup progress handshake.
						if (_startupAck is { } ack && IsString(reply["id"], out var responseId) && responseId == _pendingProgress &&
							IsString(reply["jsonrpc"],                      out var rpc) && rpc == "2.0")

						{
							ack.TrySetResult(!reply.ContainsKey("error") && reply.ContainsKey("result"));
						}
						else if (_startupConfig is { } config && IsString(reply["id"], out var configId) && configId == _pendingConfiguration &&
							IsString(reply["jsonrpc"],                                 out var protocol) && protocol == "2.0")
						{
							config.TrySetResult(reply);
						}
						else
						{
							await queue.Writer.WriteAsync(CreateFrame(null, reply), token);
						}

						continue;
					}

					if (envelope is not JsonObject obj || !IsString(obj["jsonrpc"], out var version) || version != "2.0" ||
						!IsString(obj["method"],                                    out var method) || (obj["id"] != null && RequestKey(obj["id"]) == null))
					{
						await queue.Writer.WriteAsync(CreateFrame(Failure(null, -32600, "Invalid Request")), token);
						continue;
					}

					var msg = new RpcMessage { Method = method, Id = obj["id"], Params = obj["params"], };
					if (msg.Id == null && method == "exit")
					{
						await queue.Writer.WriteAsync(CreateFrame(msg), token);
						break;
					}

					if (msg.Id == null && method == "$/cancelRequest")
					{
						if (msg.Params is JsonObject p && RequestKey(p["id"]) is string target && pending.TryGetValue(target, out var stop))

						{
							try
							{
								stop.Cancel();
							}
							catch (ObjectDisposedException)
							{
								/* already completed */
							}
						}

						// Serialize cancellation with edit replies, including the handoff from execution.
						await queue.Writer.WriteAsync(CreateFrame(msg), token);
						continue;
					}

					if (msg.Id != null && method is not ("initialize" or "shutdown"))
					{
						var key    = RequestKey(msg.Id);
						var source = CancellationTokenSource.CreateLinkedTokenSource(token);
						if (pending.TryAdd(key, source))
						{
							await queue.Writer.WriteAsync(CreateFrame(msg, null, key, source), token);
							continue;
						}

						source.Dispose();
						msg = Failure(msg.Id, -32600, "Duplicate pending request id");
					}

					await queue.Writer.WriteAsync(CreateFrame(msg), token);
				}
			}
			finally
			{
				queue.Writer.TryComplete();
			}
		}

		var reader = Task.Run(ReadFrames);
		try
		{
			await foreach (var frame in ReadWithDeadlines(queue.Reader, output, token))
			{
				if (_shutdown && frame.Reply != null)
				{
					continue;
				}

				if (frame.Reply != null)
				{
					await HandleClientReply(frame.Reply, output, token);
					continue;
				}

				frame.Time?.Started = Stopwatch.GetTimestamp();
				_timing = frame.Time;
				var msg = frame.Message;
				if (msg.Error != null)
				{
					await LspIo.WriteMessageAsync(output, msg, token);
					continue;
				}

				if (msg.Id == null && msg.Method == "exit")
				{
					ExitCode = _shutdown ? 0 : 1;
					_due.Clear();
					_renameOffer = null;
					ClearWatchRequests();
					_pendingEdits.Clear();
					_tokenSnapshots.Clear();
					break;
				}

				if (msg.Id == null && msg.Method == "$/cancelRequest")
				{
					if (msg.Params is JsonObject args && RequestKey(args["id"]) is string key &&
						_pendingEdits.FirstOrDefault(e => e.Value.Key == key).Key is string editId)

					{
						await EndEdit(editId, output, token, false);
					}

					continue;
				}

				if (msg.Id != null && _pendingEdits.Values.Any(e => e.Key == RequestKey(msg.Id)))
				{
					if (frame.Key != null && pending.TryRemove(frame.Key, out var duplicate))
					{
						duplicate.Dispose();
					}

					await LspIo.WriteMessageAsync(output, Failure(msg.Id, -32600, "Duplicate pending request id"), token);
					continue;
				}

				if (msg.Id != null && msg.Method == "shutdown")
				{
					_due.Clear();
					_renameOffer = null;
					ClearWatchRequests();
					foreach (var outstanding in _pendingEdits.Keys.ToArray())
					{
						await EndEdit(outstanding, output, token, false);
					}
				}

				if (msg.Id == null)
				{
					if (_shutdown || msg.Params is not (null or JsonObject))
					{
						continue;
					}

					try
					{
						await HandleNotification(msg);
						_latency?.Record(msg.Method, frame.Time);
					}
					catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
					{
						await Console.Error.WriteLineAsync($"Invalid notification {msg.Method}: {ex.Message}");
					}

					continue;
				}

				if (ConcurrentQuery(frame) && queue.Reader.TryPeek(out var following) && ConcurrentQuery(following))
				{
					var batch = new List<Frame> { frame, };
					while (batch.Count < 8 && queue.Reader.TryPeek(out var next) && ConcurrentQuery(next) &&
						!_pendingEdits.Values.Any(e => e.Key == next.Key) && queue.Reader.TryRead(out var added))
					{
						batch.Add(added);
					}

					// Keep the mutation barrier, but do not hold completed replies behind slower peers.
					var requests = batch.Select(f => Task.Run(() => (Frame: f, Reply: ReadSnapshot(f)))).ToArray();
					await foreach (var completed in Task.WhenEach(requests))
					{
						var (f, reply) = await completed;
						pending.TryRemove(f.Key, out _);
						var result = f.Stop.IsCancellationRequested ? Failure(f.Message.Id, -32800, "Request cancelled") : reply;
						f.Stop.Dispose();
						f.Time?.Ready = Stopwatch.GetTimestamp();
						await LspIo.WriteMessageAsync(output, result, token);
						_latency?.Record(f.Message.Method, f.Time, result.Error?.Code);
					}

					continue;
				}

				_requestToken = frame.Stop?.Token ?? token;
				RpcMessage response = null;
				try
				{
					if (!_requestToken.IsCancellationRequested)
					{
						response = HandleRequest(msg);
					}

					if (_requestToken.IsCancellationRequested)
					{
						response = Failure(msg.Id, -32800, "Request cancelled");
					}
				}
				finally
				{
					if (frame.Key != null && pending.TryRemove(frame.Key, out var source))
					{
						source.Dispose();
					}

					_requestToken = default;
				}

				if (_applyEdits && msg.Method == "workspace/executeCommand" && response.Result is JsonObject edit && edit.Count > 0)
				{
					var editId = "lua-edit-" + Guid.NewGuid().ToString("N");
					await LspIo.WriteMessageAsync(output, new()
					{
						Id     = editId, Method = "workspace/applyEdit",
						Params = new JsonObject { ["edit"] = edit, ["label"] = msg.Params["command"].DeepClone(), },
					}, token);
					_pendingEdits.Add(editId, new(msg.Id, frame.Key, System.Diagnostics.Stopwatch.GetTimestamp()));
					continue;
				}

				frame.Time?.Ready = Stopwatch.GetTimestamp();
				await LspIo.WriteMessageAsync(output, response, token);
				_latency?.Record(msg.Method, frame.Time, response.Error?.Code);
			}
		}
		catch
		{
			ClearWatchRequests();
			_pendingEdits.Clear();
			throw;
		}
		finally
		{
			if (ct.IsCancellationRequested || reader.IsFaulted)
			{
				_due.Clear();
				_renameOffer = null;
				ClearWatchRequests();
				_pendingEdits.Clear();
			}

			lifetime.Cancel();
			_background?.Stop();
			if (_latency != null)
			{
				await _latency.Finish();
			}
			try
			{
				await reader;
			}
			finally
			{
				foreach (var source in pending.Values)
				{
					source.Dispose();
				}
			}
		}
	}
}
