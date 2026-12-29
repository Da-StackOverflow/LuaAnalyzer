using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
namespace LuaAnalyzer.Analysis;

internal static partial class HtmlSite
{
    private sealed record Page(string Kind,string Name,string Href,JsonNode Item);
    private static string H(object value) => WebUtility.HtmlEncode(value?.ToString() ?? "");

    internal static void Export(string json,string destination,string title,string templates,string mixin)
    {
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if(Directory.Exists(root)||File.Exists(root)) throw new IOException("Expected a new site directory: "+root);
        foreach(var dir in new[]{templates,mixin})
            if(dir!=null && (!Directory.Exists(dir)||File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint)))
                throw new IOException("Invalid site input: "+dir);
        var layout=UpstreamData.Read("template/html/base.html");
        if(templates!=null)
        {
            var file=Path.Combine(templates,"base.html");
            if(File.Exists(file))
            {
                if(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))throw new IOException("Linked HTML base.html: "+file);
                layout=MarkdownSite.ExpandIncludes(templates,File.ReadAllText(file));
            }
            else if(!new[]{"index.html","item.html","macros.html"}.Any(n=>File.Exists(Path.Combine(templates,n))))throw new IOException("Expected HTML templates: "+templates);
        }
        var blocks=new Regex(@"\{%\s*block\s+(title|sidebar|content|toc)\s*%\}.*?\{%\s*endblock(?:\s+\1)?\s*%\}",RegexOptions.Singleline,TimeSpan.FromSeconds(2));
        if(!blocks.Matches(layout).Any(m=>m.Groups[1].Value=="content")) throw new FormatException("Missing HTML content block");
        var api=JsonNode.Parse(json);
        var pages=new List<Page>();
        var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var group in new[]{"types","modules","globals"})
        foreach(var item in api[group].AsArray())
        {
            var kind=group switch {"modules"=>"module","globals"=>"global",_=>item["type"].ToString()};
            var name=item["name"].ToString();
            var stem=Regex.Replace(name,@"[^\p{L}\p{N}_.-]","_").Trim('.');
            if(stem.Length==0 || Regex.IsMatch(stem,@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)",RegexOptions.IgnoreCase)) stem="_"+stem;
            var href=$"{kind}/{stem}.html";
            for(int n=2;!used.Add(href);n++) href=$"{kind}/{stem}-{n}.html";
            pages.Add(new(kind,name,href,item));
        }
        title??="Lua API";
        var links=pages.Where(p=>p.Kind is "class" or "alias" or "enum").GroupBy(p=>p.Name)
            .Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single().Href);
        string TypeText(string text)=>Regex.Replace(text??"",@"[\p{L}_][\p{L}\p{N}_.]*|[^\p{L}_]+?",m=>
            links.TryGetValue(m.Value,out var url)?$"<a href='../{url}'>{H(m.Value)}</a>":H(m.Value));
        string Navigation(string prefix)
        {
            var output=new StringBuilder();
            void Tree(IEnumerable<Page> nodes,int level,bool types)
            {
                foreach(var group in nodes.GroupBy(p=>types?p.Name.Split('.')[level]:p.Name).OrderBy(g=>g.Key,StringComparer.OrdinalIgnoreCase))
                {
                    foreach(var p in group.Where(p=>!types || p.Name.Count(c=>c=='.')==level))
                    {
                        var badge=types?$"<span class=\"kind-badge kind-{p.Kind}\" aria-hidden=\"true\">{p.Kind[..1].ToUpperInvariant()}</span>":"";
                        output.Append($"<li><a data-name=\"{H(p.Name)}\" href=\"{prefix}{H(p.Href)}\" class=\"nav-item\">{badge}<span class=\"nav-label\">{H(group.Key)}</span></a></li>");
                    }
                    var children=group.Where(p=>types && p.Name.Count(c=>c=='.')>level).ToArray();
                    if(children.Length==0)continue;
                    if(level>=96)throw new FormatException("Excessive namespace depth");
                    output.Append($"<li><details><summary class=\"group-label\"><span class=\"group-caret\" aria-hidden=\"true\"></span><span class=\"nav-label\">{H(group.Key)}</span></summary><ul>");
                    Tree(children,level+1,true);output.Append("</ul></details></li>");
                }
            }
            foreach(var group in pages.GroupBy(p=>p.Kind switch {"module"=>"Modules","global"=>"Globals",_=>"Types"}))
            {
                output.Append($"<div class=\"sidebar-category\"><div class=\"category-title\">{group.Key}<span class=\"category-count\">{group.Count()}</span></div><ul>");
                Tree(group,0,group.Key=="Types");output.Append("</ul></div>");
            }
            return output.ToString();
        }
        var nav=Navigation("../");var home=Navigation("");
        // Expand layout directives before inserting generated HTML. Never evaluate API descriptions as templates.
        var marker=Guid.NewGuid().ToString("N");
        var shell=blocks.Replace(layout,m=>marker+m.Groups[1].Value+marker);
        var slots=new Regex(marker+"(title|sidebar|content|toc)"+marker,RegexOptions.CultureInvariant);
        var indexShell=CompilePage(layout,templates,"index.html",shell);
        var itemShell=CompilePage(layout,templates,"item.html",shell);
        var navigation=NavigationModel(pages);
        var context=new JsonObject { ["site_name"]=title,["nav"]=navigation };
        if(templates!=null) foreach(var group in new[]{"types","modules","globals"}) context[group]=api[group].DeepClone();
        string Render(Page page,string body)
        {
            context["root_prefix"]=page==null?"":"../";
            var trusted=new HashSet<JsonNode>(ReferenceEqualityComparer.Instance);
            navigation["sidebar_html"]=page==null?home:nav;
            trusted.Add(navigation["sidebar_html"]);
            context["doc"]=page==null?null:PageModel(page,title,TypeText,trusted);
            var frame=MarkdownSite.Render(page==null?indexShell:itemShell,context,false,html:true,trusted:trusted);
            return slots.Replace(frame,m=>m.Groups[1].Value switch
            {
                "title"=>page==null?H(title):H(page.Name)+" – "+H(title),
                "sidebar"=>page==null?home:nav,"content"=>body,_=>""
            });
        }
        var stage=root+".stage-"+Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(stage);
        try
        {
            UpstreamData.ExportStatic(stage);
            var search=pages.OrderBy(p=>p.Kind switch {"module"=>1,"global"=>2,_=>0}).ThenBy(p=>p.Name,StringComparer.OrdinalIgnoreCase).Select(p=>new {name=p.Kind is "module" or "global"?p.Name:p.Kind+" "+p.Name,kind=p.Kind,href=p.Href});
            File.WriteAllText(Path.Combine(stage,"static","search-index.js"),"window.SEARCH_INDEX = "+JsonSerializer.Serialize(search)+";");
            File.WriteAllText(Path.Combine(stage,"index.html"),Render(null,$"<h1>{H(title)}</h1>"+home));
            foreach(var p in pages)
            {
                Directory.CreateDirectory(Path.Combine(stage,p.Kind));
                if(itemShell!=shell)
                {
                    File.WriteAllText(Path.Combine(stage,p.Href),Render(p,""));
                    continue;
                }
                var body=new StringBuilder($"<h1>{H(p.Kind)} {H(p.Name)}</h1>");
                void Describe(JsonNode item)
                {
                    if((item["literal"]??item["typ"]) is {} typ) body.Append($"<pre><code>{TypeText(typ.ToString())}</code></pre>");
                    if(item["bases"] is JsonArray {Count:>0} bases) body.Append("<p>Extends: "+string.Join(", ",bases.Select(b=>TypeText(b.ToString())))+"</p>");
                    if(item["deprecated"]?.GetValue<bool>()==true) body.Append("<strong>Deprecated</strong> "+H(item["deprecation_reason"]));
                    if(item["description"] is {} desc) body.Append("<p>"+H(desc).ReplaceLineEndings("<br>")+"</p>");
                    if((item["signature"]??item)["overloads"] is JsonArray overloads)
                        foreach(var o in overloads) body.Append("<pre><code>"+TypeText(o.ToString())+"</code></pre>");
                }
                Describe(p.Item);
                if(p.Item["members"] is JsonArray members)
                    foreach(var member in members)
                    {
                        body.Append($"<section><h2>{H(member["name"])}</h2>");Describe(member);body.Append("</section>");
                    }
                File.WriteAllText(Path.Combine(stage,p.Href),Render(p,body.ToString()));
            }
            if(mixin!=null)
                foreach(var source in Directory.EnumerateFiles(mixin,"*",new EnumerationOptions {RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false}))
                {
                    if(Path.GetFullPath(source).StartsWith(stage+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) continue;
                    var relative=Path.GetRelativePath(mixin,source);
                    if(relative.Split(Path.DirectorySeparatorChar).Any(s=>s is ".." or "." or "" || s.Contains(':'))) throw new IOException("Invalid mixin path");
                    var target=Path.Combine(stage,relative);Directory.CreateDirectory(Path.GetDirectoryName(target));File.Copy(source,target,true);
                }
            SitePublication.Publish(stage,root);
        }
        catch { if(Directory.Exists(stage)) Directory.Delete(stage,true);throw; }
    }
}
