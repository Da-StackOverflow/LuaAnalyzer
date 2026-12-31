using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;

namespace LuaAnalyzer.Analysis;

internal sealed class RequireIndex
{
	private readonly Dictionary<string, (LuaFile File, int Start, HashSet<string> Fields)>  loaders = new();
	private readonly Dictionary<string, Dictionary<LuaFile, (SyntaxNode Value, bool Self)>> getters = new();

	private static SyntaxNode Unwrap(SyntaxNode n)
	{
		while (n?.SyntaxKind == ParenExpr)
		{
			n = Values(n).FirstOrDefault();
		}

		return n;
	}

	private static string FieldName(SyntaxNode n)
	{
		if (Name(n) is { } identifier)
		{
			return identifier;
		}

		if (Values(n).ToArray() is not [{ SyntaxKind: LiteralExpr, } key, _,])
		{
			return null;
		}

		var token = key.FirstToken(TkString) ?? key.FirstToken(TkLongString);
		return token == null ? null : SemanticModel.UnquoteLuaString(token.Text);
	}

	private readonly Dictionary<LuaFile, HashSet<string>> _methodsByFile = new();

	private void Getter(LuaFile file, string method, SyntaxNode fn, bool self = false)
	{
		if (getters.TryGetValue(method, out var entries))
		{
			entries.Remove(file);
		}
		if (Returned(fn) is not { } value)
		{
			return;
		}

		var first = value.DescendantsAndSelf().FirstOrDefault(n => n.SyntaxKind == NameExpr);
		if (first == null || fn.FirstChild(ParamList)?.ChildrenOfKind(ParamName).Any(p => Name(p) == Name(first)) == true)
		{
			return;
		}

		if (Name(first) != "self" && file.Model.ResolveNameAt(first.Start) is { Kind: SymbolKind.Local or SymbolKind.Param, })
		{
			return;
		}

		if (entries == null)
		{
			getters[method] = entries = new();
		}

		if (!_methodsByFile.TryGetValue(file, out var methods))
		{
			_methodsByFile[file] = methods = [];
		}

		methods.Add(method);
		entries[file] = (value, self);
	}

	private string Receiver(SyntaxNode n, HashSet<string> active, int depth = 0)
	{
		if (depth > 48 || Unwrap(n) is not { } node)
		{
			return null;
		}

		if (node.SyntaxKind == NameExpr)
		{
			return Name(node);
		}

		if (node.SyntaxKind == IndexExpr && Key(node) is { } key && Receiver(Values(node).FirstOrDefault(), active, depth + 1) is { } prefix)
		{
			return prefix + "." + key;
		}

		if (node.SyntaxKind != CallExpr || Values(node).FirstOrDefault() is not { SyntaxKind: IndexExpr, } method ||
			Receiver(method, active, depth + 1) is not { } path || !getters.TryGetValue(path, out var entries) || entries.Count != 1 || !active.Add(path))
		{
			return null;
		}

		var owner = path[..path.LastIndexOf('.')];
		if (loaders.TryGetValue(owner, out var origin) && !entries.ContainsKey(origin.File))
		{
			return null;
		}

		var (value, self) = entries.Values.Single();
		var result = self && method.FirstToken(TkColon) != null && PathOf(value) == "self" ? path[..path.LastIndexOf('.')] : Receiver(value, active, depth + 1);
		active.Remove(path);
		return result;
	}

	private readonly HashSet<string> ambiguous = new();

	private static IEnumerable<SyntaxNode> Values(SyntaxNode n)
	{
		return n.ChildNodes().Where(c => SemanticModel.IsExpression(c.SyntaxKind));
	}

	private static string Name(SyntaxNode n)
	{
		return n?.FirstToken(TkName)?.Text;
	}

	private static string Key(SyntaxNode n)
	{
		if (Name(n) is { } name)
		{
			return name;
		}

		var literal = Values(n).Skip(1).FirstOrDefault();
		if (literal?.SyntaxKind != LiteralExpr)
		{
			return null;
		}

		var t = literal.FirstToken(TkString) ?? literal.FirstToken(TkLongString);
		return t == null ? null : SemanticModel.UnquoteLuaString(t.Text);
	}

	private static string PathOf(SyntaxNode node)
	{
		if (node == null)
		{
			return null;
		}

		if (node.SyntaxKind == NameExpr)
		{
			return Name(node);
		}

		if (node.SyntaxKind == ParenExpr)
		{
			return PathOf(Values(node).FirstOrDefault());
		}

		if (node.SyntaxKind == IndexExpr && Key(node) is { } key && PathOf(Values(node).FirstOrDefault()) is { } parent)
		{
			return parent + "." + key;
		}

		return null;
	}

