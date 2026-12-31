using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private static JsonNode SourceLocation(LuaFile file, SourceRange range)
	{
		return JsonSerializer.SerializeToNode(new LocationDto { Uri = PathToUri(file.Path), Range = ToRange(file.Text, range), }, LspJson.Options);
	}

	private IReadOnlyList<Location> ExportReferences(LuaFile file, int offset, IReadOnlyList<Location> refs)
	{
		if (file?.Model is not { } model || refs.Count == 0)
		{
			return refs;
		}

		var ws     = _service.Workspace;
		var root   = model.SyntaxTree.Root;
		var result = refs.ToList();

		void Add(LuaFile source, SourceRange range, bool declaration = false)
		{
			if (!result.Any(r => r.FilePath == source.Path && r.Range == range))
			{
				result.Add(new() { FilePath = source.Path, Range = range, IsDeclaration = declaration, });
			}
		}

		foreach (var method in model.Builder.MethodSites.Where(s => s.Range.ContainsInclusive(offset)))
		{
			if (model.FindClass(method.Class)?.Constructor?.Name != method.Member)
			{
				continue;
			}

			foreach (var call in root.Descendants().Where(n => n.SyntaxKind == CallExpr))

			{
				if (call.ChildNodes().FirstOrDefault() is { SyntaxKind: NameExpr, } receiver && model.Builder.ReceiverClassName(receiver) == method.Class)
				{
					Add(file, receiver.Range);
				}
			}
		}

		var closure = root.Descendants().FirstOrDefault(n => n.SyntaxKind == LocalFuncStat && n.FirstChild(LocalName) is { } name && refs.Any(r => r.Range.Start == name.Start && r.FilePath == file.Path))?.FirstChild(ClosureExpr);
		if (closure == null || model.Builder.SingleExport() is not { } exported)
		{
			return result;
		}

		foreach (var target in ws.Files.Where(f => f.Model != null && f != file))
		{
			_requestToken.ThrowIfCancellationRequested();
			foreach (var require in target.Model.SyntaxTree.Root.Descendants().Where(n => n.SyntaxKind == RequireCallExpr))
			{
				if (SemanticModel.ReadRequireModule(require) is not string module || ws.FindModule(module) != file)
				{
					continue;
				}

				var expression = require.Parent?.SyntaxKind == IndexExpr ? require.Parent : require;
				if (SemanticBuilder.FunctionTarget(ws, target.Model, expression) is not { } origin || origin.Model != model || origin.Start != closure.Start)
				{
					continue;
				}

				if (expression != require && SemanticBuilder.NavigationKey(expression) is { } key)
				{
					Add(target, key.Range);
					Add(target, require.Range);
					foreach (var field in root.Descendants().Where(n => n.SyntaxKind is TableFieldAssign or IndexExpr))
					{
						if (field.FirstToken(TkName) is not { } label || label.Text != key.Text)
						{
							continue;
						}

						if (field.Parent?.Start == exported.Start || (field.SyntaxKind == IndexExpr && field.Parent?.SyntaxKind == AssignStat && field.FirstChild(NameExpr)?.GetText() == exported.GetText()))
						{
							Add(file, label.Range, true);
						}
					}
				}

				if (expression.Parent is { SyntaxKind: LocalStat, } local && local.FirstChild(LocalName) is { } alias)

				{
					foreach (var loc in _service.FindReferencesInText(target.Text, alias.Start, target.Path).Where(l => l.FilePath == target.Path))
					{
						Add(target, loc.Range, loc.Range.Start == alias.Start);
					}
				}
			}
		}

		return result;
	}

	private JsonNode DefinitionOrigins(LuaFile file, int offset, Location fallback)
	{
		if (file?.Model is not { } model)
		{
			return null;
		}

		var ws    = _service.Workspace;
		var root  = model.SyntaxTree.Root;
		var token = root.Descendants().Where(n => n.Start <= offset && offset <= n.End).SelectMany(n => n.ChildTokens()).FirstOrDefault(t => t.TokenKind == TkName && t.Start <= offset && offset <= t.End);
		var node  = token?.Parent;
		if (!string.IsNullOrEmpty(ws.Config.LuaJumpProtoId) && node?.SyntaxKind == IndexExpr &&
			SemanticBuilder.NavigationKey(node)?.Start == token.Start &&
			node.ChildNodes().FirstOrDefault() is { SyntaxKind: NameExpr } table && table.NameText() == ws.Config.LuaJumpProtoId)
		{
			lock (_proto)
			{
				var (doc, message) = _proto.UniqueMessage(token.Text, _projects.Keys.ToArray());
				if (message != null)
				{
					return JsonSerializer.SerializeToNode(new LocationDto
					{
						Uri = PathToUri(doc.Path), Range = ToRange(doc.Text, message.Range),
					}, LspJson.Options);
				}
			}
		}
		if (node == null)
		{
			var literal = root.Descendants().FirstOrDefault(n => n.SyntaxKind == LiteralExpr && n.Start <= offset && offset <= n.End && n.Parent?.SyntaxKind == CallArgList);
			if (literal != null && fallback == null && literal.Parent.Parent?.ChildNodes().FirstOrDefault() is { } fn && model.InferExpression(fn) is FunctionType generic && generic.TypeParameters.Count > 0)
			{
				var type = SemanticModel.UnquoteLuaString(literal.GetText());
				foreach (var f in ws.Files.Where(f => f.Model != null))
				{
					var tree = f.Model.SyntaxTree.Root;
					var ns   = tree.Descendants().FirstOrDefault(n => n.SyntaxKind == DocTagNamespace)?.NameText();
					if (ns == null)
					{
						continue;
					}

					foreach (var cls in tree.Descendants().Where(n => n.SyntaxKind == DocTagClass))

					{
						if (cls.FirstToken(TkName) is { } t && ns + "." + t.Text == type)
						{
							return SourceLocation(f, t.Range);
						}
					}
				}
			}

			return null;
		}

		if (node.SyntaxKind == NameExpr && node.Parent?.SyntaxKind == CallExpr && SemanticBuilder.FunctionTarget(ws, model, node) is { } target && target.Model != model && ws.Files.FirstOrDefault(f => f.Model == target.Model) is { } origin)
		{
			var closure     = target.Model.SyntaxTree.Root.Descendants().FirstOrDefault(n => n.SyntaxKind == ClosureExpr && n.Start == target.Start);
			var declaration = closure?.Parent;
			var name        = declaration?.FirstChild(LocalName)?.FirstToken(TkName) ?? declaration?.FirstChild(NameExpr)?.FirstToken(TkName) ?? declaration?.FirstToken(TkName);
			if (closure != null)
			{
				return SourceLocation(origin, name?.Range ?? closure.Range);
			}
		}

		if (node.SyntaxKind == TableFieldAssign && fallback != null && fallback.Range.Start != token.Start && ws.FindFile(fallback.FilePath) is { } owner)

		{
			return new JsonArray(SourceLocation(owner, fallback.Range), SourceLocation(file, token.Range));
		}

		if (node.SyntaxKind != IndexExpr || SemanticBuilder.NavigationKey(node)?.Start != token.Start || node.ChildNodes().FirstOrDefault() is not { } receiver)
		{
			return null;
		}

		var symbol = model.ResolveNameAt(receiver.Start);
		if (fallback == null && receiver.SyntaxKind == NameExpr && symbol != null)
		{
			foreach (var method in root.Descendants().Where(n => n.SyntaxKind == FuncStat))
			{
				var instance = method.FirstChild(IndexExpr)?.FirstChild(NameExpr);
				if (instance == null || model.ResolveNameAt(instance.Start) != symbol)
				{
					continue;
				}

				foreach (var write in method.Descendants().Where(n => n.SyntaxKind == IndexExpr && n.Parent?.SyntaxKind == AssignStat && n.Start < n.Parent.FirstToken(TkAssign)?.Start && n.FirstChild(NameExpr)?.NameText() == "self"))

				{
					if (SemanticBuilder.NavigationKey(write) is { } key && key.Text == token.Text)
					{
						return SourceLocation(file, key.Range);
					}
				}
			}
		}

		if (receiver.SyntaxKind == NameExpr && symbol?.Kind is null or SymbolKind.Global)

		{
			var candidates = ws.LargeEditorWorkspace ? ws.Symbols.ValuePaths(receiver.NameText()).Select(ws.FindFile).OfType<LuaFile>() : ws.Files;
			foreach (var f in candidates.Where(f => f.Model != null && f.Text.Contains(receiver.NameText(), StringComparison.Ordinal) && f.Text.Contains(token.Text, StringComparison.Ordinal)))
			{
				_requestToken.ThrowIfCancellationRequested();
				foreach (var assign in f.Model.SyntaxTree.Root.Descendants().Where(n => n.SyntaxKind == AssignStat && n.FirstChild(NameExpr)?.NameText() == receiver.NameText()))
				{
					if (f.Model.ResolveNameAt(assign.FirstChild(NameExpr).Start)?.Kind == SymbolKind.Local)
					{
						continue;
					}

					var field = assign.FirstChild(TableObjectExpr)?.ChildrenOfKind(TableFieldAssign).FirstOrDefault(n => n.FirstToken(TkName)?.Text == token.Text);
					if (field == null)
					{
						continue;
					}

					if (field.FirstChild(RequireCallExpr) is { } require && SemanticModel.ReadRequireModule(require) is string module && ws.FindModule(module) is { } imported)
					{
						return SourceLocation(imported, new(0, 0));
					}

					return SourceLocation(f, field.FirstToken(TkName).Range);
				}
			}
		}

		var clsName = ClassMembers.Name(symbol?.Type ?? model.InferExpression(receiver));
		if (clsName == null)
		{
			return null;
		}

		var hits = new JsonArray();
		foreach (var f in ws.Files.Where(f => f.Model != null))
		{
			_requestToken.ThrowIfCancellationRequested();
			foreach (var cls in f.Model.Classes.Where(c => c.Name == clsName))
			{
				var fields = cls.Fields.Where(x => x.Name == token.Text).ToArray();
				if (fields.Length == 0)
				{
					continue;
				}

				var methods  = f.Model.Builder.MethodSites.Where(s => s.Class == clsName).ToArray();
				var accessor = f.Text.Contains("[field_accessor]", StringComparison.Ordinal);
				var tail     = char.ToUpperInvariant(token.Text[0]) + token.Text[1..];
				if (fields.Length == 1 && !accessor)
				{
					continue;
				}

				var arg     = node.Parent?.FirstChild(CallArgList)?.ChildNodes().FirstOrDefault();
				var type    = arg == null ? null : model.InferExpression(arg);
				var matched = false;
				foreach (var field in fields)
				{
					var match = type != null && field.Type is FunctionType signature && signature.Params.Count > 0 && model.IsAssignable(signature.Params[0].Type, type);
					if (field == fields[0] || type == null || match)
					{
						hits.Add(SourceLocation(f, field.Range));
					}

					matched |= match;
				}

				foreach (var site in methods.Where(s => (!matched && s.Member == token.Text) || (accessor && (s.Member == "get" + tail || s.Member == "set" + tail))))
				{
					hits.Add(SourceLocation(f, site.Range));
				}
			}
		}

		return hits.Count > 1 ? hits : null;
	}
}
