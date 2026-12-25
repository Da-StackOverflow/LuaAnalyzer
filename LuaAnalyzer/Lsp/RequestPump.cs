using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
    private CancellationToken _requestToken;
    private readonly Dictionary<string,JsonNode> _pendingEdits=new();

    private async Task HandleClientReply(JsonObject reply,Stream output,CancellationToken ct)
    {
        if(!IsString(reply["jsonrpc"],out var version) || version!="2.0" || !IsString(reply["id"],out var id)) return;
        if(!_pendingEdits.Remove(id,out var commandId)) { await WatchReplyAsync(reply); return; }
        var result=reply["result"] as JsonObject;
        var error=reply["error"] as JsonObject;
        bool applied=error==null && result?["applied"] is JsonValue v && v.TryGetValue<bool>(out var success) && success;
        var reason=IsString(error?["message"] ?? result?["failureReason"],out var message)?message:"Workspace edit not applied";
        await LspIo.WriteMessageAsync(output,applied?Ok(commandId,null):Failure(commandId,-32803,reason),ct);
    }
    private sealed record Frame(RpcMessage Message, JsonObject Reply=null, string Key=null, CancellationTokenSource Stop=null);
    private static string RequestKey(JsonNode id) => IsString(id,out var s) ? "s:"+s :
        id is JsonValue v && v.TryGetValue<long>(out var n) ? "n:"+n : null;

    // Only the reader handles cancellation out of order. All workspace access and output stay serialized.
    private async Task PumpAsync(Stream input,Stream output,CancellationToken ct)
    {
        using var lifetime=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token=lifetime.Token;
        var pending=new ConcurrentDictionary<string,CancellationTokenSource>();
        var queue=Channel.CreateBounded<Frame>(new BoundedChannelOptions(256){SingleReader=true,SingleWriter=true});
        async Task ReadFrames()
        {
            try
            {
                while(await LspIo.ReadMessageAsync(input,token).ConfigureAwait(false) is string raw)
                {
                    JsonNode envelope;
                    try { envelope=JsonNode.Parse(raw,new JsonNodeOptions(),new JsonDocumentOptions{AllowDuplicateProperties=false}); }
                    catch(JsonException)
                    {
                        await queue.Writer.WriteAsync(new(Failure(null,-32700,"Parse error")),token);
                        continue;
                    }
                    if(envelope is JsonObject reply && !reply.ContainsKey("method") && reply.ContainsKey("id") &&
                       (reply.ContainsKey("result") || reply.ContainsKey("error")))
                    {
                        await queue.Writer.WriteAsync(new(null,reply),token);
                        continue;
                    }
                    if(envelope is not JsonObject obj || !IsString(obj["jsonrpc"],out var version) || version!="2.0" ||
                       !IsString(obj["method"],out var method) || (obj["id"]!=null && RequestKey(obj["id"])==null))
                    {
                        await queue.Writer.WriteAsync(new(Failure(null,-32600,"Invalid Request")),token);
                        continue;
                    }
                    var msg=new RpcMessage{Method=method,Id=obj["id"],Params=obj["params"]};
                    if(msg.Id==null && method=="exit") break;
                    if(msg.Id==null && method=="$/cancelRequest")
                    {
                        if(msg.Params is JsonObject p && RequestKey(p["id"]) is string target && pending.TryGetValue(target,out var stop))
                            try { stop.Cancel(); } catch(ObjectDisposedException) { /* already completed */ }
                        continue;
                    }
                    if(msg.Id!=null && method is not ("initialize" or "shutdown"))
                    {
                        var key=RequestKey(msg.Id);
                        var source=CancellationTokenSource.CreateLinkedTokenSource(token);
                        if(pending.TryAdd(key,source))
                        {
                            await queue.Writer.WriteAsync(new(msg,null,key,source),token);
                            continue;
                        }
                        source.Dispose();
                        msg=Failure(msg.Id,-32600,"Duplicate pending request id");
                    }
                    await queue.Writer.WriteAsync(new(msg),token);
                }
            }
            finally { queue.Writer.TryComplete(); }
        }
        var reader=Task.Run(ReadFrames);
        try
        {
            await foreach(var frame in queue.Reader.ReadAllAsync(token))
            {
                if(frame.Reply!=null) { await HandleClientReply(frame.Reply,output,token); continue; }
                var msg=frame.Message;
                if(msg.Error!=null) { await LspIo.WriteMessageAsync(output,msg,token); continue; }
                if(msg.Id==null)
                {
                    if(_shutdown || msg.Params is not (null or JsonObject)) continue;
                    try { await HandleNotification(msg); }
                    catch(Exception ex) when(ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
                    { await Console.Error.WriteLineAsync($"Invalid notification {msg.Method}: {ex.Message}"); }
                    continue;
                }
                _requestToken=frame.Stop?.Token ?? token;
                RpcMessage response=null;
                try
                {
                    if(!_requestToken.IsCancellationRequested) response=HandleRequest(msg);
                    if(_requestToken.IsCancellationRequested) response=Failure(msg.Id,-32800,"Request cancelled");
                }
                finally
                {
                    if(frame.Key!=null && pending.TryRemove(frame.Key,out var source)) source.Dispose();
                    _requestToken=default;
                }
                if(_applyEdits && msg.Method=="workspace/executeCommand" && response.Result is JsonObject edit && edit.Count>0)
                {
                    var editId="lua-edit-"+Guid.NewGuid().ToString("N");
                    await LspIo.WriteMessageAsync(output,new RpcMessage {
                        Id=editId,Method="workspace/applyEdit",
                        Params=new JsonObject { ["edit"]=edit,["label"]=msg.Params["command"].DeepClone() }
                    },token);
                    _pendingEdits.Add(editId,msg.Id);
                    continue;
                }
                await LspIo.WriteMessageAsync(output,response,token);
            }
        }
        finally
        {
            lifetime.Cancel();
            try { await reader; }
            finally { foreach(var source in pending.Values) source.Dispose(); }
        }
    }
}
