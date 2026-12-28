using LuaAnalyzer.Parser;
using System.Text.Json;
namespace LuaAnalyzer.Analysis;

public static class DiagnosticReport
{
    public enum Format { Text, FlatJson, Json, Sarif, Github }
    public static int Write(IEnumerable<(string Path, SemanticModel Model)> files, TextWriter output, bool json)
        => Write(files,output,json ? Format.FlatJson : Format.Text);

    private static string Chinese(string code,string message)
    {
        if(message=="Implicit self is never used; use '.' instead of ':'.") return "未使用隐式参数 self，请用点号代替冒号。";
        if(message=="A path reaches the end of the function without returning a value.") return "存在未返回值就到达函数末尾的执行路径。";
        var (pattern,translation)=code switch
        {
            "undefined-global"=>(@"^undefined global '(.+)'$","未定义的全局变量 '$1'"),
            "undefined-doc-param"=>(@"^Undefined doc param: '(.+)'\.$","文档参数 '$1' 未定义。"),
            "undefined-field"=>(@"^Undefined export field `(.+)`\.$","未定义的导出字段 `$1`。"),
            "redefined-local"=>(@"^Redefined local variable '(.+)'\.$","重复定义局部变量 '$1'。"),
            "unused"=>(@"^(.+) is never used; prefix it with an underscore: _\1\.$","未使用 $1，可将其改名为 _$1。"),
            "missing-return-value"=>(@"^Expected at least (\d+) return value\(s\), got (\d+)\.$","至少需要 $1 个返回值，实际为 $2 个。"),
            "redundant-return-value"=>(@"^Expected at most (\d+) return value\(s\), got (\d+)\.$","最多允许 $1 个返回值，实际为 $2 个。"),
            _=>(null,null)
        };
        return pattern==null ? message : System.Text.RegularExpressions.Regex.Replace(message,pattern,translation);
    }
    static string Escape(string value) => value.Replace("%","%25").Replace("\r","%0D").Replace("\n","%0A");

    public static int Write(IEnumerable<(string Path, SemanticModel Model)> files, TextWriter output, Format format,
        DiagnosticSeverity threshold=DiagnosticSeverity.Hint, bool warningsAsErrors=false, string root=null,bool chinese=false)
    {
        var rows=new List<object>();
        bool errors=false;
        foreach(var (path,model) in files.OrderBy(f=>f.Path,StringComparer.Ordinal))
        {
            var text=model.SyntaxTree.Root.GetText();
            var index=LineIndex.Parse(text);
            var diagnostics=new List<object>();
            foreach(var d in model.Diagnostics.OrderBy(d=>d.Range.Start).ThenBy(d=>d.Code,StringComparer.Ordinal))
            {
                if(d.Severity>threshold) continue;
                errors |= d.Severity==DiagnosticSeverity.Error || warningsAsErrors && d.Severity==DiagnosticSeverity.Warning;
                var (line,col)=index.GetLineCol(d.Range.Start,text) ?? (0,0);
                var (el,ec)=index.GetLineCol(d.Range.End,text) ?? (line,col);
                var level=d.Severity switch { DiagnosticSeverity.Error=>"error", DiagnosticSeverity.Warning=>"warning", _=>"note" };
                var localized=chinese ? Chinese(d.Code,d.Message) : d.Message;
                switch(format)
                {
                    case Format.Text:
                        output.WriteLine($"{path}:{line+1}:{col+1}: {d.Severity} {d.Code}: {localized}");
                        break;
                    case Format.FlatJson:
                        rows.Add(new {path,line=line+1,column=col+1,length=d.Range.Length,severity=d.Severity.ToString(),code=d.Code,message=localized});
                        break;
                    case Format.Json:
                        var range=new {start=new {line,character=col},end=new {line=el,character=ec}};
                        diagnostics.Add(new {range,severity=(int)d.Severity,code=d.Code,message=localized});
                        break;
                    case Format.Github:
                        var file=root==null ? path : Path.GetRelativePath(root,path);
                        file=Escape(file.Replace('\\','/')).Replace(":","%3A").Replace(",","%2C");
                        var command=level=="note" ? "notice" : level;
                        output.WriteLine($"::{command} file={file},line={line+1},col={col+1},endLine={el+1},endColumn={ec+1}::{Escape(localized)}");
                        break;
                    case Format.Sarif:
                        var region=new {startLine=line+1,startColumn=col+1,endLine=el+1,endColumn=ec+1};
                        var artifactLocation=new {uri=new Uri(Path.GetFullPath(path)).AbsoluteUri};
                        var locations=new[]{new {physicalLocation=new {artifactLocation,region}}};
                        rows.Add(new {ruleId=d.Code,level,message=new {text=localized},locations});
                        break;
                    default: throw new ArgumentOutOfRangeException(nameof(format));
                }
            }
            if(format==Format.Json) rows.Add(new {file=path,diagnostics});
        }
        if(format==Format.Sarif)
        {
            var driver=new {name="LuaAnalyzer",version=typeof(DiagnosticReport).Assembly.GetName().Version.ToString()};
            var runs=new[]{new {tool=new {driver},columnKind="utf16CodeUnits",results=rows}};
            output.WriteLine(JsonSerializer.Serialize(new {version="2.1.0",runs}));
        }
        else if(format is Format.Json or Format.FlatJson) output.WriteLine(JsonSerializer.Serialize(rows));
        return errors ? 1 : 0;
    }
}
