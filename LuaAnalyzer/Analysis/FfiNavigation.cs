using LuaAnalyzer.Parser;
using System.Text.RegularExpressions;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    internal sealed record CBinding(SourceRange Definition,LuaType Type,IEnumerable<string> Names,bool IsType)
    {
        internal readonly HashSet<SourceRange> Uses = [Definition];
    }

    internal CBinding CBindingAt(int offset)
    {
        if (_cdefs.Count == 0) return null;
        var sites = new Dictionary<int,CBinding>();
        void Register(SourceRange range,LuaType type,IEnumerable<string> names,bool isType = false) =>
            sites[range.Start] = new(range,type,names,isType);
        foreach (var start in _cdefs.Keys)
        {
            var c = DeclarationsAt(start+1);
            foreach (var record in c.Records)
                foreach (var (key,range) in record.Definitions) Register(range,record.Fields[key],record.Fields.Keys);
            foreach (var (key,range) in c.SymbolSites) Register(range,c.Symbols[key],c.Symbols.Keys);
            foreach (var (key,range) in c.TypeSites) Register(range,c.Resolve(key),c.TypeSites.Keys,true);
        }
        void Link(SourceRange definition,SourceRange use)
        {
            if (sites.TryGetValue(definition.Start,out var binding)) binding.Uses.Add(use);
        }
        foreach (var node in _tree.Root.DescendantsAndSelf())
        {
            if (node.Start <= _cdefs.First().Key) continue;
            if (node.SyntaxKind == IndexExpr && ExportKey(node) is { } key && Operands(node).FirstOrDefault() is { } receiver)
            {
                var name = SemanticModel.UnquoteLuaString(key.Text);
                var use = new SourceRange(key.Start + (key.Text.Length-name.Length)/2,name.Length);
                var type = InferExpr(receiver,_root.InnermostAt(receiver.Start));
                if (type is CSequence { Pointer:true } pointer) type = pointer.Element;
                if (type is CRecord record && record.Definitions.TryGetValue(name,out var field)) Link(field,use);
                else if (type is ObjectType {LibrarySites: { } exports} && exports.TryGetValue(name,out var prototype)) Link(prototype,use);
                else if (ReferenceEquals(type,StdLib.FfiMember("C")) && DeclarationsAt(node.Start).SymbolSites.TryGetValue(name,out var symbol)) Link(symbol,use);
            }
            if (node.SyntaxKind != CallExpr || node.FirstChild(CallArgList) is not { } list ||
                Operands(node).FirstOrDefault() is not { } callee || Operands(list).FirstOrDefault() is not { SyntaxKind:LiteralExpr } arg) continue;
            var token = arg.FirstToken(LuaTokenKind.TkString) ?? arg.FirstToken(LuaTokenKind.TkLongString);
            if (token == null) continue;
            var fn = InferExpr(callee,_root.InnermostAt(node.Start));
            if (!(new[]{"new","cast","typeof","metatype"}).Any(n => ReferenceEquals(fn,StdLib.FfiMember(n)))) continue;
            var spec = SemanticModel.UnquoteLuaString(token.Text);
            var match = Regex.Match(spec,@"^\s*(?:(?:const|volatile)\s+)*(?:(struct|union|enum)\s+)?([A-Za-z_]\w*)",RegexOptions.NonBacktracking);
            if (!match.Success) continue;
            var id = match.Groups[2];
            var typeName = match.Groups[1].Success ? match.Groups[1].Value + " " + id.Value : id.Value;
            if (DeclarationsAt(node.Start).TypeSites.TryGetValue(typeName,out var site))
                Link(site,new(token.Start + (token.Text.Length-spec.Length)/2 + id.Index,id.Length));
        }
        return sites.Values.FirstOrDefault(s => s.Uses.Any(r => r.Start <= offset && offset < r.End));
    }
}
