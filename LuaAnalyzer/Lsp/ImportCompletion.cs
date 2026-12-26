using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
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
            void Offer(string label, string member, int kind)
            {
                if (string.IsNullOrEmpty(label) || !label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                    existing.Contains(label) || scope.Lookup(label) != null || !Regex.IsMatch(label, @"\A[A-Za-z_][A-Za-z_0-9]*\z") ||
                    LuaParser.Parse($"local {label} = 1", workspace.ParserConfig).HasSyntaxErrors) return;
                var command = new { title = "Import " + file.ModuleName, command = "emmy.auto.require",
                    arguments = new object[] {uri, PathToUri(file.Path), position, name, member} };
                items.Add(JsonSerializer.SerializeToNode(new {label, kind, detail = file.ModuleName, command}, LspJson.Options));
            }
            if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) Offer(name, "", 9);
            else if (file.ExportType is ObjectType obj)
                foreach (var field in obj.Fields)
                    if (field.ValueType is FunctionType or NamedType) Offer(field.Name, field.Name, field.ValueType is FunctionType ? 3 : 7);
        }
    }
}