	private static SyntaxNode Returned(SyntaxNode fn)
	{
		if (fn?.SyntaxKind != ClosureExpr || fn.FirstChild(Block) is not { } body)
		{
			return null;
		}

		var statements = body.ChildNodes().Where(n => n.SyntaxKind != Comment).ToArray();
		if (statements.LastOrDefault() is not { SyntaxKind: ReturnStat, } ret)
		{
			return null;
		}

		var aliases = new Dictionary<string, SyntaxNode>();
		foreach (var statement in statements.SkipLast(1))
		{
			if (statement.SyntaxKind != LocalStat || statement.ChildrenOfKind(LocalName).ToArray() is not [var local,] ||
				Name(local) is not { } id || Values(statement).ToArray() is not [var rhs,] || aliases.ContainsKey(id))
			{
				return null;
			}

			aliases[id] = Unwrap(rhs);
		}

		var value = Unwrap(Values(ret).FirstOrDefault());
		while (value?.SyntaxKind == NameExpr && Name(value) is { } key && aliases.Remove(key, out var replacement))
		{
			value = replacement;
		}

		return value;
	}

	private static bool IsLoader(SyntaxNode table, SemanticModel model)
	{
		if (table?.SyntaxKind != TableObjectExpr)
		{
			return false;
		}

		var fields = table.ChildrenOfKind(TableFieldAssign).Where(f => FieldName(f) == "__index").ToArray();
		if (fields.Length != 1)
		{
			return false;
		}

		var fn = Values(fields[0]).LastOrDefault();
		if (Returned(fn) is not { SyntaxKind: RequireCallExpr, } call || call.FirstChild(CallArgList) is not { } args ||
			model.Builder.ShadowsRequire(call))
		{
			return false;
		}

		var key = fn.FirstChild(ParamList)?.ChildrenOfKind(ParamName).Skip(1).FirstOrDefault();
		return key != null && Values(args).ToArray() is [{ SyntaxKind: NameExpr, } arg,] && Name(arg) == Name(key)
			&& model.ResolveNameAt(arg.Start) is not { Kind          : SymbolKind.Local, };
	}

	internal RequireIndex(IEnumerable<LuaFile> files)
	{
		Add(files);
	}

	internal void Replace(LuaFile old, LuaFile current, IEnumerable<LuaFile> files)
	{
		if (old?.Text.Contains("setmetatable", StringComparison.Ordinal) == true || current?.Text.Contains("setmetatable", StringComparison.Ordinal) == true)
		{
			loaders.Clear();
			ambiguous.Clear();
			Add(files.Where(f => f.Text.Contains("setmetatable", StringComparison.Ordinal)));
		}

		if (old != null && _methodsByFile.Remove(old, out var methods))
		{
			foreach (var method in methods)
			{
				var entries = getters[method];
				entries.Remove(old);
				if (entries.Count == 0)
				{
					getters.Remove(method);
				}
			}
		}

		if (current != null && !current.Text.Contains("setmetatable", StringComparison.Ordinal))
		{
			Add([current]);
		}
	}

	private void Add(IEnumerable<LuaFile> files)
	{
		foreach (var file in files)
		{
			var locals = new Dictionary<string, SyntaxNode>();
			var fields = new Dictionary<string, HashSet<string>>();
			var root   = file.Model.SyntaxTree.Root;
			var block  = root.SyntaxKind == Block ? root : root.FirstChild(Block);
			if (block == null)
			{
				continue;
			}

			foreach (var statement in block.ChildNodes())
			{
				var values = Values(statement).ToArray();
				if (statement.SyntaxKind == LocalStat && Name(statement.FirstChild(LocalName)) is { } local && values.Length == 1)

				{
					locals[local] = values[0];
				}

				if (statement.SyntaxKind == AssignStat && values is [var lhs, var rhs,] && PathOf(lhs) is { } target)
				{
					if (locals.ContainsKey(target))
					{
						locals[target] = rhs;
					}

					if (loaders.TryGetValue(target, out var old) && old.File == file)
					{
						loaders.Remove(target);
					}

					if (_methodsByFile.TryGetValue(file, out var methods))
					{
						var prefix = target + ".";
						foreach (var method in methods)
						{
							if (method == target || method.StartsWith(prefix, StringComparison.Ordinal))
							{
								getters[method].Remove(file);
							}
						}
					}

					if (lhs.SyntaxKind == IndexExpr && rhs.SyntaxKind == ClosureExpr)
					{
						Getter(file, target, rhs);
					}

					var names = fields[target] = new();
					foreach (var field in rhs.ChildrenOfKind(TableFieldAssign))
					{
						if (FieldName(field) is not { } member)
						{
							continue;
						}

						names.Add(member);
						Getter(file, target + "." + member, Values(field).LastOrDefault());
					}

					if (target.LastIndexOf('.') is var dot && dot > 0 && fields.TryGetValue(target[..dot], out var parent))
					{
						parent.Add(target[(dot + 1)..]);
					}
				}

				if (statement.SyntaxKind == FuncStat && statement.FirstChild(IndexExpr) is { } methodNode && PathOf(methodNode) is { } methodPath)
				{
					Getter(file, methodPath, statement.FirstChild(ClosureExpr), methodNode.FirstToken(TkColon) != null);
					if (fields.TryGetValue(methodPath[..methodPath.LastIndexOf('.')], out var members))
					{
						members.Add(Key(methodNode));
					}
				}

				if (statement.FirstChild(SetmetatableCallExpr) is not { } set || set.FirstChild(CallArgList) is not { } args ||
					Values(args).ToArray() is not [var table, var meta,] || PathOf(table) is not { } receiver ||
					locals.ContainsKey(receiver.Split('.')[0]) || file.Model.ResolveNameAt(set.Start) is { Kind: SymbolKind.Local or SymbolKind.Param, })
				{
					continue;
				}

				if (meta.SyntaxKind == NameExpr)
				{
					meta = locals.GetValueOrDefault(Name(meta));
				}

				if (loaders.TryGetValue(receiver, out var previous) && previous.File != file)
				{
					ambiguous.Add(receiver);
				}

				if (IsLoader(meta, file.Model))
				{
					loaders[receiver] = (file, set.Start, fields.GetValueOrDefault(receiver) ?? new());
				}
				else
				{
					loaders.Remove(receiver);
				}
			}
		}
	}

