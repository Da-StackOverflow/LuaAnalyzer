using LuaAnalyzer.Parser;
using System.Text;
using System.Text.Json;
namespace LuaAnalyzer.Analysis;

public static class FormatterCommand
{
    public static int Run(string[] args,TextReader input,TextWriter output,TextWriter error)
    {
        try { return Execute(args,input,output); }
        catch(Exception ex) when(ex is FormatException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException)
        {
            error.WriteLine(ex.Message);
            return 2;
        }
    }

    private static int Execute(string[] args,TextReader input,TextWriter output)
    {
        args=CommandInputs.Expand(args);
        bool color=!Console.IsErrorRedirected, inline=false;
        var files=new List<string>();
        var collector=new FormatterFiles();
        bool stdin=false,verify=false,check=false,list=false,json=false,tab=false,write=false;
        string filename=null,destination=null,configFile=null,init=null,explain=null;
        bool dump=false;
        int? width=null,limit=null;
        LuaLanguageLevel? level=null;
        bool rustDefaults=false,unified=false;
        for(int i=0;i<args.Length;i++)
        {
            string flag=args[i];
            string Value()=>++i<args.Length && !args[i].StartsWith('-') ? args[i] : throw new FormatException("Missing value: "+flag);
            int Number(int min,int max)=>int.TryParse(Value(),out var n) && n>=min && n<=max ? n : throw new FormatException("Invalid value: "+flag);
            switch(flag)
            {
                case "--format": break;
                case "--inline": inline=true; break;
                case "--unified": unified=true;break;
                case "--color": color=Value().ToLowerInvariant() switch
                {
                    "always"=>true,"never"=>false,"auto"=>!Console.IsErrorRedirected,
                    _=>throw new FormatException("Expected auto, always or never")
                }; break;
                case "--luajit2": level=LuaLanguageLevel.LuaJit2; break;
                case "--rust-defaults": rustDefaults=true; break;
                case "--luajit3": level=LuaLanguageLevel.LuaJit3; break;
                case "--dump-default-config": dump=true; break;
                case "--init": init=i+1<args.Length && !args[i+1].StartsWith('-') ? Value() : "luafmt.toml"; break;
                case "--explain-config": explain=Value(); break;
                case "--recursive": collector.Recursive=true; break;
                case "--no-recursive": collector.Recursive=false; break;
                case "--include-hidden": collector.Hidden=true; break;
                case "--follow-symlinks": collector.Follow=true; break;
                case "--no-ignore": collector.NoIgnore=true; break;
                case "--include": collector.Include.Add(Value()); break;
                case "--exclude": collector.Exclude.Add(Value()); break;
                case "--level":
                    var version=Value().Replace("-","");
                    if(!Enum.GetNames<LuaLanguageLevel>().Contains(version,StringComparer.OrdinalIgnoreCase))
                        throw new FormatException("Invalid Lua level: "+version);
                    level=Enum.Parse<LuaLanguageLevel>(version,true);
                    break;
                case "--stdin": stdin=true; break;
                case "--stdin-filename": filename=Value(); break;
                case "--check": check=true; break;
                case "--verify": verify=true; break;
                case "--list-different": list=true; break;
                case "--json": json=true; break;
                case "--tab": tab=true; break;
                case "--write": write=true; break;
                case "--output" or "-o": destination=Value(); break;
                case "--config" or "-c": configFile=Value(); break;
                case "--spaces": width=Number(1,32); break;
                case "--max-line-width": limit=Number(0,int.MaxValue); break;
                case "--lua51": level=LuaLanguageLevel.Lua51; break;
                case "--lua52": level=LuaLanguageLevel.Lua52; break;
                case "--lua53": level=LuaLanguageLevel.Lua53; break;
                case "--lua54": level=LuaLanguageLevel.Lua54; break;
                case "--lua55": level=LuaLanguageLevel.Lua55; break;
                case "--luajit": level=LuaLanguageLevel.LuaJit; break;
                default:
                    if(flag.StartsWith('-')) throw new FormatException("Unknown formatter option: "+flag);
                    files.Add(flag); break;
            }
        }
        var defaults=rustDefaults ? FormatterSettings.RustDefaults : new FormatterSettings();
        FormatterSettings Effective(string path)
        {
            var s=configFile==null ? FormatterSettings.ForFile(path,defaults) : FormatterSettings.Load(configFile,defaults);
            return s with {SyntaxLevel=level ?? s.SyntaxLevel,Width=width ?? s.Width,Spaces=width!=null || !tab && s.Spaces,MaxLineWidth=limit ?? s.MaxLineWidth};
        }
        if(dump || init!=null || explain!=null)
        {
            if(new[]{dump,init!=null,explain!=null}.Count(x=>x)!=1 || files.Count!=0 || stdin || write || check || list || destination!=null || tab && width!=null)
                throw new FormatException("Conflicting configuration options");
            if(explain!=null)
            {
                var settings=Effective(Directory.Exists(explain) ? Path.Combine(explain,"input.lua") : explain);
                output.WriteLine("# source: "+(settings.SourcePath ?? "defaults"));
                output.Write(settings.ToToml());
            }
            else if(dump) output.Write(defaults.ToToml());
            else
            {
                using var file=new FileStream(init,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                using var writer=new StreamWriter(file,new UTF8Encoding(false));
                writer.Write(defaults.ToToml());
            }
            return 0;
        }
        stdin |= files.Count==0;
        if(stdin && files.Count>0 || !stdin && filename!=null || tab && width!=null || json && !check && !list ||
           write && (stdin || destination!=null || list || check) || destination!=null && (files.Count>1 || list || check))
            throw new FormatException("Conflicting formatter options");
        if(stdin) files.Add(filename ?? "stdin.lua");
        else files=collector.Collect(files);
        if(destination!=null && files.Count!=1) throw new FormatException("--output requires one selected input");
        // Resolve syntax per input file, after applying CLI overrides.
        var changed=new List<string>();
        var details=new List<object>();
        var pending=new List<(string Path,string Text,Encoding Encoding)>();
        foreach(var path in files)
        {
            var settings=Effective(path);
            var parser=settings.ResolveParser();
            string Format(string value)=>LuaFormatter.Format(value,parser,settings.Width,settings.Spaces,
                maxLineWidth:settings.MaxLineWidth,layout:settings.Layout);
            string original;
            Encoding encoding=new UTF8Encoding(false,true);
            if(stdin) original=input.ReadToEnd();
            else
            {
                var bytes=File.ReadAllBytes(path);
                int prefix=bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
                if(prefix!=0) encoding=new UTF8Encoding(true,true);
                original=encoding.GetString(bytes,prefix,bytes.Length-prefix);
            }
            var formatted=rustDefaults?CheckText(original,path,settings).Formatted:Format(original);
            if(verify && formatted!=Format(formatted)) throw new FormatException("Formatting is not idempotent: "+path);
            if(original!=formatted)
            {
                changed.Add(path);
                if(json) details.Add(new {path,changed_line_ranges=ChangedLines(original,formatted)});
                if(write) pending.Add((path,formatted,encoding));
                if(!json && list) output.WriteLine(path);
                else if(!json && check && (unified || rustDefaults))
                    output.Write(UnifiedDiff.Render(stdin?null:Path.GetRelativePath(Environment.CurrentDirectory,path),original,formatted,3,color,inline));
                else if(!json && check)
                {
                    output.WriteLine("--- "+path);
                    output.WriteLine("+++ "+path+" (formatted)");
                    Diff(output,original,formatted,color,inline);
                }
            }
            if(destination!=null) pending.Add((destination,formatted,encoding));
            else if(!write && !check && !list) output.Write(formatted);
        }
        foreach(var item in pending) File.WriteAllText(item.Path,item.Text,item.Encoding);
        if(json) output.WriteLine(JsonSerializer.Serialize(new { total=files.Count,changed=changed.Count,files=changed,details }));
        return (check || list) && changed.Count>0 ? 1 : 0;
    }

    private static IEnumerable<(int Begin,int End)> Differences(string[] a,string[] b)
    {
        int size=Math.Max(a.Length,b.Length);
        for(int i=0;i<size;)
        {
            if(i<a.Length && i<b.Length && a[i]==b[i]) { i++; continue; }
            int begin=i++;
            while(i<size && (i>=a.Length || i>=b.Length || a[i]!=b[i])) i++;
            yield return (begin,i);
        }
    }

    public sealed record LineChange(int start_line,int end_line);
    public sealed record SyntaxIssue(int Line,int Column,string Message);
    public sealed record CheckResult(string Formatted,bool Changed,LineChange[] ChangedLineRanges,SyntaxIssue SyntaxError,string ConfigPath);
    public static CheckResult CheckText(string text,string path=null,FormatterSettings settings=null)
    {
        settings??=FormatterSettings.ForFile(path,FormatterSettings.RustDefaults);
        var config=settings.ResolveParser();
        var error=LuaParser.Parse(text,config).Errors.FirstOrDefault(e=>e.Kind==LuaParseErrorKind.SyntaxError);
        if(error!=null)
        {
            var pos=LineIndex.Parse(text).GetLineCol(error.Range.Start,text)??(0,0);
            return new(text,false,[],new(pos.Item1+1,pos.Item2+1,error.Message),settings.SourcePath);
        }
        var output=LuaFormatter.Format(text,config,settings.Width,settings.Spaces,maxLineWidth:settings.MaxLineWidth,layout:settings.Layout);
        return new(output,text!=output,ChangedLines(text,output).ToArray(),null,settings.SourcePath);
    }
    public static IEnumerable<LineChange> ChangedLines(string before,string after)
    {
        static string[] Lines(string text)
        {
            using var reader=new StringReader(text);
            var lines=new List<string>();
            while(reader.ReadLine() is string line) lines.Add(line);
            return lines.ToArray();
        }
        return Differences(Lines(before),Lines(after)).Select(r=>new LineChange(r.Begin+1,r.End));
    }

    private static void Diff(TextWriter writer,string before,string after,bool color,bool inline)
    {
        var a=before.Replace("\r\n","\n").Split('\n');
        var b=after.Replace("\r\n","\n").Split('\n');
        void Line(bool added,string text,string other)
        {
            if(color && inline && other!=null)
            {
                int start=0,end=text.Length,limit=Math.Min(end,other.Length);
                while(start<limit && text[start]==other[start]) start++;
                while(end>start && text.Length-end<other.Length-start && text[end-1]==other[other.Length-1-(text.Length-end)]) end--;
                if(start>0 && start<text.Length && char.IsLowSurrogate(text[start])) start--;
                if(end<text.Length && char.IsLowSurrogate(text[end])) end++;
                if(start<end) text=text[..start]+"\x1b[4m"+text[start..end]+"\x1b[24m"+text[end..];
            }
            var value=(added?"+":"-")+text;
            writer.WriteLine(color?(added?"\x1b[32m":"\x1b[31m")+value+"\x1b[0m":value);
        }
        foreach(var (first,end) in Differences(a,b))
        {
            int x=Math.Min(a.Length,end),y=Math.Min(b.Length,end);
            writer.WriteLine($"@@ -{first+1},{x-first} +{first+1},{y-first} @@");
            for(int i=first;i<x;i++) Line(false,a[i],i<y?b[i]:null);
            for(int i=first;i<y;i++) Line(true,b[i],i<x?a[i]:null);
        }
    }
}
