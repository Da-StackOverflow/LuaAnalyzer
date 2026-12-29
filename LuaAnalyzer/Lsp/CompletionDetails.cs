using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Lsp;
public sealed partial class LspServer
{
    private bool ResolveRichCompletion(LanguageService service,SemanticModel model,string text,int offset,JsonObject item,string label,CompletionItem candidate)
    {
        bool Set(string detail,string doc)
        {
            item["detail"]=detail;item.Remove("documentation");
            if(!string.IsNullOrWhiteSpace(doc))item["documentation"]=new JsonObject{["kind"]=_completionFormat,["value"]="\n"+doc.Trim().TrimStart('-','#',' ').Trim()};
            return true;
        }
        string Count(int n)=>n>0?" (+"+n+" overloads)":"";
        var before=text[..offset];var key=label.TrimEnd(' ','=');var scope=model.RootScope.InnermostAt(offset);
        var access=Regex.Match(before,@"(\w+)[.:]\w*$");
        var table=Regex.Match(before,@"local\s+(\w+)\s*=\s*\{[^}]*$");
        if(access.Success || table.Success)
        {
            var name=(access.Success?access:table).Groups[1].Value;var variable=scope.Lookup(name) ?? service.Symbols.FindValue(name);
            var type=variable?.Type ?? LuaType.Named(name);
            if(variable?.Syntax?.Parent is {} owner && model.Builder.FindLeadingDocs(owner).SelectMany(d=>d.ChildrenOfKind(DocTagClass)).LastOrDefault()?.NameText() is {} declared)type=LuaType.Named(declared);
            var field=ClassMembers.Resolve(type,service.Symbols.FindClass).FirstOrDefault(f=>f.Name==key);
            var cls=service.Symbols.FindClass(field?.DeclaringClass ?? ClassMembers.Name(type));
            if(cls?.FilePath!=null && service.Workspace.FindFile(cls.FilePath) is {} source)
            {
                bool inside=false;var tags=new List<SyntaxNode>();
                foreach(var tag in source.Model.SyntaxTree.Root.Descendants())
                {
                    _requestToken.ThrowIfCancellationRequested();
                    if(tag.SyntaxKind==DocTagClass)inside=tag.NameText()==cls.Name;
                    if(inside && tag.SyntaxKind==DocTagField && tag.FirstToken(LuaTokenKind.TkName)?.Text==key)tags.Add(tag);
                }
                if(tags.Count>0 && DocTypeBinder.Bind(tags[0].ChildNodes().FirstOrDefault()) is FunctionType fn)
                {
                    bool method=fn.Params.FirstOrDefault() is {Name:"self"} first && (first.Type.DisplayName=="self" || ClassMembers.Name(first.Type)==cls.Name || ClassMembers.Name(first.Type)==ClassMembers.Name(type));
                    return Set((method?"(method) ":"(field) ")+cls.Name.Split('.').Last()+(method?":":".")+key+HoverSignature(fn,method)+Count(tags.Count-1),tags[0].TagDescription()?.GetText());
                }
            }
            if(candidate?.Type is FunctionType function)
            {
                foreach(var f in service.Workspace.Files.Where(f=>f.Model!=null))
                {
                    _requestToken.ThrowIfCancellationRequested();
                    var stat=f.Model.SyntaxTree.Root.Descendants().LastOrDefault(n=>n.SyntaxKind==FuncStat && n.FirstChild(IndexExpr)?.GetText()==name+"."+key);
                    if(stat==null)continue;
                    var docs=f.Model.Builder.FindLeadingDocs(stat).SelectMany(d=>d.ChildrenOfKind(DocDescription)).Select(d=>d.GetText().Trim()).Where(t=>t.Length>0);
                    return Set("function "+name+"."+key+HoverSignature(function,false),string.Join("\n",docs));
                }
            }
        }
        if(candidate?.Type is FunctionType local && scope.Lookup(key) is {Kind:SymbolKind.Local} symbol)
            return Set("local function "+key+HoverSignature(local,false)+Count(local.Overloads.Count),symbol.Syntax?.Parent is {} declaration ? model.Builder.FindLeadingDocs(declaration).FirstOrDefault()?.FirstChild(DocDescription)?.GetText():null);
        return false;
    }
}
