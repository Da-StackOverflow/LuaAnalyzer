using LuaAnalyzer.Parser;
using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
    private string WithDocumentation(string signature, string format, string text, string path, string owner, SourceRange range)
    {
        if (range.Length == 0) return signature;
        var source = string.IsNullOrEmpty(owner) ? text : FileText(owner,text,path);
        if (range.Start <= 0 || range.End > source.Length) return signature;
        var lines = new List<string>();
        int boundary = source.LastIndexOf('\n',range.Start-1);
        while (boundary > 0)
        {
            _requestToken.ThrowIfCancellationRequested();
            int previous = source.LastIndexOf('\n',boundary-1);
            var line = source[(previous+1)..boundary].TrimStart().TrimEnd('\r');
            if (!line.StartsWith("---",StringComparison.Ordinal)) break;
            var body = line[3..];
            if (body.StartsWith(' ')) body = body[1..];
            if (!body.StartsWith('@')) lines.Add(body);
            boundary = previous;
        }
        if (lines.Count == 0) return signature;
        lines.Reverse();
        var description = string.Join('\n',lines).Trim('\n');
        if (description.Length == 0) return signature;
        var rendered = RenderDescription(description,format);
        if (rendered.Length == 0) return signature;
        return (signature.Length == 0 ? "" : signature + "\n\n") + rendered;
    }

    private string RenderDescription(string description,string format)
    {
        if (format == "plaintext")
        {
            var markup = new DocumentationMarkup(description,_requestToken,descriptionOnly:true);
            var remove = new HashSet<int>();
            foreach (var (type,span) in markup.PlaintextMarks(description))
            {
                if (type == 2)
                {
                    for (int i=span.Start;i<span.End;i++) remove.Add(i);
                    continue;
                }
                var marker = description[span.Start];
                if (marker is not ('*' or '_')) continue;
                for (int i=span.Start;i<span.End && description[i]==marker;i++) remove.Add(i);
                for (int i=span.End-1;i>=span.Start && description[i]==marker;i--) remove.Add(i);
            }
            description = new string(description.Where((_,i)=>!remove.Contains(i)).ToArray()).Trim('\r','\n');
        }
        return description;
    }

    private string MemberDocumentation(Workspace workspace,SemanticModel model,int offset,string label,string format)
    {
        foreach (var node in model.SyntaxTree.Root.DescendantsAndSelf())
        {
            _requestToken.ThrowIfCancellationRequested();
            if (node.SyntaxKind != LuaSyntaxKind.IndexExpr || node.Start > offset || node.End < offset) continue;
            var key = SemanticBuilder.NavigationKey(node);
            if (key == null || key.Start > offset || key.End < offset)
            {
                var separator = node.FirstToken(LuaTokenKind.TkDot) ?? node.FirstToken(LuaTokenKind.TkColon);
                if (separator?.End != offset) continue;
            }
            var receiver = node.ChildNodes().FirstOrDefault();
            if (receiver == null || SemanticBuilder.FunctionTarget(workspace,model,receiver,label) is not { } target) continue;
            var root = target.Model.SyntaxTree.Root;
            var owner = root.DescendantsAndSelf().FirstOrDefault(n => n.Start == target.Start && n.SyntaxKind == LuaSyntaxKind.ClosureExpr)?.Parent;
            if (owner == null) continue;
            var body = WithDocumentation("",format,root.GetText(),null,null,owner.Range);
            if (body.Length != 0) return body;
        }
        return null;
    }

    private string _signatureFormat = "plaintext";

    private sealed class SignatureNotes
    {
        public object Summary;
        public readonly Dictionary<string,object> Parameters = new();
        public readonly List<object> Overloads = new();
        public object ForCandidate(int index,int count) => Overloads.Count == count-1 && index < Overloads.Count
            ? Overloads[index] ?? Summary : Summary;
    }

    private SignatureNotes SignatureDocs(LuaAnalyzer.Analysis.SignatureHelp help)
    {
        var notes = new SignatureNotes();
        if (help.Definition is not { } def) return notes;
        var root = def.Model.SyntaxTree.Root;
        var owner = root.DescendantsAndSelf().FirstOrDefault(n => n.Start == def.Start && n.SyntaxKind == LuaSyntaxKind.ClosureExpr)?.Parent;
        if (owner == null) return notes;
        var summary = WithDocumentation("",_signatureFormat,root.GetText(),null,null,owner.Range);
        object Markup(string value) => string.IsNullOrEmpty(value) ? null : new {kind=_signatureFormat,value};
        foreach (var tag in def.Model.Builder.FindLeadingDocs(owner).SelectMany(c => c.ChildNodes()))
        {
            _requestToken.ThrowIfCancellationRequested();
            if (tag.SyntaxKind is not (LuaSyntaxKind.DocTagParam or LuaSyntaxKind.DocTagReturn or LuaSyntaxKind.DocTagOverload)) continue;
            var name = (tag.FirstToken(LuaTokenKind.TkName) ?? tag.FirstToken(LuaTokenKind.TkDots))?.Text;
            var body = tag.FirstChild(LuaSyntaxKind.DocDescription)?.GetText().Trim();
            if (body?.StartsWith('#') == true) body = body[1..].TrimStart();
            var rendered = string.IsNullOrEmpty(body) ? null : RenderDescription(body,_signatureFormat);
            if (tag.SyntaxKind == LuaSyntaxKind.DocTagOverload)
                notes.Overloads.Add(Markup(rendered));
            else if (rendered != null && tag.SyntaxKind == LuaSyntaxKind.DocTagReturn)
            {
                if (summary.Length > 0) summary += "\n\n";
                summary += "@return" + (name == null ? "" : " " + name) + " — " + rendered;
            }
            else if (rendered != null && name != null) notes.Parameters[name] = Markup(rendered);
        }
        notes.Summary = Markup(summary);
        return notes;
    }
}
