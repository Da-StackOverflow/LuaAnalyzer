using LuaAnalyzer.Analysis;
using System.Net;
using System.Net.Sockets;
namespace LuaAnalyzer.Lsp;

public static class ServerCommand
{
    public static async Task<int> RunAsync(string[] args,TextWriter error,CancellationToken token=default)
    {
        try
        {
            args=CommandInputs.Expand(args);
            string mode="stdio",logPath=null,level="info",resources=null,editor=null;
            var ip=IPAddress.Loopback;
            ushort port=5007;
            bool loadStandardLibrary=true;
            var seen=new HashSet<string>();
            for(int i=0;i<args.Length;i++)
            {
                if(i==0 && args[i]=="--lsp") continue;
                var key=args[i]=="-c"?"--communication":args[i];
                if(!seen.Add(key) || ++i>=args.Length || args[i].StartsWith('-') || string.IsNullOrWhiteSpace(args[i]))
                    throw new ArgumentException("Invalid server option: "+key);
                var value=args[i];
                switch(key)
                {
                    case "--communication" when value.ToLowerInvariant() is "tcp" or "stdio": mode=value.ToLowerInvariant(); break;
                    case "--ip" when IPAddress.TryParse(value,out var address) && IPAddress.IsLoopback(address): ip=address;break;
                    case "--port" when ushort.TryParse(value,out var number) && number!=0: port=number;break;
                    case "--log-level" when value.ToLowerInvariant() is "info" or "warn" or "error" or "debug": level=value.ToLowerInvariant();break;
                    case "--load-stdlib" when bool.TryParse(value,out var enabled): loadStandardLibrary=enabled;break;
                    case "--editor" when value is "vscode" or "intellij" or "neovim": editor=value;break;
                    case "--resources-path":
                        if(!value.Equals("none",StringComparison.OrdinalIgnoreCase))
                        {
                            if(!Directory.Exists(value)) throw new DirectoryNotFoundException(value);
                            resources=Path.GetFullPath(value);
                        }
                        break;
                    case "--log-path": logPath=value.Equals("none",StringComparison.OrdinalIgnoreCase)?null:value;break;
                    default: throw new ArgumentException("Invalid server option or value: "+key);
                }
            }
            using var log=logPath==null?null:new StreamWriter(logPath,true){AutoFlush=true};
            void Info(string message) { if(level is "info" or "debug") log?.WriteLine(message); }
            var server=new LspServer { Editor=editor,LoadStandardLibrary=loadStandardLibrary,StandardDocs=resources==null?null:new StandardDocumentation(resources) };
            if(mode=="stdio")
            {
                Info("Starting stdio");
                await server.RunAsync(Console.OpenStandardInput(),Console.OpenStandardOutput(),token);
            }
            else
            {
                using var listener=new TcpListener(ip,port);
                listener.Start(1);
                Info("Listening on "+listener.LocalEndpoint);
                using var client=await listener.AcceptTcpClientAsync(token);
                listener.Stop();
                using var stream=client.GetStream();
                Info("Client connected");
                await server.RunAsync(stream,stream,token);
            }
            Info("Server exited: "+server.ExitCode);
            return server.ExitCode;
        }
        catch(Exception e) when(e is IOException or SocketException or ArgumentException or UnauthorizedAccessException or NotSupportedException or YamlDotNet.Core.YamlException)
        {error.WriteLine(e.Message);return 2;}
    }
}
