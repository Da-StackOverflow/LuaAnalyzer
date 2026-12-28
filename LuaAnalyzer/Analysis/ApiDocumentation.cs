using System.Text;
namespace LuaAnalyzer.Analysis;
public static class ApiDocumentation
{
    internal static IEnumerable<(string Name,LuaType Type)> PublicValues(SemanticModel model)
    {
        var exported=Workspace.InferExportType(model);
        if(exported is ModuleType module) exported=module.ExportType;
        if(exported is FunctionType direct) yield return ("default",direct);
        if(exported is ObjectType table)
            foreach(var field in table.Fields.Where(f=>f.Name!=null).OrderBy(f=>f.Name,StringComparer.Ordinal))
                yield return (field.Name,field.ValueType);
        foreach(var symbol in model.RootScope.Symbols.Where(s=>s.Type is FunctionType))
            if(symbol.Kind==SymbolKind.Global || exported is not (FunctionType or ObjectType))
                yield return (symbol.Name,symbol.Type);
    }

    internal static IEnumerable<(string Label,string Type)> Signatures(FunctionType function)
    {
        foreach(var fn in function.Overloads.Prepend(function))
        {
            yield return (fn==function ? "Signature" : "Overload",fn.DisplayName);
            foreach(var (name,bound) in fn.TypeParameters)
            {
                var constraint=bound==null || bound==LuaType.Any ? "" : ": "+bound.DisplayName;
                var fallback=fn.GenericDefaults.TryGetValue(name,out var value) ? " = "+value.DisplayName : "";
                yield return ("Generic",name+constraint+fallback);
            }
            foreach(var p in fn.Params)
                yield return ("Parameter",(p.Vararg ? "..." : p.Name)+(p.Optional ? "?" : "")+": "+p.Type.DisplayName);
            if(fn.ReturnRows.Length==0)
                for(int i=0;i<fn.Returns.Count;i++) yield return ("Return "+(i+1),fn.Returns[i].DisplayName);
            foreach(var row in fn.ReturnRows)
                yield return ("Return variant","("+string.Join(", ",row.Select(t=>t.DisplayName))+")");
        }
    }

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
            foreach(var (name,type) in PublicValues(model))
            {
                if(type is not FunctionType fn)
                {
                    output.AppendLine().AppendLine("### Export "+Code(name)).AppendLine(Code(type.DisplayName));
                    continue;
                }
                output.AppendLine().AppendLine("### Function "+Code(name));
                foreach(var (label,text) in Signatures(fn)) output.AppendLine("- "+label+": "+Code(text));
            }
        }
        return output.ToString();
    }
}
