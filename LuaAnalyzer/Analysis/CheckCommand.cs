using System.Text.Json;
using LuaAnalyzer.Parser;
using Format=LuaAnalyzer.Analysis.DiagnosticReport.Format;
namespace LuaAnalyzer.Analysis;

public static class CheckCommand
{
    public static int Run(string[] args,TextWriter output,TextWriter error)
    {
        var inputs=new List<string>();
        var configs=new List<string>();
        var ignore=new List<string>();
        var threshold=DiagnosticSeverity.Hint;
        var format=Format.Text;
        bool strict=false,verbose=false,zh=false,explicitFormat=false,upstream=false;
        string destination="stdout",locale=null;
        LuaLanguageLevel? level=null;
        string Local(string en,string cn)=>zh ? cn : en;
        try
        {
            args=CommandInputs.Expand(args);
            for(int i=0;i<args.Length;i++)
            {
                string arg=args[i];
                string Value()=>++i<args.Length && !args[i].StartsWith('-') && !string.IsNullOrWhiteSpace(args[i])
                    ? args[i] : throw new ArgumentException(Local("Missing value: ","缺少参数值：")+arg);
                if(arg is "--json" or "-f" or "--output-format")
                {
                    if(explicitFormat) throw new ArgumentException(Local("Repeated output format","重复指定输出格式"));
                    explicitFormat=true;
                }
                switch(arg)
                {
                    case "--check": break;
                    case "--upstream":upstream=true;break;
                    case "--workspace": inputs.Add(Value()); break;
                    case "--json": format=Format.FlatJson; break;
                    case "--warnings-as-errors": strict=true; break;
                    case "--verbose": verbose=true; break;
                    case "--output": destination=Value(); break;
                    case "--config" or "-c": configs.AddRange(CommandInputs.Csv(Value())); break;
                    case "--ignore" or "-i": ignore.AddRange(CommandInputs.Csv(Value())); break;
                    case "--locale": locale=Value().Replace('_','-').ToLowerInvariant(); zh=locale switch {"zh-cn" or "zh" or "zh-hk" or "zh-hant"=>true,"en" or "en-us"=>false,_=>throw new ArgumentException("Unsupported locale / 不支持的语言")}; break;
                    case "-f" or "--output-format": format=Value().ToLowerInvariant() switch
                    {
                        "json"=>Format.Json,"text"=>Format.Text,"sarif"=>Format.Sarif,"github"=>Format.Github,
                        _=>throw new ArgumentException(Local("Invalid format: ","无效输出格式：")+args[i])
                    }; break;
                    case "--severity": threshold=Value().ToLowerInvariant() switch
                    {
                        "error"=>DiagnosticSeverity.Error,"warn"=>DiagnosticSeverity.Warning,"info"=>DiagnosticSeverity.Information,"hint"=>DiagnosticSeverity.Hint,
                        _=>throw new ArgumentException(Local("Invalid severity: ","无效诊断级别：")+args[i])
                    }; break;
                    case "--lua51": level=LuaLanguageLevel.Lua51; break;
                    case "--lua52": level=LuaLanguageLevel.Lua52; break;
                    case "--lua53": level=LuaLanguageLevel.Lua53; break;
                    case "--lua54": level=LuaLanguageLevel.Lua54; break;
                    case "--lua55": level=LuaLanguageLevel.Lua55; break;
                    case "--luajit2": level=LuaLanguageLevel.LuaJit2; break;
                    case "--luajit3": level=LuaLanguageLevel.LuaJit3; break;
                    case "--luajit": level=LuaLanguageLevel.LuaJit; break;
                    default:
                        if(arg.StartsWith('-')) throw new ArgumentException(Local("Unknown option: ","未知选项：")+arg);
                        inputs.Add(arg); break;
                }
            }
            if(inputs.Count==0) throw new ArgumentException(Local("Missing input","缺少输入文件或目录"));
            bool stdout=destination.Equals("stdout",StringComparison.OrdinalIgnoreCase);
            if(!stdout && format is not (Format.Json or Format.Sarif or Format.FlatJson))
                throw new ArgumentException(Local("--output requires JSON or SARIF","--output 仅支持 JSON 或 SARIF"));
            var comparer=OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal;
            var models=new Dictionary<string,SemanticModel>(comparer);
            var paths=inputs.Select(p=>Path.GetFullPath(p)).Distinct(comparer).ToArray();
            string root=paths.Length==1 ? Directory.Exists(paths[0]) ? paths[0] : Path.GetDirectoryName(paths[0]) : Environment.CurrentDirectory;
            if(upstream && paths.Length==1 && format==Format.Github)root=paths[0];
            foreach(var path in paths)
                if(!Directory.Exists(path) && !File.Exists(path)) throw new IOException(Local("Input not found: ","找不到输入：")+path);
            foreach(var (project,_) in CommandInputs.Load(paths,configs,ignore,level))
                foreach(var file in project.Files.Where(f=>project.LibraryOf(f.Path)==null)) models.TryAdd(Path.GetFullPath(file.Path),file.Model);
            if(verbose) error.WriteLine(Local("Files analyzed: ","已分析文件数：")+models.Count);
            var files=models.Select(p=>(p.Key,p.Value));
            int Write(TextWriter sink)
            {
                int code=DiagnosticReport.Write(files,sink,format,threshold,strict,root,zh,locale,upstream);
                if(upstream && code==0)error.WriteLine("Check finished");
                return code;
            }
            if(stdout)return Write(output);
            var target=Path.GetFullPath(destination);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            using var writer=new StreamWriter(new FileStream(target,FileMode.CreateNew,FileAccess.Write));
            return Write(writer);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or JsonException or FormatException or InvalidOperationException or NotSupportedException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        {
            error.WriteLine(e.Message); return 2;
        }
    }
}
