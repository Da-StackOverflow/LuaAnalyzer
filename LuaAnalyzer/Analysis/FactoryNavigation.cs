using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class LanguageService
{
    private sealed record FactoryMethod(Location Location,string Signature,FunctionType Type);

    private FactoryMethod FindFactoryMethod(SemanticModel model,string path,int start,string member)
    {
        static IEnumerable<SyntaxNode> Expr(SyntaxNode n)=>n.ChildNodes().Where(c=>SemanticModel.IsExpression(c.SyntaxKind));
        static string Name(SyntaxNode n)=>n?.FirstToken(TkName)?.Text;
        static string StringValue(SyntaxNode n)=>n?.SyntaxKind==LiteralExpr && n.FirstToken(TkString) is { } t ? SemanticModel.UnquoteLuaString(t.Text) : null;
        static SyntaxNode Ancestor(SyntaxNode n,LuaSyntaxKind kind)
        {
            for(;n!=null;n=n.Parent) if(n.SyntaxKind==kind) return n;
            return null;
        }
        var access=model.SyntaxTree.Root.DescendantsAndSelf().FirstOrDefault(n=>n.SyntaxKind==IndexExpr && n.FirstToken(TkName)?.Start==start);
        if(access==null || Expr(access).FirstOrDefault() is not {SyntaxKind:NameExpr} receiver) return null;
        var owner=Name(receiver);
        if(owner=="self")
        {
            var method=Ancestor(access,FuncStat)?.FirstChild(IndexExpr);
            if(method?.FirstToken(TkColon)==null || Ancestor(access,ClosureExpr)?.Start!=method.Parent.FirstChild(ClosureExpr)?.Start) return null;
            owner=Name(method.FirstChild(NameExpr));
        }
        else if(model.ResolveNameAt(receiver.Start) is { } binding)
        {
            if(binding.Kind==SymbolKind.Param) return null;
            if(binding.Kind==SymbolKind.Local && (binding.Syntax?.Parent is not {SyntaxKind:LocalStat} declaration ||
                Expr(declaration).FirstOrDefault() is not {SyntaxKind:CallExpr} init || Name(init.FirstChild(NameExpr))!="Class")) return null;
        }
        if(owner==null) return null;
        var sources=Workspace.Files.Where(f=>f.Model!=null && !ReferenceEquals(f.Model,model) && !string.Equals(f.Path,path,StringComparison.OrdinalIgnoreCase))
            .Select(f=>(Model:f.Model,Path:f.Path)).Prepend((Model:model,Path:path)).ToArray();
        var classes=new List<(SemanticModel Model,string Path,string Name,SyntaxNode Base)>();
        var paths=new Dictionary<(string,string),string>();
        foreach(var source in sources)
        foreach(var statement in source.Model.SyntaxTree.Root.DescendantsAndSelf().Where(n=>n.SyntaxKind is LocalStat or AssignStat))
        {
            if(Ancestor(statement,ClosureExpr)!=null) continue;
            var parts=Expr(statement).ToArray();
            if(statement.SyntaxKind==AssignStat && parts is [{SyntaxKind:NameExpr} global,{SyntaxKind:TableObjectExpr} table])
            {
                foreach(var field in table.ChildrenOfKind(TableFieldAssign))
                {
                    var key=(Name(global),Name(field));
                    if(!paths.TryAdd(key,StringValue(Expr(field).LastOrDefault()))) paths[key]=null;
                }
                continue;
            }
            if(statement.SyntaxKind!=LocalStat || parts is not [{SyntaxKind:CallExpr} call] ||
               Expr(call).FirstOrDefault() is not {SyntaxKind:NameExpr} factory || Name(factory)!="Class" ||
               source.Model.ResolveNameAt(factory.Start) is {Kind:SymbolKind.Local or SymbolKind.Param} ||
               call.FirstChild(CallArgList) is not { } args) continue;
            var parameters=Expr(args).ToArray();
            var name=Name(statement.FirstChild(LocalName));
            if(name!=null && name==StringValue(parameters.FirstOrDefault())) classes.Add((source.Model,source.Path,name,parameters.ElementAtOrDefault(1)));
        }
        var visited=new HashSet<(SemanticModel,string)>();
        SemanticModel preferred=model;
        while(owner!=null)
        {
            var candidates=classes.Where(c=>c.Name==owner).ToArray();
            var local=candidates.Where(c=>c.Model==preferred).ToArray();
            if(local.Length==1) candidates=local;
            if(candidates.Length!=1) return null;
            var cls=candidates[0];
            if(!visited.Add((cls.Model,owner))) return null;
            foreach(var fn in cls.Model.SyntaxTree.Root.DescendantsAndSelf().Where(n=>n.SyntaxKind==FuncStat))
            {
                if(fn.FirstChild(IndexExpr) is not { } target || Name(target)!=member || Name(target.FirstChild(NameExpr))!=owner || Ancestor(fn,ClosureExpr)!=null) continue;
                var token=target.FirstToken(TkName);
                var parameters=fn.FirstChild(ClosureExpr)?.FirstChild(ParamList)?.ChildrenOfKind(ParamName).Select(Name).Where(x=>x!=null).ToArray() ?? [];
                var signature=owner+(target.FirstToken(TkColon)!=null ? ":" : ".")+member+"("+string.Join(", ",parameters)+")";
                var type=cls.Model.FindClass(owner)?.Fields.FirstOrDefault(f=>f.Name==member)?.Type as FunctionType
                    ?? new FunctionType(parameters.Select(p=>new FunctionParam(p,LuaType.Unknown)).ToArray(),[]);
                return new(Loc(cls.Path,token.Range,member),signature,type);
            }
            var parent=cls.Base;
            preferred=cls.Model;
            if(parent?.SyntaxKind==NameExpr)
            {
                owner=Name(parent);
                var symbol=cls.Model.ResolveNameAt(parent.Start);
                if(symbol?.Kind!=SymbolKind.Local) continue;
                if(symbol.Syntax?.Parent is not {SyntaxKind:LocalStat} declaration) return null;
                var value=Expr(declaration).FirstOrDefault();
                if(value?.SyntaxKind==CallExpr) continue;
                parent=value;
            }
            if(parent?.SyntaxKind!=RequireCallExpr || cls.Model.ResolveNameAt(parent.Start) is {Kind:SymbolKind.Local or SymbolKind.Param}) return null;
            var module=SemanticModel.ReadRequireModule(parent);
            if(module==null && parent.FirstChild(CallArgList) is { } list && Expr(list).FirstOrDefault() is {SyntaxKind:IndexExpr} index)
                module=paths.GetValueOrDefault((Name(index.FirstChild(NameExpr)),Name(index)));
            if(module==null || Workspace.FindModule(module)?.Model is not { } imported) return null;
            preferred=imported;
            var exports=imported.SyntaxTree.Root.DescendantsAndSelf().Where(n=>n.SyntaxKind==ReturnStat && Ancestor(n,ClosureExpr)==null)
                .Select(n=>Name(Expr(n).FirstOrDefault())).Distinct().ToArray();
            if(exports.Length!=1) return null;
            owner=exports[0];
            if(!classes.Any(c=>c.Model==imported && c.Name==owner)) return null;
        }
        return null;
    }
}
