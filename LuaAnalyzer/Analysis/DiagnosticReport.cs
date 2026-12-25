using LuaAnalyzer.Parser;
using System.Text.Json;
namespace LuaAnalyzer.Analysis;

public static class DiagnosticReport
{
    public static int Write(IEnumerable<(string Path, SemanticModel Model)> files, TextWriter output, bool json)
    {
        var rows = new List<object>();
        bool errors = false;
        foreach (var (path,model) in files.OrderBy(f=>f.Path,StringComparer.Ordinal))
        {
            var text = model.SyntaxTree.Root.GetText();
            var index = LineIndex.Parse(text);
            foreach (var d in model.Diagnostics.OrderBy(d=>d.Range.Start).ThenBy(d=>d.Code,StringComparer.Ordinal))
            {
                var (line,column) = index.GetLineCol(d.Range.Start,text) ?? (0,0);
                errors |= d.Severity == DiagnosticSeverity.Error;
                if (json) rows.Add(new {path,line=line+1,column=column+1,length=d.Range.Length,severity=d.Severity.ToString(),code=d.Code,message=d.Message});
                else output.WriteLine($"{path}:{line+1}:{column+1}: {d.Severity} {d.Code}: {d.Message}");
            }
        }
        if (json) output.WriteLine(JsonSerializer.Serialize(rows));
        return errors ? 1 : 0;
    }
}
