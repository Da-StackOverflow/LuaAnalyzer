using System.Net;
using System.Text;
using System.Text.RegularExpressions;
namespace LuaAnalyzer.Analysis;

public static class HtmlDocumentation
{
    private sealed record Entry(string Kind,string Name,string Heading,string Description,List<(string Label,string Type)> Members);

    private static IEnumerable<Entry> Entries(SemanticModel model)
    {
        foreach(var c in model.Classes.OrderBy(c=>c.Name,StringComparer.Ordinal))
        {
            var title=c.Name+(c.Generics.Count==0 ? "" : "<"+string.Join(", ",c.Generics)+">");
            var members=c.BaseTypes.Select(t=>("Extends",t.DisplayName)).ToList();
            members.AddRange(c.Fields.Where(f=>f.Visibility!="private").Select(f=>(f.Name+(f.Optional?"?":""),f.Type.DisplayName)));
            yield return new(c.IsInterface?"Interface":"Class",c.Name,title,c.Description,members);
        }
        foreach(var e in model.Enums) yield return new("Enum",e.Name,e.Name,null,e.Fields.Select(f=>(f.Name,"")).ToList());
        foreach(var a in model.Aliases) yield return new("Alias",a.Name,a.Name,null,[("Type",a.Type.DisplayName)]);
        static Entry Function(string name,FunctionType fn)=>new("Function",name,name,null,
            fn.Overloads.Prepend(fn).Select((s,i)=>(i==0?"Signature":"Overload",s.DisplayName)).ToList());
        var exported=Workspace.InferExportType(model);
        if(exported is ModuleType module) exported=module.ExportType;
        if(exported is FunctionType direct) yield return Function("default",direct);
        if(exported is ObjectType table)
            foreach(var field in table.Fields.Where(f=>f.Name!=null).OrderBy(f=>f.Name,StringComparer.Ordinal))
                yield return field.ValueType is FunctionType fn ? Function(field.Name,fn) : new("Export",field.Name,field.Name,null,[("Type",field.ValueType.DisplayName)]);
        foreach(var global in model.RootScope.Symbols.Where(s=>s.Kind==SymbolKind.Global && s.Type is FunctionType))
            yield return Function(global.Name,(FunctionType)global.Type);
    }

    public static string Render(IEnumerable<(string Module,SemanticModel Model)> modules)
    {
        static string H(string text)=>WebUtility.HtmlEncode(text ?? "");
        var docs=modules.OrderBy(x=>x.Module,StringComparer.Ordinal).Select((x,i)=>(x.Module,Id:$"m{i}",Items:Entries(x.Model).Select((entry,k)=>(Entry:entry,Id:$"m{i}-s{k}")).ToArray())).ToArray();
        var links=docs.SelectMany(m=>m.Items).Where(x=>x.Entry.Kind is "Class" or "Interface" or "Alias" or "Enum")
            .GroupBy(x=>x.Entry.Name).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single().Id);
        var html=new StringBuilder("""
            <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Lua API</title><style>
            [hidden]{display:none!important}*{box-sizing:border-box}body{margin:0;display:grid;grid-template-columns:18rem minmax(0,1fr);font:16px/1.6 system-ui;color:#172f42;background:#f6f8fa}nav{background:#132c3b;color:white;padding:2rem;position:sticky;top:0;height:100vh;overflow:auto}a{color:#006960;text-decoration:none}a:hover{text-decoration:underline}nav a{display:block;color:#cef1ec;overflow-wrap:anywhere}nav b{display:block;margin-top:1rem}input{width:100%;padding:.65rem;border:0;border-radius:5px}main{max-width:68rem;padding:1rem 5vw 5rem}article{background:white;border:1px solid #dbe4e9;border-radius:10px;margin:1rem 0;padding:1.2rem;overflow-wrap:anywhere}h3{margin:0}small{color:#547286;letter-spacing:.08em}dl{display:grid;grid-template-columns:30% 70%}dt,dd{margin:0;padding:.4rem;border-top:1px solid #edf1f4}code{white-space:pre-wrap}article:target{border-color:#00776d}section{scroll-margin-top:1rem}@media(max-width:720px){body{display:block}nav{height:auto;position:static;max-height:40vh}}
            </style><body><nav><h1>Lua API</h1><input id="q" type="search" aria-label="Filter API" placeholder="Filter API">
            """);
        foreach(var m in docs)
        {
            html.Append($"<div><b><a href=\"#{m.Id}\">{H(m.Module)}</a></b>");
            foreach(var item in m.Items) html.Append($"<a href=\"#{item.Id}\">{H(item.Entry.Name)}</a>");
            html.Append("</div>");
        }
        html.Append("</nav><main>");
        foreach(var m in docs)
        {
            var local=new Dictionary<string,string>(links);
            foreach(var item in m.Items.Where(x=>x.Entry.Kind is "Class" or "Interface" or "Alias" or "Enum")) local[item.Entry.Name]=item.Id;
            string TypeText(string text)
            {
                var result=new StringBuilder(); int pos=0;
                foreach(Match word in Regex.Matches(text,@"[A-Za-z_][A-Za-z_0-9.]*"))
                {
                    result.Append(H(text[pos..word.Index]));
                    result.Append(local.TryGetValue(word.Value,out var id)?$"<a href=\"#{id}\">{H(word.Value)}</a>":H(word.Value));
                    pos=word.Index+word.Length;
                }
                return result.Append(H(text[pos..])).ToString();
            }
            html.Append($"<section id=\"{m.Id}\"><h2>{H(m.Module)}</h2>");
            foreach(var (entry,id) in m.Items)
            {
                html.Append($"<article id=\"{id}\"><small>{entry.Kind}</small><h3>{H(entry.Heading)}</h3>");
                if(!string.IsNullOrEmpty(entry.Description)) html.Append($"<p>{H(entry.Description)}</p>");
                html.Append("<dl>");
                foreach(var (label,type) in entry.Members) html.Append($"<dt>{H(label)}</dt><dd><code>{TypeText(type)}</code></dd>");
                html.Append("</dl></article>");
            }
            html.Append("</section>");
        }
        return html.Append("""
            </main><script>
            document.querySelector('#q').addEventListener('input',event=>{
              const term=event.target.value.trim().toLowerCase();
              for(const section of document.querySelectorAll('section')){
                const match=section.querySelector('h2').textContent.toLowerCase().includes(term);
                let show=match;
                for(const item of section.querySelectorAll('article')){
                  item.hidden=!match&&!item.textContent.toLowerCase().includes(term);
                  document.querySelector(`a[href="#${item.id}"]`).hidden=item.hidden;
                  show ||= !item.hidden;
                }
                section.hidden=!show;
                document.querySelector(`a[href="#${section.id}"]`).closest('div').hidden=!show;
              }
            });
            </script></body></html>
            """).ToString();
    }
}
