using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using LuaAnalyzer.Analysis;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
    private bool _snippetSupport;

    private static JsonNode TryArrayAppend(LuaFile source,Workspace workspace,int offset)
    {
        string text=source.Text;
        if(offset<3 || offset>text.Length || text[offset-1]!='#') return null;
        int open=offset-2,end=offset;
        while(open>=0 && text[open] is ' ' or '\t') open--;
        if(open<1 || text[open]!='[') return null;
        while(end<text.Length && text[end] is ' ' or '\t') end++;
        if(end<text.Length && text[end]!=']') return null;
        end=end<text.Length?end+1:offset;
        int before=open;
        while(before>0 && text[before-1] is ' ' or '\t') before--;
        var prefix=source.Model.SyntaxTree.Root.Descendants().Where(n=>n.End==before && n.SyntaxKind is NameExpr or IndexExpr or CallExpr or ParenExpr).MinBy(n=>n.Start);
        if(prefix==null || prefix.GetText().AsSpan().ContainsAny('\r','\n')) return null;
        var visited=new HashSet<string>(StringComparer.Ordinal);
        bool IntegerMember(string name)
        {
            if(name==null || !visited.Add(name) || workspace.Symbols.FindClass(name) is not {} cls) return false;
            return cls.Indexers.Any(i=>i.KeyType?.DisplayName is "integer" or "int" || i.KeyType is LiteralType {Value:long}) ||
                cls.BaseTypes.Any(b=>IntegerMember(ClassMembers.Name(b)));
        }
        bool ArrayLike(LuaType t) => t switch
        {
            ArrayType or TupleType => true,
            NullableType q => ArrayLike(q.Inner),
            UnionType u => u.Types.Any(ArrayLike),
            ObjectType o => o.Fields.Count==0 || o.Fields.Any(f=>f.KeyType?.DisplayName is "integer" or "int" || f.KeyType is LiteralType { Value:long }),
            GenericType g when g.Base.DisplayName=="table" => true,
            NamedType or GenericType => IntegerMember(ClassMembers.Name(t)),
            _=>LuaType.Table.Equals(t)
        };
        if(!ArrayLike(source.Model.Builder.InferExpr(prefix,source.Model.RootScope.InnermostAt(prefix.Start)))) return null;
        var target=prefix.GetText();
        var range=ToRange(text,SourceRange.FromStartEnd(offset,end));
        return JsonSerializer.SerializeToNode(new {label="#"+target+" + 1",kind=15,insertTextFormat=2,sortText="0000",
            textEdit=new {range,newText=EscapeSnippet(target)+" + 1] = $0"}},LspJson.Options);
    }

    private static void AddPostfix(JsonArray entries, LuaFile source, int offset, string trigger)
    {
        var text = source.Text;
        if (offset < 2 || offset > text.Length || trigger is not ("@" or "." or ":") || text[offset-1] != trigger[0]) return;
        var target = source.Model.SyntaxTree.Root.DescendantsAndSelf()
            .Where(n => n.End == offset-1 && n.SyntaxKind is NameExpr or IndexExpr or CallExpr or RequireCallExpr
                or TypeCallExpr or AssertCallExpr or SetmetatableCallExpr or ParenExpr or LiteralExpr or BinaryExpr or UnaryExpr)
            .MinBy(n => n.Start);
        if (target == null || target.Start >= target.End || text.AsSpan(target.Start,target.End-target.Start).ContainsAny('\r','\n')) return;
        var range = ToRange(text,SourceRange.FromStartEnd(target.Start,offset));
        var expr = EscapeSnippet(target.GetText());
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        var body = nl + "\t$0" + nl + "end";
        void Offer(string label, string newText)
        {
            entries.Add(JsonSerializer.SerializeToNode(new {label,kind=15,insertTextFormat=2,textEdit=new {range,newText}}, LspJson.Options));
        }
        var name = target.SyntaxKind == NameExpr ? expr : "";
        Offer("local", "local ${1:" + name + "} = " + expr);
        Offer("if", "if " + expr + " then" + body);
        Offer("ifn", "if not " + (target.SyntaxKind == BinaryExpr ? "(" + expr + ")" : expr) + " then" + body);
        Offer("while", "while " + expr + " do" + body);
        Offer("forp", "for ${1:k}, ${2:v} in pairs(" + expr + ") do" + body);
        Offer("forip", "for ${1:i}, ${2:v} in ipairs(" + expr + ") do" + body);
        Offer("fori", "for ${1:i} = 1, " + expr + " do" + body);
        Offer("insert", "table.insert(" + expr + ", ${1:value})");
        Offer("remove", "table.remove(" + expr + ", ${1:index})");
        if (target.SyntaxKind is not (NameExpr or IndexExpr)) return;
        if (System.Text.RegularExpressions.Regex.IsMatch(expr, @"\A[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*(?::[A-Za-z_]\w*)?\z"))
            Offer("function", "function " + expr + "(${1:...})" + body);
        if (target.FirstToken(LuaTokenKind.TkColon) != null) return;
        Offer("++", expr + " = " + expr + " + 1");
        Offer("--", expr + " = " + expr + " - 1");
        Offer("+n", expr + " = " + expr + " + $1");
        Offer("-n", expr + " = " + expr + " - $1");
    }

    private static string EscapeSnippet(string text) => text.Replace("\\", "\\\\").Replace("$", "\\$").Replace("}", "\\}");

    private static void FillSnippets(JsonArray entries, CompletionItem[] candidates, Emmyrc config, string text, int offset)
    {
        if (offset < 0 || offset > text.Length) return;
        static bool Ident(char c) => c == '_' || char.IsLetterOrDigit(c);
        int start = offset, end = offset;
        while (start > 0 && Ident(text[start-1])) start--;
        while (end < text.Length && Ident(text[end])) end++;
        var before = text.AsSpan(0, start).TrimEnd();
        var after = text.AsSpan(end).TrimStart();
        if (!after.IsEmpty && after[0] is '(' or '{' or '\'' or '"') return;
        var colon = before.EndsWith(":");
        var nl = text.Contains("\r\n") ? "\r\n" : "\n";
        for (var i = 0; i < candidates.Length; i++)
        {
            var item = candidates[i];
            string snippet;
            if (item.Kind == CompletionItemKind.Keyword && item.Label == "function")
            {
                var named = config.BaseFunctionIncludesName && !before.EndsWith("=") && !before.EndsWith("(") && !before.EndsWith(",");
                snippet = (named ? "function ${1:name}(${2:})" : "function (${1:})") + nl + "\t${0}" + nl + "end";
            }
            else if (config.CallSnippet && item.Type is FunctionType fn)
            {
                var skip = colon && fn.Params.Count > 0 && !fn.Params[0].Vararg ? 1 : 0;
                var args = fn.Params.Skip(skip).Select((p,index) =>
                {
                    var name = string.IsNullOrEmpty(p.Name) ? (p.Vararg ? "..." : $"arg{index+1}") : p.Name;
                    return "${" + (index+1) + ":" + EscapeSnippet(name) + "}";
                });
                snippet = EscapeSnippet(item.InsertText ?? item.Label) + "(" + string.Join(", ",args) + ")";
            }
            else continue;
            entries[i]["insertTextFormat"] = 2;
            entries[i]["insertText"] = snippet;
        }
    }
}
