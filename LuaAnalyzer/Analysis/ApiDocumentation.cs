using System.Text;
namespace LuaAnalyzer.Analysis;
public static class ApiDocumentation
{
    public static string Markdown(IEnumerable<(string Module,SemanticModel Model)> modules)
    {
        var output=new StringBuilder("# Lua API\n");
        static string Code(string text) => "`"+text.Replace("`","\\`").ReplaceLineEndings(" ")+"`";
        foreach(var (module,model) in modules.OrderBy(p=>p.Module,StringComparer.Ordinal))
        {
            output.AppendLine().AppendLine("## "+Code(module));
            foreach(var c in model.Classes.OrderBy(c=>c.Name,StringComparer.Ordinal))
            {
                var name=c.Name+(c.Generics.Count>0?"<"+string.Join(", ",c.Generics)+">":"");
                output.AppendLine().AppendLine("### "+(c.IsInterface?"Interface ":"Class ")+Code(name));
                if(c.BaseTypes.Count>0) output.AppendLine("Extends: "+string.Join(", ",c.BaseTypes.Select(t=>Code(t.DisplayName))));
                if(!string.IsNullOrWhiteSpace(c.Description)) output.AppendLine(System.Net.WebUtility.HtmlEncode(c.Description));
                foreach(var field in c.Fields.Where(f=>f.Visibility!="private"))
                    output.AppendLine("- "+Code(field.Name+(field.Optional?"?":"")+": "+field.Type.DisplayName));
            }
            foreach(var e in model.Enums) output.AppendLine().AppendLine("### Enum "+Code(e.Name)).AppendLine(string.Join(", ",e.Fields.Select(f=>Code(f.Name))));
            foreach(var a in model.Aliases) output.AppendLine().AppendLine("### Alias "+Code(a.Name)).AppendLine(Code(a.Type.DisplayName));
            foreach(var f in model.RootScope.Symbols.Where(x=>x.Type is FunctionType))
            {
                var fn=(FunctionType)f.Type;
                output.AppendLine().AppendLine("### Function "+Code(f.Name));
                foreach(var signature in fn.Overloads.Prepend(fn)) output.AppendLine("- "+Code(signature.DisplayName));
            }
        }
        return output.ToString();
    }
}
