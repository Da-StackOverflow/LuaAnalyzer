using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private readonly ConditionalWeakTable<object, (int Line, int Offset)[]> _colorLines = new();

	// Whole lines, end exclusive. Return absolute UTF-16 positions, not LSP deltas.
	private JsonNode ColorRows(JsonNode args)
	{
		if (!IsString(args?["uri"], out var uri) || !_openDocs.TryGetValue(uri, out var text) ||
			args["start"] is not JsonValue a || !a.TryGetValue<int>(out var start) || start < 0 ||
			args["end"] is not JsonValue b || !b.TryGetValue<int>(out var end) || end <= start ||
			args["version"] is not JsonValue v || !v.TryGetValue<int>(out var version))
		{
			throw new JsonException();
		}
		if (!_versions.TryGetValue(uri, out var current) || current != version)
		{
			return null;
		}

		IReadOnlyList<int> data;
		if (ProtoPath(uri) is { } proto)
		{
			lock (_proto)
			{
				if (_proto.Get(proto) is not { } doc)
				{
					return null;
				}
				data = ProtoColorData(doc, _projects.Keys.ToArray());
			}
		}
		else if (UriToPath(uri) is { } path && ServiceFor(uri) is { } service)
		{
			service.Workspace.BindOpenFile(path);
			if (service.Workspace.FindFile(path) is not { } file || file.Text != text)
			{
				return null;
			}
			data = _encodedColors.GetValue(file.Model, _ => EncodeTokens(text, service.SemanticTokens(path, _requestToken)));
		}
		else
		{
			return null;
		}

		var lines = _colorLines.GetValue(data, _ =>
		{
			var offsets = new List<(int, int)>();
			var line = 0;
			for (var i = 0; i < data.Count; i += 5)
			{
				if (i == 0 || data[i] != 0)
				{
					_requestToken.ThrowIfCancellationRequested();
					line += data[i];
					offsets.Add((line, i));
				}
			}
			return offsets.ToArray();
		});
		var first = Array.BinarySearch(lines, (start, -1));
		var rows = new List<int>();
		for (var n = ~first; n < lines.Length && lines[n].Line < end; n++)
		{
			_requestToken.ThrowIfCancellationRequested();
			var limit = n + 1 < lines.Length ? lines[n + 1].Offset : data.Count;
			var column = 0;
			for (var i = lines[n].Offset; i < limit; i += 5)
			{
				column += data[i + 1];
				rows.Add(lines[n].Line);
				rows.Add(column);
				rows.Add(data[i + 2]);
				rows.Add(data[i + 3]);
			}
		}
		return JsonSerializer.SerializeToNode(new { version, rows });
	}
}
