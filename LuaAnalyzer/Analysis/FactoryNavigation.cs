using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

public sealed partial class LanguageService
{
	private sealed record FactoryMethod(Location Location, string Signature, FunctionType Type);

	private sealed record FactoryIndex(ILookup<string, (SemanticModel Model, string Path, string Name, SyntaxNode Base)> Classes, Dictionary<(string, string), string> Paths);

	private readonly object _factoryGate = new();

	private FactoryIndex _factoryIndex;

	private sealed class FactoryDeclarations
	{
		internal readonly List<(string Name, SyntaxNode Base)> Classes = [];
		internal readonly Dictionary<(string, string), string> Paths = [];
	}

	private readonly System.Runtime.CompilerServices.ConditionalWeakTable<LuaSyntaxTree, FactoryDeclarations> _factories = new();

	// Only module-level statements can contribute factories. Never walk function bodies
	// or generated table rows across the workspace for each cursor movement.
	private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<SemanticModel, SyntaxNode[]> FactoryStatements = new();

	private HoverInfo AssignedSelfField(SemanticModel model, string path, int start, string member)
	{
		static string Owner(SyntaxNode node)
		{
			var closure = node.Parent;
			while (closure != null && closure.SyntaxKind != ClosureExpr)
			{
				closure = closure.Parent;
			}

			var target = closure?.Parent?.FirstChild(IndexExpr);
			return target?.FirstToken(TkColon) == null ? null : target.FirstChild(NameExpr)?.FirstToken(TkName)?.Text;
		}

		static bool Self(SyntaxNode n)
		{
			return n.SyntaxKind == IndexExpr && n.FirstChild(NameExpr)?.FirstToken(TkName)?.Text == "self";
		}

		var access = model.SyntaxTree.Root.Descendants().FirstOrDefault(n => Self(n) && n.FirstToken(TkName)?.Start == start);
		if (access == null || Owner(access) is not string owner)
		{
			return null;
		}

		foreach (var stat in model.SyntaxTree.Root.Descendants().Where(n => n.SyntaxKind == AssignStat))
		{
			var parts = stat.ChildNodes().Where(n => SemanticModel.IsExpression(n.SyntaxKind)).ToArray();
			if (parts.Length != 2 || !Self(parts[0]) || parts[0].FirstToken(TkName) is not { } key || key.Text != member || Owner(parts[0]) != owner)
			{
				continue;
			}

			var rhs     = parts[1];
			var factory = rhs.SyntaxKind == CallExpr ? rhs.FirstChild(NameExpr)?.FirstToken(TkName)?.Text : null;
			var type    = factory != null && FileSymbols(model).FindClass(factory) != null ? LuaType.Named(factory) : LuaType.Unknown;
			return new()
			{
				Name     = member, Kind = "field", Location = Loc(path, key.Range, member), Type = type,
				Contents = $"```lua\n(field) {owner}.{member}: {type.DisplayName}\n```",
			};
		}

		return null;
	}

