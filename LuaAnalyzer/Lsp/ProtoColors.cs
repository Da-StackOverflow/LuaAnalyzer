using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private static readonly string[] ProtoLegend = [.. TokenTypes, "enumMember"];
	private readonly System.Runtime.CompilerServices.ConditionalWeakTable<ProtoIndex.Document, int[]> _protoColors = new();

	private JsonNode ProtoColors(ProtoIndex.Document file, string[] roots)
	{
		return JsonSerializer.SerializeToNode(new { data = ProtoColorData(file, roots) });
	}

	private int _colorRevision;

	private int[] ProtoColorData(ProtoIndex.Document file, string[] roots)
	{
		_proto.EnsureIndex(roots, file);
		if (_colorRevision != _proto.Revision)
		{
			_protoColors.Clear();
			_colorRevision = _proto.Revision;
		}
		return _protoColors.GetValue(file, Build);

		int[] Build(ProtoIndex.Document doc)
		{
			var types = new Dictionary<int, string>();
			foreach (var site in doc.Sites)
			{
				var kind = site.Kind == "use" ? _proto.Resolve(doc, site, roots).Symbol?.Kind : site.Kind;
				types[site.Range.Start] = kind switch
				{
					"message" => "class", "enum" => "enum", "value" => "enumMember", "service" => "interface",
					"rpc" => "method", "field" or "oneof" => "property", "import" => "string", _ => "type",
				};
			}
			var result = new List<int>();
			var text = doc.Text;
			var line = 0;
			var lineStart = 0;
			var cursor = 0;
			var lastLine = 0;
			var lastColumn = 0;
			foreach (var match in ProtoIndex.Lex(text))
			{
				_requestToken.ThrowIfCancellationRequested();
				var word = match.Value;
				var type = types.GetValueOrDefault(match.Index) ?? word switch
				{
					"syntax" or "edition" or "package" or "import" or "public" or "weak" or "option" or "message" or "enum" or "service" or "rpc" or "returns" or "stream" or "oneof" or "map" or "optional" or "required" or "repeated" or "reserved" or "extend" or "extensions" or "to" or "max" or "true" or "false" => "keyword",
					"double" or "float" or "int32" or "int64" or "uint32" or "uint64" or "sint32" or "sint64" or "fixed32" or "fixed64" or "sfixed32" or "sfixed64" or "bool" or "string" or "bytes" => "keyword",
					['/', '/' or '*', ..] => "comment", ['\"' or '\'', ..] => "string",
					_ when char.IsAsciiDigit(word[0]) => "number",
					_ when char.IsAsciiLetter(word[0]) || word[0] == '_' => "namespace",
					_ => "operator",
				};
				var end = match.Index + match.Length;
				while (cursor < end)
				{
					if (text[cursor] is '\r' or '\n')
					{
						if (text[cursor++] == '\r' && cursor < text.Length && text[cursor] == '\n')
						{
							cursor++;
						}
						line++;
						lineStart = cursor;
						continue;
					}
					if (cursor < match.Index)
					{
						cursor++;
						continue;
					}
					var begin = cursor;
					while (cursor < end && text[cursor] is not ('\r' or '\n'))
					{
						cursor++;
					}
					var column = begin - lineStart;
					result.Add(line - lastLine);
					result.Add(line == lastLine ? column - lastColumn : column);
					result.Add(cursor - begin);
					result.Add(Array.IndexOf(ProtoLegend, type));
					result.Add(0);
					lastLine = line;
					lastColumn = column;
				}
			}
			return result.ToArray();
		}
	}
}
