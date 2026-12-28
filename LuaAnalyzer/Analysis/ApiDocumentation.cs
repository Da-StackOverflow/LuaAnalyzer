using System.Text;
namespace LuaAnalyzer.Analysis;
public static partial class ApiDocumentation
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
            if(symbol.Kind==SymbolKind.Global || exported is not (FunctionType or ObjectType or NamedType))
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

    public static string Markdown(IEnumerable<(string Module,SemanticModel Model)> modules) => Markdown(modules,null);
    public static string Markdown(IEnumerable<(string Module,SemanticModel Model)> modules,string title)
    {
        var output=new StringBuilder("# "+System.Net.WebUtility.HtmlEncode((title ?? "Lua API").ReplaceLineEndings(" "))+"\n");
        static string Code(string text)
        {
            text=text.ReplaceLineEndings(" ");
            int run=0,longest=0;
            foreach(var ch in text) { run=ch=='`'?run+1:0; longest=Math.Max(run,longest); }
            var fence=new string('`',longest+1);
            var pad=text.StartsWith('`') || text.EndsWith('`') ? " " : "";
            return fence+pad+text+pad+fence;
        }
        foreach(var (module,model) in modules.OrderBy(p=>p.Module,StringComparer.Ordinal))
        {
            var notes=new SourceNotes(model);
            output.AppendLine().AppendLine("## "+Code(module));
            foreach(var c in model.Classes.OrderBy(c=>c.Name,StringComparer.Ordinal))
            {
                var name=c.Name+(c.Generics.Count>0?"<"+string.Join(", ",c.Generics)+">":"");
                output.AppendLine().AppendLine("### "+(c.IsInterface?"Interface ":"Class ")+Code(name));
                if(c.BaseTypes.Count>0) output.AppendLine("Extends: "+string.Join(", ",c.BaseTypes.Select(t=>Code(t.DisplayName))));
                if(!string.IsNullOrWhiteSpace(c.Description)) output.AppendLine(System.Net.WebUtility.HtmlEncode(c.Description));
                foreach(var (label,type) in ClassMembers(c,notes)) output.AppendLine("- "+Code(label+": "+type));
            }
            void Description(string text)
            {
                if(!string.IsNullOrWhiteSpace(text)) output.AppendLine(System.Net.WebUtility.HtmlEncode(text));
            }
            foreach(var e in model.Enums.OrderBy(e=>e.Name,StringComparer.Ordinal))
            {
                output.AppendLine().AppendLine("### Enum "+Code(e.Name));
                Description(SourceNotes.Description(notes.Leading(e.Range.Start)));
                foreach(var f in EnumMembers(e)) output.AppendLine("- "+Code(f.Name)+(EnumValue(e,f.Name) is string value?" = "+Code(value):""));
            }
            foreach(var a in model.Aliases.OrderBy(a=>a.Name,StringComparer.Ordinal))
            {
                output.AppendLine().AppendLine("### Alias "+Code(AliasTitle(a)));
                Description(SourceNotes.Description(notes.Leading(a.Range.Start)));
                output.AppendLine(Code(a.Type.DisplayName));
            }
            foreach(var (name,type) in PublicValues(model))
            {
                if(type is not FunctionType fn)
                {
                    output.AppendLine().AppendLine("### Export "+Code(name)).AppendLine(Code(type.DisplayName));
                    continue;
                }
                output.AppendLine().AppendLine("### Function "+Code(name));
                Description(notes.Function(name,fn));
                foreach(var (label,text) in Signatures(fn)) output.AppendLine("- "+label+": "+Code(text));
            }
        }
        return output.ToString();
    }
}
