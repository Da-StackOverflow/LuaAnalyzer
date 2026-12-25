using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Lsp;
using Xunit;
namespace LuaAnalyzer.Tests;

public class WatcherTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WatchLifecycle(bool dynamicRegistration)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var server = new LspServer();
            async Task<JsonNode[]> Send(string method, object args, int? id = null)
            {
                using var input = new MemoryStream();
                using var output = new MemoryStream();
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new {jsonrpc="2.0",id,method,@params=args});
                input.Write(Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n"));
                input.Write(bytes);
                input.Position = 0;
                await server.RunAsync(input,output);
                output.Position = 0;
                var messages = new List<JsonNode>();
                while(await LspIo.ReadMessageAsync(output,default) is string body) messages.Add(JsonNode.Parse(body));
                return messages.ToArray();
            }
            string PathOf(string file) => Path.Combine(dir.FullName,file);
            string Url(string file) => new Uri(PathOf(file)).AbsoluteUri;
            var capabilities = new {workspace=new {didChangeWatchedFiles=new {dynamicRegistration}}};
            await Send("initialize",new {rootUri=new Uri(dir.FullName).AbsoluteUri,capabilities},1);
            var replies = await Send("initialized",new {});
            if(dynamicRegistration)
            {
                var request = Assert.Single(replies);
                Assert.Equal("client/registerCapability",request["method"].ToString());
                Assert.NotNull(request["id"]);
                Assert.False(request.AsObject().ContainsKey("result"));
                var reg = request["params"]["registrations"][0];
                Assert.Equal("workspace/didChangeWatchedFiles",reg["method"].ToString());
                var watchers = reg["registerOptions"]["watchers"].AsArray();
                Assert.All(watchers,w=>Assert.Equal(7,w["kind"].GetValue<int>()));
                Assert.Contains(watchers,w=>w["globPattern"].ToString()=="**/*.lua");
                Assert.Contains(watchers,w=>w["globPattern"].ToString()=="**/.emmyrc.json");
            }
            else Assert.Empty(replies);
            Assert.Empty(await Send("initialized",new {}));
            void Check(JsonNode[] messages,bool missing)
            {
                var notification = Assert.Single(messages);
                Assert.Equal("textDocument/publishDiagnostics",notification["method"].ToString());
                Assert.Equal(missing,notification["params"]["diagnostics"].AsArray().Any(d=>d["code"].ToString()=="unresolved-require"));
            }
            Check(await Send("textDocument/didOpen",new {textDocument=new {uri=Url("main.lua"),languageId="lua",version=1,text="return require('dep')"}}),true);
            var created = new {uri=Url("dep.lua"),type=1};
            var deleted = new {uri=Url("dep.lua"),type=3};
            async Task Change(bool missing,params object[] changes) => Check(await Send("workspace/didChangeWatchedFiles",new {changes}),missing);
            File.WriteAllText(PathOf("dep.lua"),"return {}");
            await Change(false,created);
            File.Move(PathOf("dep.lua"),PathOf("other.lua"));
            await Change(true,deleted,new {uri=Url("other.lua"),type=1});
            File.Move(PathOf("other.lua"),PathOf("dep.lua"));
            await Change(false,new {uri=Url("other.lua"),type=3},created);
            File.Delete(PathOf("dep.lua"));
            await Change(true,deleted);
        }
        finally { dir.Delete(true); }
    }
}