	private FactoryMethod FindFactoryMethod(SemanticModel model, string path, int start, string member)
	{
		static IEnumerable<SyntaxNode> Expr(SyntaxNode n)
		{
			return n.ChildNodes().Where(c => SemanticModel.IsExpression(c.SyntaxKind));
		}

		static string Name(SyntaxNode n)
		{
			return n?.FirstToken(TkName)?.Text;
		}

		static string StringValue(SyntaxNode n)
		{
			return n?.SyntaxKind == LiteralExpr && n.FirstToken(TkString) is { } t ? SemanticModel.UnquoteLuaString(t.Text) : null;
		}

		static SyntaxNode Ancestor(SyntaxNode n, LuaSyntaxKind kind)
		{
			for (; n != null; n = n.Parent)
			{
				if (n.SyntaxKind == kind)
				{
					return n;
				}
			}

			return null;
		}

		var access = model.SyntaxTree.Root.DescendantsAndSelf().FirstOrDefault(n => n.SyntaxKind == IndexExpr && n.FirstToken(TkName)?.Start == start);
		if (access == null || Expr(access).FirstOrDefault() is not { SyntaxKind: NameExpr, } receiver)
		{
			return null;
		}

		var owner = Name(receiver);
		if (owner == "self")
		{
			var method = Ancestor(access, FuncStat)?.FirstChild(IndexExpr);
			if (method?.FirstToken(TkColon) == null || Ancestor(access, ClosureExpr)?.Start != method.Parent.FirstChild(ClosureExpr)?.Start)
			{
				return null;
			}

			owner = Name(method.FirstChild(NameExpr));
		}
		else if (model.ResolveNameAt(receiver.Start) is { } binding)
		{
			if (binding.Kind == SymbolKind.Param)
			{
				return null;
			}

			if (binding.Kind == SymbolKind.Local && (binding.Syntax?.Parent is not { SyntaxKind: LocalStat, } declaration ||
				Expr(declaration).FirstOrDefault() is not { SyntaxKind                         : CallExpr, } init || Name(init.FirstChild(NameExpr)) != "Class"))
			{
				return null;
			}
		}

		if (owner == null)
		{
			return null;
		}

		// Plain global tables need no class annotation. Prefer the method's own file for extensions.
		if (Name(receiver) != "self" && model.ResolveNameAt(receiver.Start)?.Kind is null or SymbolKind.Global &&
			(Symbols.UniqueMethodFile(owner + "." + member) ?? FileSymbols(model).FindClass(owner)?.FilePath ?? Symbols.FindValue(owner)?.FilePath) is string declared &&
			Workspace.FindFile(declared) is { } provider &&
			(provider.Model == model || !string.Equals(provider.Path, path, StringComparison.OrdinalIgnoreCase)))
		{
			var matches = provider.Model.SyntaxTree.Root.Descendants().Where(n => n.SyntaxKind == FuncStat && Ancestor(n, ClosureExpr) == null)
								  .Select(fn => (Fn: fn, Target: fn.FirstChild(IndexExpr)))
								  .Where(x => Name(x.Target) == member && Name(x.Target?.FirstChild(NameExpr)) == owner &&
									  provider.Model.ResolveNameAt(x.Target.Start)?.Kind is not (SymbolKind.Local or SymbolKind.Param)).Take(2).ToArray();
			if (matches is [{ } hit,] && hit.Target.FirstToken(TkName) is { } key)
			{
				var args = hit.Fn.FirstChild(ClosureExpr)?.FirstChild(ParamList)?.ChildrenOfKind(ParamName)
					.Select(p => p.FirstToken(TkDots) != null ? "..." : Name(p)).Where(x => x != null).ToArray() ?? [];
				var signature = owner + (hit.Target.FirstToken(TkColon) != null ? ":" : ".") + member + "(" + string.Join(", ", args) + ")";
				var type = provider.Model.FindClass(owner)?.Fields.FirstOrDefault(f => f.Name == member)?.Type as FunctionType
					?? new FunctionType(args.Select(p => new FunctionParam(p, LuaType.Unknown)).ToArray(), []);
				return new(Loc(provider.Path, key.Range, member), signature, type);
			}
		}

		FactoryIndex BuildIndex()
		{
			var sources = Workspace.Files.Where(f => f.Model != null && !ReferenceEquals(f.Model, model) && !string.Equals(f.Path, path, StringComparison.OrdinalIgnoreCase))
								   .Select(f => (Model: f.Model, Path: f.Path)).Prepend((Model: model, Path: path)).ToArray();
			var classes = new List<(SemanticModel Model, string Path, string Name, SyntaxNode Base)>();
			var paths   = new Dictionary<(string, string), string>();
			FactoryDeclarations Collect((SemanticModel Model, string Path) source)
			{
				var result = new FactoryDeclarations();
				foreach (var statement in FactoryStatements.GetValue(source.Model, static m =>
				{
					var stack = new Stack<SyntaxNode>();
					stack.Push(m.SyntaxTree.Root);
					var entries = new List<SyntaxNode>();
					while (stack.TryPop(out var node))
					{
						if (node.SyntaxKind is LocalStat or AssignStat)
						{
							entries.Add(node);
						}
						else if (node.SyntaxKind != ClosureExpr && !SemanticModel.IsExpression(node.SyntaxKind))

						{
							foreach (var child in node.ChildNodes())
							{
								stack.Push(child);
							}
						}
					}

					return entries.ToArray();
				}))
				{
					if (Ancestor(statement, ClosureExpr) != null)
					{
						continue;
					}

					var parts = Expr(statement).ToArray();
					if (statement.SyntaxKind == AssignStat && parts is [{ SyntaxKind: NameExpr, } global, { SyntaxKind: TableObjectExpr, } table,])
					{
						foreach (var field in table.ChildrenOfKind(TableFieldAssign))
						{
							var key = (Name(global), Name(field));
							if (!result.Paths.TryAdd(key, StringValue(Expr(field).LastOrDefault())))
							{
								result.Paths[key] = null;
							}
						}

						continue;
					}

					string     name;
					SyntaxNode call;
					if (statement.SyntaxKind == LocalStat && parts is [{ SyntaxKind: CallExpr, } localCall,])
					{
						name = Name(statement.FirstChild(LocalName));
						call = localCall;
					}
					else if (statement.SyntaxKind == AssignStat && parts is [{ SyntaxKind: NameExpr, } lhs, { SyntaxKind: CallExpr, } globalCall,] &&
						source.Model.ResolveNameAt(lhs.Start)?.Kind is null or SymbolKind.Global)
					{
						name = Name(lhs);
						call = globalCall;
					}
					else
					{
						continue;
					}

					if (Expr(call).FirstOrDefault() is not { SyntaxKind: NameExpr, } factory || Name(factory) != "Class" ||
						source.Model.ResolveNameAt(factory.Start) is { Kind: SymbolKind.Local or SymbolKind.Param, } ||
						call.FirstChild(CallArgList) is not { } args)
					{
						continue;
					}

					var parameters = Expr(args).ToArray();
					if (name != null && name == StringValue(parameters.FirstOrDefault()))
					{
						result.Classes.Add((name, parameters.ElementAtOrDefault(1)));
					}
				}

				return result;
			}

			foreach (var source in sources)
			{
				if (!_factories.TryGetValue(source.Model.SyntaxTree, out var declarations))
				{
					declarations = _factories.GetValue(source.Model.SyntaxTree, _ => Collect(source));
				}

				foreach (var (name, parent) in declarations.Classes)
				{
					classes.Add((source.Model, source.Path, name, parent));
				}

				foreach (var (key, value) in declarations.Paths)
				{
					if (!paths.TryAdd(key, value))
					{
						paths[key] = null;
					}
				}
			}

			return new(classes.ToLookup(c => c.Name, StringComparer.Ordinal), paths);
		}

		FactoryIndex index;
		if (path != null && Workspace.FindFile(path)?.Model == model)
		{
			lock (_factoryGate)
			{
				index = _factoryIndex ??= BuildIndex();
			}
		}
		else
		{
			index = BuildIndex();
		}

		var visited   = new HashSet<(SemanticModel, string)>();
		var preferred = model;
		while (owner != null)
		{
			var candidates = index.Classes[owner].ToArray();
			var local      = candidates.Where(c => c.Model.SyntaxTree == preferred.SyntaxTree).ToArray();
			if (local.Length == 1)
			{
				candidates = local;
			}

			if (candidates.Length != 1)
			{
				return null;
			}

			var cls = candidates[0];
			if (!visited.Add((cls.Model, owner)))
			{
				return null;
			}

			foreach (var fn in cls.Model.SyntaxTree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == FuncStat))
			{
				if (fn.FirstChild(IndexExpr) is not { } target || Name(target) != member || Name(target.FirstChild(NameExpr)) != owner || Ancestor(fn, ClosureExpr) != null)
				{
					continue;
				}

				var token      = target.FirstToken(TkName);
				var parameters = fn.FirstChild(ClosureExpr)?.FirstChild(ParamList)?.ChildrenOfKind(ParamName).Select(Name).Where(x => x != null).ToArray() ?? [];
				var signature  = owner + (target.FirstToken(TkColon) != null ? ":" : ".") + member + "(" + string.Join(", ", parameters) + ")";
				var type = cls.Model.FindClass(owner)?.Fields.FirstOrDefault(f => f.Name == member)?.Type as FunctionType
					?? new FunctionType(parameters.Select(p => new FunctionParam(p, LuaType.Unknown)).ToArray(), []);
				return new(Loc(cls.Path, token.Range, member), signature, type);
			}

			var parent = cls.Base;
			preferred = cls.Model;
			if (parent?.SyntaxKind == NameExpr)
			{
				owner = Name(parent);
				var symbol = cls.Model.ResolveNameAt(parent.Start);
				if (symbol?.Kind != SymbolKind.Local)
				{
					continue;
				}

				if (symbol.Syntax?.Parent is not { SyntaxKind: LocalStat, } declaration)
				{
					return null;
				}

				var value = Expr(declaration).FirstOrDefault();
				if (value?.SyntaxKind == CallExpr)
				{
					continue;
				}

				parent = value;
			}

			if (parent?.SyntaxKind != RequireCallExpr || cls.Model.ResolveNameAt(parent.Start) is { Kind: SymbolKind.Local or SymbolKind.Param, })
			{
				return null;
			}

			var module = SemanticModel.ReadRequireModule(parent);
			if (module == null && parent.FirstChild(CallArgList) is { } list && Expr(list).FirstOrDefault() is { SyntaxKind: IndexExpr, } keyExpr)

			{
				module = index.Paths.GetValueOrDefault((Name(keyExpr.FirstChild(NameExpr)), Name(keyExpr)));
			}

			if (module == null || Workspace.FindModule(module)?.Model is not { } imported)
			{
				return null;
			}

			preferred = imported;
			var exports = imported.SyntaxTree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == ReturnStat && Ancestor(n, ClosureExpr) == null)
								  .Select(n => Name(Expr(n).FirstOrDefault())).Distinct().ToArray();
			if (exports.Length != 1)
			{
				return null;
			}

			owner = exports[0];
			if (!index.Classes[owner].Any(c => c.Model.SyntaxTree == imported.SyntaxTree))
			{
				return null;
			}
		}

		return null;
	}
}