	internal static LuaFile ForwardedOwner(Workspace workspace, LuaFile module)
	{
		var seen = new HashSet<LuaFile>();
		while (seen.Add(module))
		{
			var block = module.Model.SyntaxTree.Root.FirstChild(Block);
			if (block == null || block.ChildrenOfKind(ReturnStat).ToArray() is not [var ret,])
			{
				return module;
			}

			// A conditional chunk return can redirect the facade to another implementation.
			foreach (var branch in block.DescendantsAndSelf().Where(n => n.SyntaxKind == ReturnStat && n.Start != ret.Start))
			{
				var parent = branch.Parent;
				while (parent != null && parent.SyntaxKind != ClosureExpr)
				{
					parent = parent.Parent;
				}

				if (parent == null)
				{
					return module;
				}
			}

			var value   = Unwrap(Values(ret).FirstOrDefault());
			var visited = new HashSet<int>();
			while (value?.SyntaxKind == NameExpr && visited.Add(value.Start))
			{
				var symbol = module.Model.ResolveNameAt(value.Start);
				if (symbol?.Kind != SymbolKind.Local || symbol.Syntax?.Parent is not { SyntaxKind: LocalStat, } local ||
					local.ChildrenOfKind(LocalName).Count() != 1 || Values(local).ToArray() is not [var rhs,])
				{
					return module;
				}

				if (block.DescendantsAndSelf().Any(n => n.SyntaxKind == AssignStat && n.Start > local.Start && n.Start < ret.Start &&
					Values(n).TakeWhile(lhs => lhs.Start < n.FirstToken(TkAssign)?.Start).Any(lhs =>
						lhs.SyntaxKind == NameExpr && module.Model.ResolveNameAt(lhs.Start) == symbol)))
				{
					return module;
				}

				value = Unwrap(rhs);
			}

			if (value?.SyntaxKind != RequireCallExpr || module.Model.Builder.ShadowsRequire(value) ||
				SemanticModel.ReadRequireModule(value) is not { } path || workspace.FindModule(path) is not { } next)
			{
				return module;
			}

			module = next;
		}

		return null;
	}

	internal LuaFile Resolve(Workspace workspace, SyntaxNode index, Func<SyntaxNode, bool> shadowed)
	{
		if (loaders.Count == 0 || index.SyntaxKind != IndexExpr || Key(index) is not { Length: > 0, } key)
		{
			return null;
		}

		var receiver = Values(index).FirstOrDefault();
		while (receiver?.SyntaxKind == ParenExpr)
		{
			receiver = Values(receiver).FirstOrDefault();
		}

		var path = Receiver(receiver, new());
		if (path == null || ambiguous.Contains(path) || !loaders.TryGetValue(path, out var loader) || loader.Fields.Contains(key))
		{
			return null;
		}

		var first = receiver.DescendantsAndSelf().FirstOrDefault(n => n.SyntaxKind == NameExpr);
		if (first == null || shadowed(first))
		{
			return null;
		}

		var root = index;
		while (root.Parent != null)
		{
			root = root.Parent;
		}

		if (ReferenceEquals(root.Green, loader.File.Model.SyntaxTree.Root.Green) && index.Start <= loader.Start)
		{
			return null;
		}

		// Dynamic imports must honor the same mapping priority, strict mode and package boundaries.
		return workspace.FindModule(key);
	}
}
