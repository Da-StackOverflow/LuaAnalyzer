using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
    private JsonNode EmmyDocument(string method,JsonNode request)
    {
        if(request?["uri"]?.GetValue<string>() is not string uri || UriToPath(uri) is not string path ||
           ServiceFor(uri)?.Workspace is not { } workspace || workspace.FindFile(path)?.Model is not { } model) return null;
        var root=model.SyntaxTree.Root;
        if(method=="emmy/syntaxTree") return new JsonObject { ["content"]=root.Dump(0) };
        return method=="emmy/annotator" ? Annotate(model,workspace.Config) : Gutters(workspace,model);
    }

    private JsonNode Annotate(SemanticModel model,Emmyrc config)
    {
        var root=model.SyntaxTree.Root;
        var text=root.GetText();
        var result=new List<(int Start,int Type,List<SourceRange> Ranges)>();
        var groups=new Dictionary<Symbol,int>();
        foreach(var symbol in Declarations(model.RootScope).Where(s=>s.Kind is SymbolKind.Local or SymbolKind.Param))
        {
            if(symbol.Syntax==null || symbol.Range.Length==0 || symbol.Range.End>text.Length ||
               !text.AsSpan(symbol.Range.Start,symbol.Range.Length).SequenceEqual(symbol.Name)) continue;
            groups[symbol]=result.Count;
            result.Add((symbol.Range.Start,symbol.Kind==SymbolKind.Param || symbol.Syntax.SyntaxKind is ForStat or ForRangeStat ? 0 : 2,[symbol.Range]));
        }
        foreach(var node in root.DescendantsAndSelf())
        {
            _requestToken.ThrowIfCancellationRequested();
            if(node.SyntaxKind==DocDescription && config.RenderDocumentationMarkup)
            {
                var marks=Emphasis(node.GetText(),node.Start).ToLookup(p=>p.Type,p=>p.Range);
                result.Add((node.Start,5,marks[5].ToList()));
                result.Add((node.Start,6,marks[6].ToList()));
            }
            if(node.SyntaxKind!=NameExpr || node.FirstToken(TkName) is not { } token) continue;
            var symbol=model.ResolveNameAt(token.Start);
            if(symbol!=null && groups.TryGetValue(symbol,out int index))
            {
                var entry=result[index];
                if(entry.Start==token.Start) continue;
                entry.Ranges.Add(token.Range);
                // The client treats loop bindings and named local functions as fixed annotation groups.
                if(symbol.Syntax.SyntaxKind is not (ForStat or ForRangeStat) && symbol.Syntax.Parent?.SyntaxKind!=LocalFuncStat &&
                   node.Parent?.SyntaxKind==AssignStat && token.Start < node.Parent.ChildTokens().FirstOrDefault(t => t.TokenKind.IsAssignOp())?.Start)
                    result[index]=(entry.Start,symbol.Kind==SymbolKind.Param?4:3,entry.Ranges);
            }
            else if(token.Text is not ("_" or "self")) result.Add((token.Start,1,[token.Range]));
        }
        return JsonSerializer.SerializeToNode(result.OrderBy(r=>r.Start).Select(r=>new {type=r.Type,ranges=r.Ranges.Distinct().Select(s=>ToRange(text,s))}),LspJson.Options);
    }

    private static IEnumerable<(int Type,SourceRange Range)> Emphasis(string text,int start)
    {
        var open=new Dictionary<(char,int),int>();
        int code=0;
        for(int i=0;i<text.Length;)
        {
            char ch=text[i];
            if(ch=='\\') { i+=2; continue; }
            if(ch is '\r' or '\n') { open.Clear(); code=0; }
            if(ch is not ('*' or '_' or '`')) { i++; continue; }
            int pos=i++;
            while(i<text.Length && text[i]==ch) i++;
            int count=i-pos;
            if(ch=='`') { if(code==0) code=count; else if(code==count) code=0; continue; }
            if(code!=0 || count>2) continue;
            var left=pos==0?' ':text[pos-1]; var right=i==text.Length?' ':text[i];
            if(ch=='_' && char.IsLetterOrDigit(left) && char.IsLetterOrDigit(right)) continue;
            if(!char.IsWhiteSpace(left) && open.Remove((ch,count),out var first))
                yield return (count==1?5:6,new SourceRange(start+first,i-first));
            else if(!char.IsWhiteSpace(right)) open[(ch,count)]=pos;
        }
    }

    private static JsonNode Gutters(Workspace workspace,SemanticModel model)
    {
        var root=model.SyntaxTree.Root;
        var text=root.GetText();
        var items=new JsonArray();
        void Add(SourceRange site,int kind,string detail,string data)
        {
            items.Add(new JsonObject { ["range"]=JsonSerializer.SerializeToNode(ToRange(text,site),LspJson.Options),["kind"]=kind,["detail"]=detail,["data"]=data });
        }
        foreach(var node in root.DescendantsAndSelf())
        {
            if(node.SyntaxKind is DocTagAlias or DocTagClass or DocTagEnum or DocTagInterface && node.FirstToken(TkName) is { } token)
            {
                if(node.SyntaxKind==DocTagAlias) Add(token.Range,2,"type alias",token.Text);
                else if(node.SyntaxKind==DocTagEnum) Add(token.Range,1,"enum",null);
                else Add(token.Range,0,"class",token.Text);
            }
            if(!workspace.Config.OverrideHint || node.SyntaxKind!=FuncStat || node.FirstChild(IndexExpr) is not { } index ||
                SemanticBuilder.NavigationKey(index) is not { } key) continue;
            var site=model.Builder.MethodSites.FirstOrDefault(s=>s.Range.Start==key.Start);
            if(site.Class==null) continue;
            var target=BaseMethod(workspace,site.Class,site.Member);
            if(target is { } parent) Add(new SourceRange(index.Start,0),5,"overrides method",$"{parent.Path}#{parent.Range.Start.Line}#0");
        }
        return items;
    }

    private static (string Path,Range Range)? BaseMethod(Workspace workspace,string owner,string member)
    {
        var files=workspace.Files.Where(f=>f.Model!=null).ToArray();
        var seen=new HashSet<string>{owner};
        var queue=new Queue<string>();
        queue.Enqueue(owner);
        while(queue.TryDequeue(out var current))
        foreach(var parent in files.SelectMany(f=>f.Model.Classes).Where(c=>c.Name==current).SelectMany(c=>c.Bases))
        {
            if(!seen.Add(parent)) continue;
            queue.Enqueue(parent);
            foreach(var file in files)
            {
                var method=file.Model.Builder.MethodSites.FirstOrDefault(s=>s.Class==parent && s.Member==member);
                var field=file.Model.Classes.Where(c=>c.Name==parent).SelectMany(c=>c.Fields).FirstOrDefault(f=>f.Name==member && f.Visibility!="private");
                if(method.Class==null && field==null) continue;
                var range=method.Class!=null ? method.Range : field.Range;
                return (file.Path,ToRange(file.Text,range));
            }
        }
        return null;
    }

    private JsonNode GutterDetail(JsonNode request)
    {
        if(request?["data"]?.GetValue<string>() is not string name) return null;
        var locations=new JsonArray();
        bool found=false;
        foreach(var service in _projects.Values.Distinct())
        {
            var files=service.Workspace.Files.Where(f=>f.Model!=null).ToArray();
            var classes=files.SelectMany(f=>f.Model.Classes.Select(c=>(File:f,Class:c))).ToArray();
            if(!classes.Any(x=>x.Class.Name==name) && !files.Any(f=>f.Model.Aliases.Any(a=>a.Name==name))) continue;
            found=true;
            var derived=new HashSet<string>{name};
            bool changed;
            do
            {
                changed=false;
                foreach(var (_,cls) in classes) if(cls.Bases.Any(derived.Contains)) changed|=derived.Add(cls.Name);
            } while(changed);
            foreach(var (file,cls) in classes.Where(x=>x.Class.Name!=name && derived.Contains(x.Class.Name)))
                locations.Add(new JsonObject { ["uri"]=PathToUri(file.Path),["line"]=ToRange(file.Text,cls.Range).Start.Line,["kind"]=0 });
        }
        return found ? new JsonObject { ["locations"]=locations } : null;
    }
}
