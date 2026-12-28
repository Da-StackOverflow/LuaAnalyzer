using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class LanguageService
{
    // Labels have a separate namespace. A jump cannot leave a function or enter a sibling block.
    private static IReadOnlyList<Location> LabelLocations(SemanticModel model,string path,int start,string name,string replacement=null)
    {
        var root=model.SyntaxTree.Root;
        var current=root;
        while (current != null && current.SyntaxKind is not (LabelStat or GotoStat))
            current=current.ChildNodes().FirstOrDefault(n=>n.Start<=start && start<n.End);
        if (current?.FirstToken(LuaTokenKind.TkName)?.Start != start) return null;
        var sites=root.Descendants().Where(n=>n.SyntaxKind is LabelStat or GotoStat)
            .Where(n=>n.NameText()==name || replacement!=null && n.NameText()==replacement).ToArray();
        var declarations=sites.Where(n=>n.SyntaxKind==LabelStat).ToLookup(n=>n.Parent);
        SyntaxNode Resolve(SyntaxNode jump,string key,SyntaxNode renamed=null)
        {
            for(var block=jump.Parent;block!=null && block.SyntaxKind!=ClosureExpr;block=block.Parent)
            {
                var found=declarations[block].Where(d=>(d==renamed?replacement:d.NameText())==key).Take(2).ToArray();
                if(found.Length!=0) return found.Length==1?found[0]:null;
            }
            return null;
        }
        var target=Resolve(current,name);
        if(target==null) return [];
        if(replacement!=null && Resolve(target,replacement,target)!=target) return [];
        var result=new List<Location>();
        foreach(var site in sites)
        {
            if(site.SyntaxKind==GotoStat)
            {
                var original=Resolve(site,site.NameText());
                if(replacement!=null && Resolve(site,original==target?replacement:site.NameText(),target)!=original) return [];
                if(original!=target) continue;
            }
            else if(site!=target) continue;
            result.Add(new Location { FilePath=path??"",Name=name,Range=site.FirstToken(LuaTokenKind.TkName).Range,IsDeclaration=site==target });
        }
        return result;
    }
}
