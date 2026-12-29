using LuaAnalyzer.Parser;
using System.Text.Json;
using System.Text.RegularExpressions;
namespace LuaAnalyzer.Analysis;

internal static class CommandInputs
{
    internal static readonly StringComparer Paths=OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal;
    internal static string[] Expand(string[] args)
    {
        var result=new List<string>();
        foreach(var arg in args)
        {
            int split=arg.IndexOf('=');
            if(split>1 && arg.StartsWith('-') && arg[..split] is "--workspace" or "--config" or "-c" or "--ignore" or "-i" or "--include" or "--exclude" or "--output-format" or "-f" or "--output" or "-o" or "--site-name" or "--locale" or "--severity" or "--level" or "--spaces" or "--max-line-width" or "--color" or "--stdin-filename" or "--ip" or "--port" or "--communication" or "--log-level" or "--log-path" or "--load-stdlib" or "--editor" or "--resources-path" or "--mixin" or "--override-template")
            {
                if(split==arg.Length-1 || arg[split+1]=='-') throw new ArgumentException("Invalid option value: "+arg);
                result.Add(arg[..split]);result.Add(arg[(split+1)..]);
            }
            else result.Add(arg);
        }
        return result.ToArray();
    }
    internal static string[] Csv(string value)
    {
        var parts=value.Split(',',StringSplitOptions.TrimEntries);
        if(parts.Any(string.IsNullOrWhiteSpace)) throw new ArgumentException("Empty list entry: "+value);
        return parts;
    }
    internal static IEnumerable<(Workspace Project,string Root)> Load(IEnumerable<string> inputs,List<string> configs,List<string> ignore,LuaLanguageLevel? level=null)
    {
        var excluded=ignore.Select(FormatterFiles.Compile).ToArray();
        var settings=configs.Count==0?null:ProjectConfig.LoadFiles(configs);
        var paths=inputs.Select(p=>Path.GetFullPath(p)).Distinct(Paths).ToArray();
        foreach(var group in paths.GroupBy(p=>Directory.Exists(p)?Path.TrimEndingDirectorySeparator(p):Path.GetDirectoryName(p),Paths))
        {
            var root=group.Key;
            var directory=group.Any(Directory.Exists);
            var config=settings ?? ProjectConfig.Load(root) ?? ProjectConfig.Parse("{}");
            if(level.HasValue) config=config.WithVersion(level.Value);
            var configRoot=configs.Count==1 ? Path.GetDirectoryName(Path.GetFullPath(configs[0])) : null;
            var project=directory?Workspace.OpenProject(root,config,configRoot):new Workspace([root],emmyrc:config);
            bool Skip(string file)=>excluded.Any(pattern=>pattern.IsMatch(Path.GetRelativePath(root,file).Replace('\\','/')));
            foreach(var file in project.Files.Where(f=>Skip(f.Path)).ToArray()) project.RemoveFile(file.Path);
            foreach(var path in group.Where(p=>!Directory.Exists(p)))
            {
                if(!File.Exists(path)) throw new IOException("Input not found: "+path);
                if(!Skip(path) && project.FindFile(path)==null) project.AddFileFromDisk(path);
            }
            project.Analyze();
            yield return (project,root);
        }
    }
    internal static void Save(string target,string text,TextWriter output)
    {
        if(target==null || target.Equals("stdout",StringComparison.OrdinalIgnoreCase)) {output.Write(text);return;}
        var path=Path.GetFullPath(target);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        using var writer=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write));
        writer.Write(text);
    }
}

