using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace LuaAnalyzer.Lsp;

public static class LspJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        PropertyNameCaseInsensitive = true,
    };
}

public sealed class RpcMessage
{
    [JsonPropertyName("jsonrpc")]
    public string JsonRpc { get; set; } = "2.0";

    [JsonPropertyName("id")]
    public JsonNode Id { get; set; }

    [JsonPropertyName("method")]
    public string Method { get; set; }

    [JsonPropertyName("params")]
    public JsonNode Params { get; set; }

    [JsonPropertyName("result")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonNode Result { get; set; }

    [JsonPropertyName("error")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RpcError Error { get; set; }

    [JsonIgnore]
    public bool HasResult { get; set; }
}

public sealed class RpcError
{
    [JsonPropertyName("code")]
    public int Code { get; set; }

    [JsonPropertyName("message")]
    public string Message { get; set; } = "";
}

public static class LspIo
{
    public static async Task<string> ReadMessageAsync(Stream input, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // A per-message StreamReader can buffer and discard the next frame.
        var single = new byte[1];
        var header = new StringBuilder();
        var remaining = 16384;
        while (true)
        {
            if (--remaining < 0 || await input.ReadAsync(single.AsMemory(), ct).ConfigureAwait(false) == 0) return null;
            if (single[0] != '\n')
            {
                header.Append((char)single[0]);
                continue;
            }
            var line = header.ToString().TrimEnd('\r');
            header.Clear();

            if (line.Length == 0)
            {
                break;
            }

            var idx = line.IndexOf(':');
            if (idx > 0)
            {
                headers[line[..idx].Trim()] = line[(idx + 1)..].Trim();
            }
        }

        if (!headers.TryGetValue("Content-Length", out var lengthText) || !int.TryParse(lengthText, out var length))
        {
            return null;
        }

        if (length < 0 || length > 128 * 1024 * 1024) return null;
        var buffer = new byte[length];
        var read = await input.ReadAtLeastAsync(buffer, length, throwOnEndOfStream: false, cancellationToken: ct).ConfigureAwait(false);
        return read == length ? Encoding.UTF8.GetString(buffer) : null;
    }

    public static async Task WriteMessageAsync(Stream output, RpcMessage message, CancellationToken ct)
    {
        var node = new JsonObject { ["jsonrpc"] = message.JsonRpc };
        if (message.Id is not null || message.Error is not null)
        {
            node["id"] = message.Id?.DeepClone();
        }

        if (message.Method is not null)
        {
            node["method"] = message.Method;
        }

        if (message.Params is not null)
        {
            node["params"] = CloneNode(message.Params);
        }

        if (message.Error is not null)
        {
            node["error"] = JsonSerializer.SerializeToNode(message.Error, LspJson.Options);
        }
        else if (message.Id is not null && message.Method is null)
        {
            node["result"] = message.Result is null ? null : CloneNode(message.Result);
        }

        var body = node.ToJsonString(LspJson.Options);
        var bytes = Encoding.UTF8.GetBytes(body);
        var header = Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n");
        await output.WriteAsync(header, ct).ConfigureAwait(false);
        await output.WriteAsync(bytes, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
    }

    private static JsonNode CloneNode(JsonNode node) => JsonNode.Parse(node.ToJsonString());
}
