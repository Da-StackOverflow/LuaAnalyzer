using LuaAnalyzer.Lsp;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
namespace LuaAnalyzer.Tests;
public class MultiRootTests
{
    [Theory]
    [InlineData("textDocument/didChange")]
    [InlineData("textDocument/didSave")]
    public async Task OpenRefreshesBothRootsButUpdatesStayLocal(string method)
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var folders=new[]{"app","app2"}.Select(name=>new {name,uri=new Uri(dir.CreateSubdirectory(name).FullName).AbsoluteUri}).ToArray();
            var a=folders[0].uri+"/main.lua";
            var b=folders[1].uri+"/main.lua";
            using var input=new MemoryStream();
            using var output=new MemoryStream();
            async Task Send(string name,object args,JsonNode id=null) => await LspIo.WriteMessageAsync(input,new RpcMessage {Method=name,Id=id,Params=JsonSerializer.SerializeToNode(args)},default);
            await Send("initialize",new {workspaceFolders=folders},1);
            foreach(var uri in new[]{a,b})
                await Send("textDocument/didOpen",new {textDocument=new {uri,text="return 1",version=1,languageId="lua"}});
            if(method=="textDocument/didChange")
                await Send(method,new {textDocument=new {uri=b,version=2},contentChanges=new[]{new {text="return 2"}}});
            else await Send(method,new {textDocument=new {uri=b}});
            input.Position=0;
            await new LspServer().RunAsync(input,output);
            output.Position=0;
            var pushes=new List<string>();
            while(await LspIo.ReadMessageAsync(output,default) is string body)
            {
                var message=JsonNode.Parse(body);
                if((string)message["method"]=="textDocument/publishDiagnostics") pushes.Add((string)message["params"]["uri"]);
            }
            Assert.Equal(4,pushes.Count);
            Assert.Equal(a,pushes[0]);
            Assert.Contains(a,pushes.GetRange(1,2));
            Assert.Contains(b,pushes.GetRange(1,2));
            Assert.Equal(b,pushes[3]);
        }
        finally { dir.Delete(true); }
    }

    [Theory]
    [InlineData("app2")]
    [InlineData("other")]
    public async Task IndependentFolders(string second)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var a = dir.CreateSubdirectory("app").FullName;
            var b = dir.CreateSubdirectory(second).FullName;
            File.WriteAllText(Path.Combine(a,"dep.lua"),"return {value=1}");
            File.WriteAllText(Path.Combine(b,"dep.lua"),"return {other=1}");
            File.WriteAllText(Path.Combine(b,".emmyrc.json"),"""{"diagnostics":{"severity":{"unused":"Error"}}}""");
            var folders = new[]{a,b}.Select(path=>new {uri=new Uri(path).AbsoluteUri,name=Path.GetFileName(path)}).ToArray();
            using var input = new MemoryStream();
            using var output = new MemoryStream();
            void Send(string method,object args,int? id=null)
            {
                var bytes = JsonSerializer.SerializeToUtf8Bytes(new {jsonrpc="2.0",id,method,@params=args});
                input.Write(Encoding.ASCII.GetBytes($"Content-Length: {bytes.Length}\r\n\r\n"));
                input.Write(bytes);
            }
            Send("initialize",new {workspaceFolders=folders},1);
            foreach(var folder in folders)
                Send("textDocument/didOpen",new {textDocument=new {uri=folder.uri+"/main.lua",text="local x=require('dep').value",version=1,languageId="lua"}});
            Send("workspace/didChangeWorkspaceFolders",new {@event=new {removed=folders.Skip(1),added=Array.Empty<object>()}});
            Send("workspace/didChangeWorkspaceFolders",new {@event=new {added=folders.Skip(1),removed=Array.Empty<object>()}});
            input.Position=0;
            await new LspServer().RunAsync(input,output);
            output.Position=0;
            var history = new List<JsonArray>[] {new(),new()};
            while(await LspIo.ReadMessageAsync(output,default) is string body)
            {
                var msg=JsonNode.Parse(body);
                if(msg["method"]==null) continue;
                var p=msg["params"];
                history[Array.FindIndex(folders,f=>f.uri+"/main.lua"==p["uri"].ToString())].Add(p["diagnostics"].AsArray());
            }
            Assert.Equal(4,history[0].Count);
            Assert.All(history[0],items=>{
                Assert.Equal(4,Assert.Single(items,d=>d["code"].ToString()=="unused")["severity"].GetValue<int>());
                Assert.DoesNotContain(items,d=>d["code"].ToString()=="undefined-field");
            });
            Assert.Equal(3,history[1].Count);
            Assert.Empty(history[1][1]);
            foreach(var items in new[]{history[1][0],history[1][2]})
            {
                Assert.Equal(1,Assert.Single(items,d=>d["code"].ToString()=="unused")["severity"].GetValue<int>());
                Assert.Contains(items,d=>d["code"].ToString()=="undefined-field");
            }
        }
        finally {dir.Delete(true);}
    }
}