public static class DocumentationCommand
{
    public static int Run(string[] args,TextWriter output,TextWriter error)
    {
        try
        {
            args=CommandInputs.Expand(args);
            var configs=new List<string>();var include=new List<string>();var exclude=new List<string>();var inputs=new List<string>();
            string format=null,target=null,title=null,mixin=null,templates=null;
            bool site=false,upstream=false;
            bool verbose=false;
            for(int i=1;i<args.Length;i++)
            {
                string option=args[i];
                string Value()=>++i<args.Length && !string.IsNullOrWhiteSpace(args[i]) && !args[i].StartsWith('-') ? args[i] : throw new ArgumentException("Missing value: "+option);
                switch(option)
                {
                    case "--html" or "--json" or "--markdown" or "-f" or "--output-format":
                        if(format!=null) throw new ArgumentException("Repeated output format");
                        format=option is "-f" or "--output-format" ? Value().ToLowerInvariant() : option[2..];break;
                    case "--site-name":title=Value();break;
                    case "--site":site=true;break;
                    case "--upstream":upstream=true;break;
                    case "--mixin":mixin=Value();site=true;break;
                    case "--override-template":templates=Value();site=true;break;
                    case "--verbose":verbose=true;break;
                    case "--workspace":inputs.Add(Value());break;
                    case "--config" or "-c":configs.AddRange(CommandInputs.Csv(Value()));break;
                    case "--include":include.AddRange(CommandInputs.Csv(Value()));break;
                    case "--exclude" or "--ignore":exclude.AddRange(CommandInputs.Csv(Value()));break;
                    case "-o" or "--output":if(target!=null) throw new ArgumentException("Repeated output");target=Value();break;
                    default:if(option.StartsWith('-') || string.IsNullOrWhiteSpace(option)) throw new ArgumentException("Invalid docs argument: "+option);inputs.Add(option);break;
                }
            }
            if(upstream)
            {
                format??="html";target??="./output";
                if(format=="json")
                {
                    site=false;title=null;
                    if(!target.Equals("stdout",StringComparison.OrdinalIgnoreCase) && Path.GetExtension(target)!=".json")target=Path.Combine(target,"doc.json");
                }
                else {site=true;title??="Docs";}
            }
            format??="markdown";
            if(inputs.Count==0 || format is not ("markdown" or "html" or "json") || title!=null && format=="json") throw new ArgumentException("Invalid documentation options");
            if(site && (format=="json" || string.IsNullOrWhiteSpace(target) || target.Equals("stdout",StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("A Markdown or HTML site requires a new output directory");
            var filters=include.Select(FormatterFiles.Compile).ToArray();
            var modules=new List<(string Module,SemanticModel Model)>();
            var files=new Dictionary<SemanticModel,string>();var seen=new HashSet<string>(CommandInputs.Paths);
            Emmyrc config=null;
            foreach(var (project,root) in CommandInputs.Load(inputs,configs,exclude))
            {
                config??=project.Config;
                foreach(var f in project.Files)
                {
                    var relative=Path.GetRelativePath(root,f.Path).Replace('\\','/');
                    if(filters.Length>0 && !filters.Any(p=>p.IsMatch(relative)) || !seen.Add(Path.GetFullPath(f.Path))) continue;
                    files[f.Model]=upstream?Path.GetFullPath(f.Path).Replace('\\','/'):relative;
                    modules.Add((!upstream && inputs.Count==1 && File.Exists(inputs[0]) || string.IsNullOrEmpty(f.ModuleName)?relative:f.ModuleName,f.Model));
                }
            }
            if(verbose) error.WriteLine("Files documented: "+modules.Count);
            if(site)
            {
                var json=ApiDocumentation.Json(modules,files,config,upstream,site);
                if(format=="html") HtmlSite.Export(json,target,title,templates,mixin);
                else MarkdownSite.Export(json,target,title,templates,mixin);
                return 0;
            }
            string result=format switch {"html"=>HtmlDocumentation.Render(modules,title),"json"=>ApiDocumentation.Json(modules,files,config,upstream,site),_=>ApiDocumentation.Markdown(modules,title)};
            CommandInputs.Save(target,result,output);
            return 0;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or FormatException or NotSupportedException or RegexMatchTimeoutException)
        {error.WriteLine(e.Message);return 2;}
    }
}
