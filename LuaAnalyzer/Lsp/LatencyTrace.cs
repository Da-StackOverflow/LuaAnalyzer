using System.Diagnostics;
using System.Threading.Channels;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private sealed class Timing
	{
		internal readonly long Received = Stopwatch.GetTimestamp();
		internal readonly TimeSpan Paused = GC.GetTotalPauseDuration();
		internal long Started, Ready;
		internal double Wait, Bind, Query;
		internal string Cache = "-";
	}

	private Timing _timing;
	private readonly LatencyLog _latency = new();

	private sealed class LatencyLog
	{
		private readonly Channel<string> _lines;
		private readonly Task _writer;
		internal LatencyLog()
		{
			if (!AppContext.BaseDirectory.TrimEnd('\\', '/').EndsWith(@"\Delivery\win-x64", StringComparison.OrdinalIgnoreCase))
			{
				return;
			}
			_lines = Channel.CreateBounded<string>(1024);
			_writer = Task.Run(WriteAsync);
		}

		private async Task WriteAsync()
		{
			try
			{
				var folder = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LuaAnalyzer", "Performance"));
				var path = Path.Combine(folder.FullName, $"requests-{Environment.ProcessId}.log");
				await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
				await using var writer = new StreamWriter(stream);
				await writer.WriteLineAsync($"{DateTime.Now:O} pid={Environment.ProcessId} units=ms gc=process-wide");
				await writer.FlushAsync();
				while (await _lines.Reader.WaitToReadAsync())
				{
					if (stream.Position > 8 * 1024 * 1024)
					{
						File.Copy(path, path + ".previous", true);
						stream.SetLength(0);
						stream.Position = 0;
					}
					while (_lines.Reader.TryRead(out var line))
					{
						await writer.WriteLineAsync(line);
					}
					await writer.FlushAsync();
				}
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
			{
				_lines.Writer.TryComplete();
			}
		}

		internal void Record(string method, Timing t, int? error = null)
		{
			if (_lines == null)
			{
				return;
			}
			var end = Stopwatch.GetTimestamp();
			var total = Stopwatch.GetElapsedTime(t.Received, end).TotalMilliseconds;
			if (total < 10 && error == null && method is not ("textDocument/hover" or "textDocument/definition" or "initialize"))
			{
				return;
			}
			var queue = Stopwatch.GetElapsedTime(t.Received, t.Started).TotalMilliseconds;
			var send = t.Ready == 0 ? 0 : Stopwatch.GetElapsedTime(t.Ready, end).TotalMilliseconds;
			var gc = (GC.GetTotalPauseDuration() - t.Paused).TotalMilliseconds;
			_lines.Writer.TryWrite(FormattableString.Invariant($"{DateTime.Now:HH:mm:ss.fff} {method?.ReplaceLineEndings()} total={total:F2} queue={queue:F2} lock={t.Wait:F2} bind={t.Bind:F2} query={t.Query:F2} work={total-queue-send-t.Wait:F2} send={send:F2} gc={gc:F2} cache={t.Cache} error={error ?? 0}"));
		}

		internal Task Finish()
		{
			_lines?.Writer.TryComplete();
			return _writer ?? Task.CompletedTask;
		}
	}
}
