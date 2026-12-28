using LuaAnalyzer.Parser;
using System.Text.RegularExpressions;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    internal sealed record CBinding(SourceRange Definition,LuaType Type,IEnumerable<string> Names,bool IsType)
    {
        internal readonly HashSet<SourceRange> Uses = [Definition];
        internal bool RenameType;
        internal bool Ambiguous;
    }

    internal CBinding CBindingAt(int offset)
    {
        if (_cdefs.Count == 0) return null;
        var sites = new Dictionary<int,CBinding>();
        void Register(SourceRange range,LuaType type,IEnumerable<string> names,bool isType = false)
        {
            var literal=_cdefs.Values.FirstOrDefault(x=>range.Start>=x.Origin && range.End<=x.Origin+x.Text.Length);
            var actual=literal?.Map(range.Start-literal.Origin,range.Length) ?? range;
            sites[range.Start] = new(actual,type,names,isType);
        }
        var aliasSites=new Dictionary<string,HashSet<SourceRange>>();
        var all=DeclarationsAt(int.MaxValue);
        var reserved=all.TypeSites.Keys.Concat(all.Symbols.Keys).ToHashSet();
        foreach (var start in _cdefs.Keys)
        {
            var c = DeclarationsAt(start+1);
            foreach (var record in c.Records)
                foreach (var (key,range) in record.Definitions) Register(range,record.Fields[key],record.Fields.Keys);
            foreach (var (key,range) in c.SymbolSites) Register(range,c.Symbols[key],c.Symbols.Keys);
            foreach (var (key,range) in c.TypeSites)
            {
                Register(range,c.Resolve(key),reserved,true);
                if (!aliasSites.TryGetValue(key,out var ranges)) aliasSites[key]=ranges=[];
                ranges.Add(range);
            }
        }
        void Link(SourceRange definition,SourceRange use)
        {
            if (sites.TryGetValue(definition.Start,out var binding)) binding.Uses.Add(use);
        }
        // Tags and ordinary typedef names occupy different C namespaces. Only link
        // identifiers in type positions; never rewrite comments or declarator names.
        var aliases=all.TypeSites.Where(p=>!p.Key.Contains(' ')).ToDictionary();
        foreach (var (name,definition) in aliases)
            if (aliasSites[name].Count==1 && sites.TryGetValue(definition.Start,out var binding)) binding.RenameType=true;
        var tags=all.TypeSites.Where(p=>p.Key.Contains(' ')).ToDictionary();
        var tagNames=tags.Keys.Select(k=>k.Split(' ')[1]).ToHashSet();
        var definedTags=new HashSet<string>();
        foreach (var (name,definition) in tags)
        {
            var canonical=sites[definition.Start] with { Names=tagNames, RenameType=true };
            foreach (var range in aliasSites[name])
            {
                canonical.Uses.Add(sites[range.Start].Definition);
                sites[range.Start]=canonical;
            }
        }
        void LinkAliases(FfiLiteral literal)
        {
            var (source,origin,_)=literal;
            var clean=Regex.Replace(source,@"/\*[\s\S]*?\*/|//[^\r\n]*|'(?:\\.|[^'\\])*'|""(?:\\.|[^""\\])*""",m=>new string(' ',m.Length),RegexOptions.NonBacktracking);
            string previous="";
            foreach (Match token in Regex.Matches(clean,@"[A-Za-z_]\w*|[^\s]",RegexOptions.NonBacktracking))
            {
                var word=token.Value;
                int position=origin+token.Index;
                if (previous is "struct" or "union" or "enum" && tags.TryGetValue(previous+" "+word,out var tag))
                {
                    Link(tag,literal.Map(token.Index,token.Length));
                    if (clean.AsSpan(token.Index+token.Length).TrimStart().StartsWith("{") && !definedTags.Add(previous+" "+word))
                        sites[tag.Start].Ambiguous=true;
                }
                if (aliases.TryGetValue(word,out var later) && position<later.Start && !sites.ContainsKey(position) &&
                    previous is not ("struct" or "union" or "enum") && sites.TryGetValue(later.Start,out var duplicate)) duplicate.Ambiguous=true;
                if (aliases.TryGetValue(word,out var def) && position>def.Start && !sites.ContainsKey(position) &&
                    previous is not ("struct" or "union" or "enum") && sites.TryGetValue(def.Start,out var alias))
                {
                    if (previous is "" or ";" or "{" or "(" or "," or "typedef" or "extern" or "const" or "volatile" or "restrict")
                        Link(def,literal.Map(token.Index,token.Length));
                    else if (previous is not "*") alias.Ambiguous=true;
                }
                previous=word;
            }
        }
        foreach (var source in _cdefs.Values) LinkAliases(source);
        foreach (var node in _tree.Root.DescendantsAndSelf())
        {
            if (node.Start <= _cdefs.First().Key) continue;
            if (node.SyntaxKind == IndexExpr && ExportKey(node) is { } key && Operands(node).FirstOrDefault() is { } receiver)
            {
                var keyLiteral=FfiLiteral.Decode(key);
                var name=keyLiteral.Text;
                var use=keyLiteral.Map(0,name.Length);
                var type = InferExpr(receiver,_root.InnermostAt(receiver.Start));
                if (type is CSequence { Pointer:true } pointer) type = pointer.Element;
                if (type is CRecord record && record.Definitions.TryGetValue(name,out var field)) Link(field,use);
                else if (type is ObjectType {LibrarySites: { } exports} && exports.TryGetValue(name,out var prototype)) Link(prototype,use);
                else if (ReferenceEquals(type,StdLib.FfiMember("C")) && DeclarationsAt(node.Start).SymbolSites.TryGetValue(name,out var symbol)) Link(symbol,use);
            }
            if (node.SyntaxKind != CallExpr || node.FirstChild(CallArgList) is not { } list ||
                Operands(node).FirstOrDefault() is not { } callee) continue;
            var arg=Operands(list).FirstOrDefault();
            while (arg?.SyntaxKind==ParenExpr) arg=Operands(arg).FirstOrDefault();
            if (arg?.SyntaxKind!=LiteralExpr) continue;
            var token = arg.FirstToken(LuaTokenKind.TkString) ?? arg.FirstToken(LuaTokenKind.TkLongString);
            if (token == null) continue;
            var fn = InferExpr(callee,_root.InnermostAt(node.Start));
            if (!(new[]{"new","cast","typeof","metatype","sizeof","alignof","offsetof","istype"}).Any(n => ReferenceEquals(fn,StdLib.FfiMember(n)))) continue;
            if (ReferenceEquals(fn,StdLib.FfiMember("offsetof")) && Operands(list).ElementAtOrDefault(1) is { } fieldArg &&
                (fieldArg.FirstToken(LuaTokenKind.TkString) ?? fieldArg.FirstToken(LuaTokenKind.TkLongString)) is { } fieldToken &&
                DeclarationsAt(node.Start).Resolve(FfiLiteral.Decode(token).Text) is CRecord owner)
            {
                var fieldLiteral=FfiLiteral.Decode(fieldToken);
                if (owner.Definitions.TryGetValue(fieldLiteral.Text,out var fieldSite))
                    Link(fieldSite,fieldLiteral.Map(0,fieldLiteral.Text.Length));
            }
            var literal=FfiLiteral.Decode(token);
            var spec=literal.Text;
            LinkAliases(literal);
            var match = Regex.Match(spec,@"^\s*(?:(?:const|volatile)\s+)*(?:(struct|union|enum)\s+)?([A-Za-z_]\w*)",RegexOptions.NonBacktracking);
            if (!match.Success) continue;
            var id = match.Groups[2];
            var typeName = match.Groups[1].Success ? match.Groups[1].Value + " " + id.Value : id.Value;
            if (DeclarationsAt(node.Start).TypeSites.TryGetValue(typeName,out var site))
                Link(site,literal.Map(id.Index,id.Length));
        }
        return sites.Values.FirstOrDefault(s => s.Uses.Any(r => r.Start <= offset && offset < r.End));
    }
}
