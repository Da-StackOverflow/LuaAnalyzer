using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
    private string CompletionSignature(string label,LuaType type,string signature)
    {
        var lines = new List<string> { label + ": " + signature };
        if (type is FunctionType fn) lines.AddRange(fn.Overloads.Select(o => label + ": " + o.DisplayName));
        var documentation = string.Join("\n",lines);
        if (_completionFormat != "markdown") return documentation;
        var fence = "```";
        while (documentation.Contains(fence,StringComparison.Ordinal)) fence += "`";
        return $"{fence}lua\n{documentation}\n{fence}";
    }

    private JsonNode ResolveImport(JsonObject item,Workspace workspace,string uri,string text,int offset,string label,string module)
    {
        item.Remove("documentation");
        item.Remove("command");
        var data = item["data"];
        var file = workspace.FindModule(module);
        if (file == null || !workspace.Config.AutoRequire || !workspace.Config.CompletionEnabled ||
            PathToUri(file.Path) != (string)data["target"]) return item;
        // Rebuild from the current buffer: never trust a cached command or a label alone.
        var position = ToRange(text,new SourceRange(offset,0)).Start;
        var current = Completion(JsonSerializer.SerializeToNode(new {textDocument=new {uri},position},LspJson.Options));
        var valid = current?["items"]?.AsArray().FirstOrDefault(c => (string)c["label"] == label && JsonNode.DeepEquals(c["data"],data));
        if (valid == null) return item;
        var member = (string)data["member"];
        var type = member == "" ? file.ExportType : (file.ExportType as ObjectType)?.Fields.FirstOrDefault(f => f.Name == member)?.ValueType;
        if (type == null) return item;
        item["command"] = valid["command"]?.DeepClone();
        item["detail"] = module;
        var body = CompletionSignature(label,type,type.DisplayName);
        if (file.Model.Builder.SingleExport() is { } export)
        {
            var model = file.Model;
            var owner = member == "" ? export.Parent : null;
            if (type is FunctionType && SemanticBuilder.FunctionTarget(workspace,model,export,member == "" ? null : member) is { } fn)
            {
                model = fn.Model;
                owner = model.SyntaxTree.Root.DescendantsAndSelf().FirstOrDefault(n => n.SyntaxKind == LuaSyntaxKind.ClosureExpr && n.Start == fn.Start)?.Parent;
            }
            else if (member == "" && export.SyntaxKind == LuaSyntaxKind.NameExpr)
                owner = model.ResolveNameAt(export.Start)?.Syntax?.Parent ?? owner;
            if (owner != null) body = WithDocumentation(body,_completionFormat,model.SyntaxTree.Root.GetText(),null,null,owner.Range);
        }
        item["documentation"] = new JsonObject { ["kind"]=_completionFormat,["value"]=body };
        return item;
    }

    private static string ImportName(LuaFile file, string style)
    {
        var name = file.ModuleName.Split('.').Last();
        if (style == "keep-class" && file.ExportType is NamedType type) return type.Name.Split('.').Last();
        if (style is not ("snake-case" or "camel-case" or "pascal-case")) return name;
        var words = Regex.Matches(name, @"[A-Z]+(?=[A-Z][a-z]|[^a-zA-Z]|$)|[A-Z]?[a-z]+|[0-9]+|[A-Z]+")
            .Select(m => m.Value.ToLowerInvariant()).ToArray();
        if (style == "snake-case") return string.Join('_', words);
        return string.Concat(words.Select((s,i) => i == 0 && style == "camel-case" ? s : char.ToUpperInvariant(s[0]) + s[1..]));
    }

    private void AddImports(JsonArray items, Workspace workspace, LuaFile source, string uri, int offset, SyntaxToken token)
    {
        var model = source.Model;
        var root = model.SyntaxTree.Root;
        var prefix = source.Text[token.Start..offset];
        var position = ToRange(source.Text, token.Range).Start;
        var scope = model.RootScope.InnermostAt(token.Start);
        var existing = items.Select(i => (string)i["label"]).ToHashSet(StringComparer.Ordinal);
        var imported = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.RequireCallExpr)
            .Select(SemanticModel.ReadRequireModule).Where(s => s != null).Select(workspace.FindModule).ToHashSet();
        foreach (var file in workspace.Files)
        {
            _requestToken.ThrowIfCancellationRequested();
            if (file == source || imported.Contains(file) || string.IsNullOrEmpty(file.ModuleName) ||
                !file.Model.Builder.HasModuleReturn || file.ExportType.Equals(LuaType.Unknown) || workspace.FindModule(file.ModuleName) != file ||
                !file.Model.Builder.CanImport(workspace, source.Path, file.Path)) continue;
            var name = ImportName(file, workspace.Config.AutoRequireNamingConvention);
            if(workspace.Config.AutoRequireNamingConvention=="keep-class" && name.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) && scope.Lookup(name)==null && items.FirstOrDefault(t=>(string)t["label"]==name && (int?)t["kind"]==7) is {} duplicate)
            {
                items.Remove(duplicate);existing.Remove(name);
            }
            void Offer(string label, string member, int kind)
            {
                if (string.IsNullOrEmpty(label) || !label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    existing.Contains(label) || scope.Lookup(label) != null || !Regex.IsMatch(label, @"\A[A-Za-z_][A-Za-z_0-9]*\z") ||
                    LuaParser.Parse($"local {label} = 1", workspace.ParserConfig).HasSyntaxErrors) return;
                var command = new { title = "Import " + file.ModuleName, command = "emmy.auto.require",
                    arguments = new object[] {uri, PathToUri(file.Path), position, name, member} };
                var data = new {uri,offset,module=file.ModuleName,target=PathToUri(file.Path),member};
                items.Add(JsonSerializer.SerializeToNode(new {label, kind, detail = file.ModuleName, labelDetails=new {detail="    (in "+file.ModuleName+")"}, command,data}, LspJson.Options));
            }
            if (file.ExportType is FunctionType && file.Model.Builder.SingleExport() is {SyntaxKind:LuaSyntaxKind.NameExpr} function)
                Offer(function.NameText(),"",3);
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) Offer(name, "", 9);
            else if (file.ExportType is ObjectType obj)
                foreach (var field in obj.Fields)
                    if (field.ValueType is FunctionType or NamedType || file.Model.SyntaxTree.Root.Descendants().Any(t=>t.SyntaxKind==LuaSyntaxKind.DocTagEnum && t.NameText()==field.Name)) Offer(field.Name, field.Name, field.ValueType is FunctionType ? 3 : 7);
        }
    }
}
