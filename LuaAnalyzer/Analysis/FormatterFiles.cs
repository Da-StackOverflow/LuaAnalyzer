using System.Text;
using System.Text.RegularExpressions;
namespace LuaAnalyzer.Analysis;

public sealed class FormatterFiles
{
    public static IReadOnlyList<string> Discover(IEnumerable<string> inputs,IEnumerable<string> include=null)
    {
        var collector=new FormatterFiles();
        if(include!=null)collector.Include.AddRange(include);
        return collector.Collect(inputs);
    }
    internal bool Hidden, Follow, NoIgnore;
    internal bool Recursive=true;
    internal readonly List<string> Include=[], Exclude=[];
    private static readonly StringComparer Paths=OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static Regex Compile(string pattern)
    {
        var glob=pattern.Replace('\\','/');
        var re=new StringBuilder(@"\A");
        for(int i=0;i<glob.Length;i++)
        {
            switch(glob[i])
            {
                case '*':
                    if(glob.AsSpan(i).StartsWith("**/")) { re.Append("(?:.*/)?"); i+=2; }
                    else if(glob.AsSpan(i).StartsWith("**")) { re.Append(".*"); i++; }
                    else re.Append("[^/]*");
                    break;
                case '?': re.Append("[^/]"); break;
                case '[':
                    int close=glob.IndexOf(']',i+1);
                    if(close<=i+1) throw new FormatException("Invalid glob: "+pattern);
                    var chars=glob[(i+1)..close];
                    re.Append('[');
                    if(chars.StartsWith('!')) { re.Append('^'); chars=chars[1..]; }
                    re.Append(chars.Replace("^",@"\^").Replace("[",@"\[")).Append(']');
                    i=close; break;
                default: re.Append(Regex.Escape(glob[i].ToString())); break;
            }
        }
        return new Regex(re.Append(@"\z").ToString(),RegexOptions.NonBacktracking|RegexOptions.CultureInvariant);
    }

    internal List<string> Collect(IEnumerable<string> inputs)
    {
        var selected=new SortedDictionary<string,string>(Paths);
        var include=Include.Select(Compile).ToArray();
        var exclude=Exclude.Select(Compile).ToArray();
        foreach(var input in inputs)
        {
            bool folder=Directory.Exists(input);
            if(!folder && !File.Exists(input)) throw new FileNotFoundException("Path not found: "+input);
            string root=folder ? Path.GetFullPath(input) : Path.GetDirectoryName(Path.GetFullPath(input));
            var ignore=Array.Empty<Regex>();
            string baseDir=root;
            for(var dir=new DirectoryInfo(root);!NoIgnore && dir!=null;dir=dir.Parent)
            {
                var path=Path.Combine(dir.FullName,".luafmtignore");
                if(!File.Exists(path)) continue;
                baseDir=dir.FullName;
                ignore=File.ReadLines(path).Select(s=>s.Trim()).Where(s=>s.Length>0 && !s.StartsWith('#')).Select(Compile).ToArray();
                break;
            }
            void Add(string path,string physical)
            {
                if(!Hidden && Path.GetFileName(path).StartsWith('.')) return;
                if(Path.GetExtension(path).ToLowerInvariant() is not (".lua" or ".luau")) return;
                var full=Path.GetFullPath(path);
                var absolute=full.Replace('\\','/');
                var relative=Path.GetRelativePath(root,full).Replace('\\','/');
                var local=Path.GetRelativePath(baseDir,full).Replace('\\','/');
                bool Matches(Regex r)=>r.IsMatch(relative)||r.IsMatch(absolute);
                if(exclude.Any(Matches)||ignore.Any(r=>r.IsMatch(local)||Matches(r))||include.Length>0 && !include.Any(Matches)) return;
                selected.TryAdd(physical,path);
            }
            if(!folder) { Add(input,Path.GetFullPath(input)); continue; }
            var visited=new HashSet<string>(Paths);
            void Walk(string path,string physical)
            {
                if(!visited.Add(physical)) return;
                foreach(var entry in new DirectoryInfo(path).EnumerateFileSystemInfos().OrderBy(x=>x.Name,Paths))
                {
                    if(!Hidden && entry.Name.StartsWith('.')) continue;
                    var target=Path.Combine(physical,entry.Name);
                    if(entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        if(!Follow || entry.ResolveLinkTarget(true) is not {Exists:true} link) continue;
                        target=link.FullName;
                    }
                    var child=Path.Combine(path,entry.Name);
                    if(entry is DirectoryInfo)
                    {
                        if(Recursive && entry.Name is not (".git" or ".hg" or ".svn" or "node_modules" or "target")) Walk(child,target);
                    }
                    else Add(child,target);
                }
            }
            Walk(input,root);
        }
        return selected.Values.ToList();
    }
}
