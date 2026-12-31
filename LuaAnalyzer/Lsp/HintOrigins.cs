using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private IEnumerable<HintView> LinkedHints(LanguageService service, LuaFile file)
	{
		var ws           = service.Workspace;
		var model        = file.Model;
		var root         = model.SyntaxTree.Root;
		var declarations = Declarations(model.RootScope).ToLookup(s => s.Range.End);
		var nodes        = root.Descendants().ToLookup(n => n.Start);

		object Link(LuaFile source, SourceRange range)
		{
			return new { uri = PathToUri(source.Path), range = SiteRange(source.Lines, source.Text, range), };
		}

		object TypeLink(string name)
		{
			if (model.FindClass(name) is { } cls && cls.FilePath != null && ws.FindFile(cls.FilePath) is { } source)
			{
				return Link(source, cls.Range);
			}

			if (!ws.Config.LoadStandardLibrary)
			{
				return null;
			}

			var path = Path.Combine(AppContext.BaseDirectory, "Upstream", "std", "builtin.lua");
			var text = UpstreamData.Read("std/builtin.lua");
			var at   = text.IndexOf("@class " + name + "\n", StringComparison.Ordinal);
			if (at < 0)
			{
				at = text.IndexOf("@class " + name + "\r", StringComparison.Ordinal);
			}

			return at < 0 ? null : new { uri = PathToUri(path), range = ToRange(text, new(at + 7, name.Length)), };
		}

		foreach (var hint in service.InlayHints(file.Path).OrderBy(h => h.Offset))
		{
			_requestToken.ThrowIfCancellationRequested();
			object link = null;
			if (hint.Label.StartsWith(": ", StringComparison.Ordinal))
			{
				var symbol = declarations[hint.Offset].FirstOrDefault();
				if (symbol != null)
				{
					if (symbol.Name == "self" || (symbol.Syntax?.Parent is { } owner && (owner.SyntaxKind == LocalFuncStat || owner.ChildNodes().Any(n => n.SyntaxKind is LiteralExpr or ClosureExpr or TableArrayExpr or TableObjectExpr) || model.Builder.FindLeadingDocs(owner).Any(d => d.FirstChild(DocTagClass) != null || d.FirstChild(DocTagType) != null))))
					{
						continue;
					}

					link = TypeLink(hint.Label[2..]);
				}
				else if (root.Descendants().FirstOrDefault(n => n.SyntaxKind == DocAttributeUse && n.FirstChild(TypeName)?.NameText() == "index_alias" && n.FirstChild(DocAttributeCallArgList)?.FirstChild(LiteralExpr)?.GetText().Trim('"', '\'') == hint.Label[2..]) is { } alias)
				{
					link = Link(file, alias.Range);
				}
			}

			if (hint.Kind == 2 && hint.Label.EndsWith(':'))
			{
				var call = nodes[hint.Offset].FirstOrDefault(n => n.Parent?.SyntaxKind == CallArgList)?.Parent?.Parent;
				if (call?.ChildNodes().FirstOrDefault() is { } callee && SemanticBuilder.FunctionTarget(ws, model, callee) is { } target && ws.Files.FirstOrDefault(f => f.Model == target.Model) is { } source)
				{
					var closure = target.Model.SyntaxTree.Root.Descendants().FirstOrDefault(n => n.Start == target.Start && n.SyntaxKind == ClosureExpr);
					var param   = closure?.FirstChild(ParamList)?.ChildrenOfKind(ParamName).FirstOrDefault(p => p.NameText() == hint.Label[..^1]);
					if (param != null)
					{
						link = Link(source, param.Range);
					}
				}

				if (link == null && call?.FirstChild(NameExpr)?.NameText() is { } global && service.Symbols.FindValue(global)?.FilePath is { } origin && ws.FindFile(origin) is { } defining)
				{
					var function  = defining.Model.SyntaxTree.Root.Descendants().FirstOrDefault(n => n.SyntaxKind == FuncStat && n.FirstChild(NameExpr)?.NameText() == global);
					var parameter = function?.FirstChild(ClosureExpr)?.FirstChild(ParamList)?.ChildrenOfKind(ParamName).FirstOrDefault(p => p.NameText() == hint.Label[..^1]);
					if (parameter != null)
					{
						link = Link(defining, parameter.Range);
					}
				}
			}

			if (hint.Kind == 2 && !hint.Label.EndsWith(':') && hint.Label.Contains('.') && service.Symbols.FindEnum(hint.Label[..hint.Label.LastIndexOf('.')]) is { } en && IsKeyEnum(ws, en))
			{
				continue;
			}

			yield return new(hint.Offset, hint.Label, hint.Kind, hint.Tooltip, link);
		}

		if (!ws.Config.MetaCallHint && !ws.Config.ParamHint)
		{
			yield break;
		}

		foreach (var call in root.Descendants().Where(n => n.SyntaxKind == CallExpr))
		{
			_requestToken.ThrowIfCancellationRequested();
			var callee = call.FirstChild(NameExpr);
			if (callee == null)
			{
				continue;
			}

			var type = model.InferExpression(callee);
			if (ClassMembers.Name(type) is not { } name || model.FindClass(name) is not { } cls)
			{
				continue;
			}

			var fn = cls.Operators.FirstOrDefault(o => o.Name == "call").Operand as FunctionType;
			if (fn == null && cls.Constructor == null && !model.Builder.MethodSites.Any(s => s.Class == name && s.Member == "__init"))
			{
				continue;
			}

			if (fn != null && ws.Config.ParamHint && call.FirstChild(CallArgList) is { } args)

			{
				foreach (var (p, arg) in fn.Params.Zip(args.ChildNodes().Where(a => SemanticModel.IsExpression(a.SyntaxKind))))

				{
					if (!string.IsNullOrEmpty(p.Name) && p.Name != arg.NameText())
					{
						yield return new(arg.Start, p.Name + ":", 2, p.Name + ": " + p.Type.DisplayName);
					}
				}
			}

			if (ws.Config.MetaCallHint)
			{
				yield return new(callee.Start, "new", 1, name, TypeLink(name));
			}
		}
	}

	private static bool IsKeyEnum(Workspace ws, EnumSymbol en)
	{
		return en.FilePath != null && ws.FindFile(en.FilePath)?.Model?.SyntaxTree.Root.Descendants().Any(t => t.SyntaxKind == DocTagEnum && t.NameText() == en.Name && System.Text.RegularExpressions.Regex.IsMatch(t.GetText(), @"\([^)]*\bkey\b")) == true;
	}
}
