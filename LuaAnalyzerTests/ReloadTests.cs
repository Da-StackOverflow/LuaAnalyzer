using LuaAnalyzer.Lsp;
using System.Text;
using System.Text.Json;
using Xunit;
namespace LuaAnalyzer.Tests;

public class ReloadTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReloadPreservesBuffers(bool wrapped)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var rootUri = new Uri(dir.FullName).AbsoluteUri;
            var path = Path.Combine(dir.FullName,"main.lua");
            File.WriteAllText(path,"return 1");
            var uri = new Uri(path).AbsoluteUri;
            using var input = new MemoryStream();
            using var output = new MemoryStream();
            void Send(string method,object args,int? id=null)
            {
                var bytes=JsonSerializer.SerializeToUtf8Bytes(new {jsonrpc="2.0",id,method,@params=args});
                input.Write(Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n"));
                input.Write(bytes);
            }
            Send("initialize",new {rootUri},1);
            Send("textDocument/didOpen",new {textDocument=new {uri,languageId="lua",version=1,text="local x=1"}});
            object config = new {diagnostics=new {severity=new {unused="Error"}}};
            Send("workspace/didChangeConfiguration",new {settings=wrapped ? new {Lua=config} : config});
            Send("workspace/didChangeConfiguration",new {settings=new {runtime=new {version="invalid"}}});
            Send("workspace/didChangeWatchedFiles",new {changes=new[]{new {uri,type=2}}});
            Send("workspace/didChangeConfiguration",new {settings=new {diagnostics=new {enable=false}}});
            Send("workspace/didChangeConfiguration",new {settings=new {}});
            Send("textDocument/didClose",new {textDocument=new {uri}});
            input.Position=0;
            await new LspServer().RunAsync(input,output);
            output.Position=0;
            var levels = new List<int>();
            while(await LspIo.ReadMessageAsync(output,default) is string body)
            {
                var obj=JsonSerializer.Deserialize<JsonElement>(body);
                if(!obj.TryGetProperty("method",out var method)||method.GetString()!="textDocument/publishDiagnostics") continue;
                var items=obj.GetProperty("params").GetProperty("diagnostics");
                levels.Add(items.GetArrayLength()==0 ? 0 : Assert.Single(items.EnumerateArray()).GetProperty("severity").GetInt32());
            }
            Assert.Equal(new[]{4,1,1,0,4,0},levels);
        }
        finally { dir.Delete(true); }
    }
}
