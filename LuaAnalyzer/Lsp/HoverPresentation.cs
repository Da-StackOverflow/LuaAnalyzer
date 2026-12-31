using System.Text.RegularExpressions;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private static string HoverType(LuaType type)
	{
		if (type is TupleType tuple)
		{
			return "(" + string.Join(",", tuple.Elements.Select(HoverType)) + ")";
		}

		if (type is GenericType generic)
		{
			return HoverType(generic.Base) + "<" + string.Join(",", generic.Args.Select(HoverType)) + ">";
		}

		if (type is FunctionType fn)
		{
			return "fun" + HoverSignature(fn, false);
		}

		if (type is NullableType opt)
		{
			return HoverType(opt.Inner) + "?";
		}

		if (type is UnionType union)
		{
			var values = union.Types.Where(t => !t.Equals(LuaType.Nil)).Select(HoverType).Distinct().OrderBy(t => t == "integer" ? 1 : 0).ToArray();
			return (values.Length == 1 ? values[0] : "(" + string.Join("|", values) + ")") + (union.Types.Any(t => t.Equals(LuaType.Nil)) ? "?" : "");
		}

		return type.DisplayName;
	}

	private static string HoverSignature(FunctionType fn, bool method)
	{
		var args = fn.Params.Skip(method && fn.Params.FirstOrDefault()?.Name == "self" ? 1 : 0).Select(p => (p.Vararg ? "..." : p.Name) + (p.Type.Equals(LuaType.Unknown) ? "" : ": " + HoverType(p.Type) + (p.Optional && p.Type is not NullableType ? "?" : "")));
		return "(" + string.Join(", ", args) + ")" + (fn.Returns.Count == 0 ? "" : " -> " + string.Join(", ", fn.Returns.Select(HoverType)));
	}

	private static string ScalarHover(Workspace workspace, LuaFile file, int offset, HoverInfo hover)
	{
		static SyntaxNode At(SyntaxNode root, int position)
		{
			while (root.ChildNodes().FirstOrDefault(n => n.Start <= position && position < n.End) is { } next)
			{
				root = next;
			}

			return root;
		}

		static SyntaxNode Initializer(SyntaxNode site)
		{
			if (site?.SyntaxKind == TableFieldAssign)
			{
				return site.ChildNodes().LastOrDefault(n => SemanticModel.IsExpression(n.SyntaxKind));
			}

			if (site?.Parent is not { SyntaxKind: LocalStat or AssignStat } statement || statement.FirstToken(LuaTokenKind.TkAssign) is not { } assign || site.Start >= assign.Start)
			{
				return null;
			}

			var slot = statement.ChildNodes().Count(n => n.Start < site.Start && (n.SyntaxKind == LocalName || SemanticModel.IsExpression(n.SyntaxKind)));
			return statement.ChildNodes().Where(n => n.Start > assign.Start && SemanticModel.IsExpression(n.SyntaxKind)).ElementAtOrDefault(slot);
		}

		var model = file.Model;
		var node = At(model.SyntaxTree.Root, offset);
		var field = node.SyntaxKind is TableFieldAssign or IndexExpr;
		var expr = Initializer(node);
		if (expr == null && node.SyntaxKind == IndexExpr && node.FirstChild(NameExpr) is { } receiver)
		{
			var symbol = model.ResolveNameAt(receiver.Start);
			if (symbol?.Kind is null or SymbolKind.Global)
			{
				symbol = workspace.Symbols.FindValue(receiver.NameText()) ?? symbol;
			}

			if (Initializer(symbol?.Syntax) is { SyntaxKind: TableObjectExpr } table)
			{
				var entry = table.ChildrenOfKind(TableFieldAssign).LastOrDefault(f => SemanticBuilder.KeyToken(f)?.Text == hover.Name);
				if (entry != null)
				{
					if (symbol.FilePath != null && workspace.FindFile(symbol.FilePath) is { } provider)
					{
						workspace.BindOpenFile(provider.Path);
						model = provider.Model;
					}

					expr = Initializer(entry);
				}
			}
		}

		if (expr == null && field && hover.Location is { Range.Length: > 0 } loc && workspace.FindFile(loc.FilePath ?? file.Path) is { } target)
		{
			var site = At(target.Model.SyntaxTree.Root, loc.Range.Start);
			if (site.SyntaxKind is TableFieldAssign or IndexExpr)
			{
				model = target.Model;
				expr = Initializer(site);
			}
		}

		if (expr == null && node.SyntaxKind == NameExpr)
		{
			expr = node;
		}

		var value = model.Builder.HoverConstant(expr);
		if (value == null && expr == node && node.SyntaxKind == NameExpr && model.ResolveNameAt(node.Start)?.Kind is null or SymbolKind.Global &&
			workspace.Symbols.FindValue(hover.Name) is { FilePath: not null } global && workspace.FindFile(global.FilePath) is { } owner &&
			Initializer(global.Syntax) is { SyntaxKind: LiteralExpr or UnaryExpr or BinaryExpr or ParenExpr } initializer)
		{
			workspace.BindOpenFile(owner.Path);
			value = owner.Model.Builder.HoverConstant(initializer);
		}
		var display = value switch
		{
			string s => "string = " + System.Text.Json.JsonSerializer.Serialize(s, ScalarJson),
			bool b => b ? "boolean = true" : "boolean = false",
			long or int or double => "number = " + Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
			_ => null,
		};
		return display == null ? null : $"{(field ? "(field)" : hover.Kind)} {hover.Name}: {display}";
	}

	private static readonly System.Text.Json.JsonSerializerOptions ScalarJson = new()
	{
		Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	private string PresentHover(LanguageService service, LuaFile file, int offset, HoverInfo hover, string original)
	{
		const string separator = "\n\n---\n\n";

		static string Fence(string s)
		{
			return "```lua\n" + s + "\n```";
		}

		var ws    = service.Workspace;
		var model = file.Model;
		var root  = model.SyntaxTree.Root;
		var token = root.Descendants().Where(n => n.Start <= offset && offset <= n.End).SelectMany(n => n.ChildTokens()).FirstOrDefault(t => t.Start <= offset && offset <= t.End && t.TokenKind == LuaTokenKind.TkName);
		if (token == null)
		{
			return original;
		}

		var node = token.Parent;
		var name = hover.Name;
		var type = hover.Type;
		var kind = hover.Kind.ToLowerInvariant();
		var doc  = original.StartsWith(hover.Contents, StringComparison.Ordinal) ? original[hover.Contents.Length..].Trim() : "";

		string Render(string label)
		{
			return Fence(label) + (doc.Length == 0 ? "" : separator + doc);
		}

		if (hover.Contents.StartsWith("```lua\n(field) ", StringComparison.Ordinal) && hover.Location is { Range.Length: 0, FilePath: not null, } dynamicLocation && ws.FindFile(dynamicLocation.FilePath) is { } dynamicFile)
		{
			var exported = dynamicFile.Model.Builder.SingleExport()?.NameText();
			var methods  = dynamicFile.Model.SyntaxTree.Root.Descendants().Where(n => n.SyntaxKind == FuncStat).Select(n => n.FirstChild(IndexExpr)).Where(i => i != null && i.FirstChild(NameExpr)?.NameText() == exported).Select(i => SemanticBuilder.NavigationKey(i)?.Text).Where(s => s != null).Distinct().ToArray();
			return original + (methods.Length > 0 ? separator + string.Join(", ", methods.Select(s => "`" + s + "`")) : "");
		}

		var source = file;
		var site   = node;
		if (hover.Location is { } location && (location.FilePath == null ? file : ws.FindFile(location.FilePath)) is { } origin)
		{
			source = origin;
			site   = source.Model.SyntaxTree.Root.Descendants().LastOrDefault(n => n.Start <= location.Range.Start && n.End > location.Range.Start) ?? node;
		}

		static string Description(SyntaxNode tag)
		{
			if (tag == null)
			{
				return "";
			}

			var value = tag.TagDescription()?.GetText().Trim();
			if (string.IsNullOrEmpty(value))
			{
				var last = tag.ChildNodes().LastOrDefault();
				if (last != null)
				{
					value = tag.GetText()[(last.End - tag.Start)..].Trim();
				}
			}

			return value?.TrimStart('#', '@').Trim() ?? "";
		}

		static string[] Comments(string text, int start)
		{
			var line  = text.LastIndexOf('\n', Math.Max(0, start - 1));
			var lines = new List<string>();
			while (line > 0)
			{
				var prev = text.LastIndexOf('\n', line - 1);
				var s    = text[(prev + 1)..line].Trim();
				if (!s.StartsWith("--"))
				{
					break;
				}

				lines.Add(s.TrimStart('-').Trim());
				line = prev;
			}

			lines.Reverse();
			return lines.ToArray();
		}

		if (kind is "param" or "parameter")
		{
			var owner = site;
			while (owner != null && owner.SyntaxKind is not (LocalFuncStat or FuncStat))
			{
				owner = owner.Parent;
			}

			var suffix = "";
			if (owner != null)
			{
				var tags = source.Model.Builder.FindLeadingDocs(owner).SelectMany(t => t.ChildNodes()).ToArray();
				doc = Description(tags.FirstOrDefault(t => t.SyntaxKind == DocTagParam && t.NameText() == name));
				foreach (var tag in tags.Where(t => t.SyntaxKind == DocTagGeneric))
				{
					var bound = Regex.Match(tag.GetText(), @"\b" + Regex.Escape(type.DisplayName) + @"\s*(?:extends\s+|:)\s*([^,\s]+)");
					if (bound.Success)
					{
						suffix = " extends " + bound.Groups[1].Value;
					}
				}
			}

			return Render("(parameter) " + name + ": " + HoverType(type) + suffix);
		}

		if (kind is "class" or "alias")
		{
			var tag = node;
			while (tag != null && tag.SyntaxKind is not (DocTagClass or DocTagAlias))
			{
				tag = tag.Parent;
			}

			var label = "(" + kind + ") " + name;
			if (tag != null)
			{
				var generic = Regex.Match(tag.GetText(), Regex.Escape(name) + @"(<[^>]+>)");
				if (generic.Success)
				{
					label += Regex.Replace(generic.Groups[1].Value, @"\s*:\s*", " extends ");
				}

				doc = string.Join("\n", Comments(file.Text, tag.Start).Reverse().TakeWhile(s => !s.StartsWith('@')).Reverse());
			}

			if (kind == "alias")
			{
				label += " = " + (type is MappedType ? HoverType(type).Replace(" }", "; }") : HoverType(type));
				if (tag?.Parent != null)
				{
					foreach (Match m in Regex.Matches(tag.Parent.GetText(), @"---\|\s*['"" ]([^'""\r\n]+)['""]\s*#\s*([^\r\n]+)"))
					{
						label += "\n    | \"" + m.Groups[1].Value + "\" -- " + m.Groups[2].Value.Trim();
					}
				}

				return Render(label.Contains('\n') ? label + "\n" : label);
			}

			if (model.FindClass(name) is { } cls)
			{
				if (cls.Bases.Contains("Attribute") && cls.Operators.LastOrDefault(o => o.Name == "call").Operand is FunctionType attr)
				{
					return Render(label + HoverSignature(attr, false));
				}

				return Render(label + (cls.Generics.Count == 0 ? Shape(cls) : ""));
			}

			return Render(label);
		}

		string Shape(ClassSymbol cls)
		{
			var members = new List<string>();
			foreach (var field in cls.Fields.DistinctBy(f => f.Name))
			{
				var value = field.Type is FunctionType ? "function" : HoverType(field.Type);
				members.Add(field.Name + ": " + value + (field.Optional && !value.EndsWith('?') ? "?" : ""));
			}

			foreach (var field in cls.Indexers.Where(f => f.KeyType != null && !f.KeyType.Equals(LuaType.Nil)))

			{
				members.Add("[" + HoverType(field.KeyType) + "]: " + (field.ValueType is LiteralType literal ? literal.Value switch { string => "string", bool => "boolean", double => "number", _ => "integer", } + " = " : "") + HoverType(field.ValueType));
			}

			return members.Count == 0 ? "" : " {\n    " + string.Join(",\n    ", members) + ",\n}";
		}

		var expression = node;
		if (node.SyntaxKind == LocalName && node.Parent?.SyntaxKind == LocalStat)
		{
			expression = node.Parent.ChildNodes().FirstOrDefault(n => SemanticModel.IsExpression(n.SyntaxKind)) ?? node;
		}

		if (node.SyntaxKind == TableFieldAssign)
		{
			expression = node.ChildNodes().LastOrDefault(n => SemanticModel.IsExpression(n.SyntaxKind)) ?? node;
		}

		var     keyName      = expression.SyntaxKind == IndexExpr ? SemanticBuilder.NavigationKey(expression)?.Text : token.Text;
		LuaType receiverType = null;
		if (expression.SyntaxKind == IndexExpr && expression.ChildNodes().FirstOrDefault() is { } receiverExpr)
		{
			receiverType = model.InferExpression(receiverExpr);
		}

		if (node.SyntaxKind == TableFieldAssign && node.Parent is { } table)
		{
			var parent = table.Parent;
			if (parent?.SyntaxKind == LocalStat && parent.FirstChild(LocalName) is { } local)
			{
				receiverType = Declarations(model.RootScope).FirstOrDefault(s => s.Range.Start == local.Start)?.Type;
			}

			if (parent?.SyntaxKind == CallArgList && parent.Parent?.ChildNodes().FirstOrDefault() is { } callee && model.InferExpression(callee) is FunctionType callback)
			{
				var slot  = parent.ChildNodes().Count(n => SemanticModel.IsExpression(n.SyntaxKind) && n.Start < table.Start);
				var bound = model.Builder.Instantiate(callback, parent.Parent, model.RootScope.InnermostAt(offset));
				receiverType = bound.Params.ElementAtOrDefault(slot)?.Type;
			}
		}

		var visited = new HashSet<int>();
		while (expression.SyntaxKind == NameExpr && model.ResolveNameAt(expression.Start) is { } alias && visited.Add(alias.Range.Start) && alias.Syntax?.Parent is { SyntaxKind: LocalStat, } declaration && declaration.ChildNodes().FirstOrDefault(n => SemanticModel.IsExpression(n.SyntaxKind)) is { } init)
		{
			expression = init;
			if (init.SyntaxKind == IndexExpr)
			{
				keyName      = SemanticBuilder.NavigationKey(init)?.Text;
				receiverType = model.InferExpression(init.ChildNodes().First());
			}

			if (init.SyntaxKind == NameExpr && model.ResolveNameAt(init.Start) is { Kind: SymbolKind.Param, } parameter && type is UnionType branches && branches.Types.OfType<FunctionType>().FirstOrDefault() is { } narrowed && (model.InferAt(offset) is FunctionType || root.Descendants().Any(s => s.SyntaxKind == IfStat && s.Start > declaration.End && s.End <= offset && Regex.IsMatch(s.GetText(), @"^if\s+type\s*\(\s*" + Regex.Escape(alias.Name) + @"\s*\)\s*~=\s*['""]function['""]") && s.Descendants().Any(a => a.SyntaxKind == AssignStat && a.FirstChild(NameExpr)?.NameText() == alias.Name && a.FirstChild(ClosureExpr) != null))))

			{
				return Render("(parameter) " + parameter.Name + ": " + HoverType(narrowed));
			}
		}

		if (expression.SyntaxKind == IndexExpr && expression.FirstChild(NameExpr) is { } baseName && model.ResolveNameAt(baseName.Start)?.Syntax?.Parent is { } baseStatement && model.Builder.FindLeadingDocs(baseStatement).SelectMany(d => d.ChildrenOfKind(DocTagClass)).LastOrDefault()?.NameText() is { } declaredName && receiverType is not GenericType)
		{
			receiverType = LuaType.Named(declaredName);
		}

		if (kind == "variable" && node.SyntaxKind == IndexExpr)
		{
			foreach (var write in root.Descendants().Where(t => t.SyntaxKind == AssignStat && t.FirstChild(IndexExpr)?.FirstChild(NameExpr)?.NameText() == "self" && SemanticBuilder.NavigationKey(t.FirstChild(IndexExpr))?.Text == keyName))
			{
				var method = write.Parent;
				while (method != null && method.SyntaxKind != FuncStat)
				{
					method = method.Parent;
				}

				var ownerName = method?.FirstChild(IndexExpr)?.FirstChild(NameExpr);
				if (write.FirstChild(IndexExpr).Start != node.Start && (ownerName == null || receiverType == null || model.Builder.ReceiverClassName(ownerName) != ClassMembers.Name(receiverType)))
				{
					continue;
				}

				var rhs = write.ChildNodes().LastOrDefault();
				if (rhs == null)
				{
					continue;
				}

				var value = model.InferExpression(rhs);
				if (rhs.SyntaxKind == IndexExpr && rhs.FirstChild(NameExpr) is { } tableName && model.InferExpression(tableName) is GenericType { Base.DisplayName: "table", Args.Count: 2, } dictionary)
				{
					value = dictionary.Args[1];
				}

				if (!value.Equals(LuaType.Unknown))
				{
					return Render("(field) " + keyName + ": " + HoverType(value));
				}
			}
		}

		if (receiverType != null && keyName != null)
		{
			var options = receiverType is UnionType alternatives ? alternatives.Types : new[] { receiverType, };
			foreach (var option in options)
			{
				var declared = ClassMembers.Resolve(option, service.Symbols.FindClass).FirstOrDefault(f => f.Name == keyName);
				var cls      = service.Symbols.FindClass(declared?.DeclaringClass ?? ClassMembers.Name(option));
				if (cls?.FilePath == null || ws.FindFile(cls.FilePath) is not { } ownerFile)
				{
					continue;
				}

				var tags   = new List<SyntaxNode>();
				var inside = false;
				foreach (var t in ownerFile.Model.SyntaxTree.Root.Descendants())
				{
					if (t.SyntaxKind == DocTagClass)
					{
						inside = t.NameText() == cls.Name;
					}

					if (inside && t.SyntaxKind == DocTagField && t.FirstToken(LuaTokenKind.TkName)?.Text == keyName)
					{
						tags.Add(t);
					}
				}

				if (tags.Count == 0)
				{
					continue;
				}

				var map = new Dictionary<string, LuaType>();
				if (option is GenericType gen)
				{
					foreach (var (parameter, arg) in cls.Generics.Zip(gen.Args))
					{
						map[parameter] = arg;
					}
				}

				var methods = new List<(FunctionType Signature, string Doc)>();
				foreach (var tag in tags)
				{
					var fieldType = DocTypeBinder.Bind(tag.ChildNodes().FirstOrDefault());
					if (fieldType is FunctionType method)
					{
						if (node.SyntaxKind == TableFieldAssign && method.Params.Count > 0 && cls.Generics.Contains(method.Params[0].Type.DisplayName))
						{
							var slot       = method.Params[0].Type.DisplayName;
							var annotation = model.Builder.FindLeadingDocs(node).SelectMany(d => d.ChildrenOfKind(DocTagParam)).FirstOrDefault();
							if (annotation != null)
							{
								map[slot] = DocTypeBinder.Bind(annotation.ChildNodes().FirstOrDefault());
							}
							else if (!map.ContainsKey(slot) || map[slot].DisplayName == slot)
							{
								map[slot] = LuaType.Unknown;
							}
						}

						methods.Add(((FunctionType)ClassMembers.Replace(method, map), Description(tag)));
					}
				}

				var container = cls.Name.Contains('.') ? "\n\n&nbsp;&nbsp;in class `" + cls.Name + "`" : "";
				if (methods.Count > 0)
				{
					if (node.Parent?.SyntaxKind == FuncStat && model.Builder.FindLeadingDocs(node.Parent).Any(d => d.FirstChild(DocTagParam) != null) && node.Parent.FirstChild(ClosureExpr) is { } implementation)
					{
						var tagsForMethod = model.Builder.FindLeadingDocs(node.Parent).SelectMany(d => d.ChildNodes()).ToArray();
						var parameters    = tagsForMethod.Where(t => t.SyntaxKind == DocTagParam).Select(t => new FunctionParam(t.FirstToken(LuaTokenKind.TkDots) != null ? "..." : t.NameText(), DocTypeBinder.Bind(t.ChildNodes().FirstOrDefault()))).ToArray();
						var returns       = tagsForMethod.Where(t => t.SyntaxKind == DocTagReturn).Select(t => DocTypeBinder.Bind(t.Descendants().FirstOrDefault(n => n.SyntaxKind == TypeName))).ToArray();
						var primary       = new FunctionType(parameters, returns);
						doc = string.Join("\n", Comments(file.Text, node.Parent.Start).TakeWhile(s => !s.StartsWith('@'))).Trim();
						var title = "(method) " + cls.Name + ":" + keyName;
						return Render(title + HoverSignature(primary, false) + " (+" + methods.Count + " overloads)") + separator + string.Join("\n\n", methods.Select(m => Fence(title + HoverSignature(m.Signature, true))));
					}

					if (expression.Parent?.SyntaxKind == CallExpr && expression.Parent.FirstChild(CallArgList)?.ChildNodes().FirstOrDefault() is { } arg)
					{
						var actual  = model.InferExpression(arg);
						var matches = methods.Where(m => m.Signature.Params.Count > 0 && model.IsAssignable(m.Signature.Params[0].Type, actual)).ToList();
						if (matches.Count == 1)
						{
							methods = matches;
						}
					}

					string Header(FunctionType f)
					{
						var isMethod  = f.Params.FirstOrDefault() is { Name: "self", } first && (first.Type.DisplayName == "self" || first.Type.DisplayName == cls.Name);
						var signature = HoverSignature(f, isMethod);
						foreach (var p in f.Params.Where(p => p.Type.Equals(LuaType.Unknown) && !string.IsNullOrEmpty(p.Name)))
						{
							signature = Regex.Replace(signature, @"\b" + Regex.Escape(p.Name) + @"(?=[,)])", p.Name + ": unknown");
						}

						return (isMethod ? "(method) " : "(field) ") + cls.Name.Split('.').Last() + (isMethod ? ":" : ".") + keyName + signature;
					}

					var result = Fence(Header(methods[0].Signature) + (methods.Count > 1 ? " (+" + (methods.Count - 1) + " overloads)" : "")) + container;
					if (methods[0].Doc.Length > 0)
					{
						result += separator + methods[0].Doc;
					}

					if (methods.Count > 1)
					{
						result += (methods[0].Doc.Length == 0 ? separator + "---\n\n" : separator) + string.Join("\n\n", methods.Skip(1).Select(m => Fence(Header(m.Signature) + (m.Doc.Length > 0 ? " -- " + m.Doc : ""))));
					}

					return result;
				}

				var field = tags[0];
				var value = HoverType(ClassMembers.Replace(DocTypeBinder.Bind(field.ChildNodes().FirstOrDefault()), map));
				if (node.SyntaxKind == TableFieldAssign && node.FirstChild(LiteralExpr) is { } literal)
				{
					value += " = " + literal.GetText();
				}
				else if (node.Parent?.SyntaxKind == AssignStat && node.End <= node.Parent.FirstToken(LuaTokenKind.TkAssign)?.Start)
				{
					value = value.TrimEnd('?');
				}
				else if (field.FirstToken(LuaTokenKind.TkDocQuestion) != null && !value.EndsWith('?'))
				{
					value += "?";
				}

				var text = Description(field);
				return Fence("(field) " + keyName + ": " + value) + container + (text.Length == 0 ? "" : separator + text);
			}
		}

		if (type is FunctionType fn)
		{
			if (name == "pcall" && ws.Config.LoadStandardLibrary && model.RootScope.InnermostAt(offset).Lookup(name) == null && node.Parent?.FirstChild(CallArgList)?.ChildNodes().FirstOrDefault() is { } callbackExpr && model.InferExpression(callbackExpr) is FunctionType callback && callback.Returns.Count > 0)
			{
				var args    = string.Join(", ", callback.Params.Select(p => p.Name + ": " + HoverType(p.Type)));
				var results = callback.Returns.Select(HoverType).ToArray();
				var first   = results[0].TrimStart('(').TrimEnd(')');
				var output  = new List<string> { "(true|false)", "(" + first + "|string)", };
				output.AddRange(results.Skip(1).Select(s => (s.Contains('|') ? "(" + s + ")" : s) + "?"));
				var header   = "function pcall(f: " + (callback.Async ? "" : "sync ") + "fun(" + args + ") -> (" + string.Join(",", results) + ")" + (args.Length == 0 ? "" : ", " + args) + ") -> " + string.Join(", ", output);
				var standard = StandardTranslation.Module("global", _locale);
				var at       = standard.IndexOf("function pcall(", StringComparison.Ordinal);
				if (at > 0)
				{
					doc = "\n" + doc + string.Concat(Comments(standard, at).Where(l => l.StartsWith("@return_overload ")).Select(l => "\n\n@*return_overload* `" + l[17..].Trim().Replace("...", " ...") + "`"));
				}

				return Render(header);
			}

			var owner = site;
			if (SemanticBuilder.FunctionTarget(ws, model, expression) is { } target && ws.Files.FirstOrDefault(f => f.Model == target.Model) is { } defining)
			{
				source = defining;
				owner  = target.Model.SyntaxTree.Root.Descendants().FirstOrDefault(n => n.SyntaxKind == ClosureExpr && n.Start == target.Start)?.Parent ?? owner;
			}

			if (expression.SyntaxKind == IndexExpr && receiverType != null && service.Symbols.FindClass(ClassMembers.Name(receiverType)) is { FilePath: not null, } receiverClass && ws.FindFile(receiverClass.FilePath) is { } module)
			{
				var method = module.Model.Builder.MethodSites.FirstOrDefault(m => m.Class == receiverClass.Name && m.Member == keyName);
				if (method.Class != null && module.Model.SyntaxTree.Root.Descendants().FirstOrDefault(n => n.SyntaxKind == FuncStat && n.Start <= method.Range.Start && n.End >= method.Range.End) is { } methodOwner)
				{
					owner  = methodOwner;
					source = module;
				}
			}

			while (owner != null && owner.SyntaxKind is not (LocalFuncStat or FuncStat or AssignStat or LocalStat or TableFieldAssign or DocTagField))
			{
				owner = owner.Parent;
			}

			var title = "function " + name;
			if (owner != null)
			{
				var index    = owner.FirstChild(IndexExpr);
				var receiver = index?.FirstChild(NameExpr)?.NameText();
				if (owner.SyntaxKind == LocalFuncStat)
				{
					title = "local function " + (owner.FirstChild(LocalName)?.NameText() ?? owner.FirstToken(LuaTokenKind.TkName)?.Text ?? name);
				}
				else if (index != null && receiver != null)
				{
					var cls = source.Model.Builder.ReceiverClassName(index.FirstChild(NameExpr)) ?? receiver;
					title = (index.FirstToken(LuaTokenKind.TkColon) != null ? "(method) " + cls + ":" : "function " + cls + ".") + (SemanticBuilder.NavigationKey(index)?.Text ?? name);
				}
				else if (owner.SyntaxKind == FuncStat)
				{
					title = "function " + (owner.FirstChild(NameExpr)?.NameText() ?? name);
				}

				var lines       = Comments(source.Text, owner.Start);
				var pieces      = new List<string>();
				var description = string.Join("\n", lines.TakeWhile(s => !s.StartsWith('@'))).TrimEnd();
				if (expression.Parent?.SyntaxKind == CallExpr && fn.TypeParameters.Count > 0)
				{
					if (fn.Overloads.Count == 0)
					{
						fn = model.Builder.Instantiate(fn, expression.Parent, model.RootScope.InnermostAt(offset));
					}
					else
					{
						var bindings = fn.TypeParameters.Keys.ToDictionary(k => k, k => LuaType.Unknown);
						foreach (var (param, arg) in fn.Params.Zip(expression.Parent.FirstChild(CallArgList).ChildNodes().Where(n => SemanticModel.IsExpression(n.SyntaxKind))))

						{
							if (bindings.ContainsKey(param.Type.DisplayName))
							{
								bindings[param.Type.DisplayName] = model.InferExpression(arg) switch { LiteralType { Value: bool, } => LuaType.Boolean, LiteralType { Value: string, } => LuaType.String, var t => t, };
							}
						}

						FunctionType Apply(FunctionType f)
						{
							return new(f.Params.Select(p => new FunctionParam(p.Name, ClassMembers.Replace(p.Type, bindings), p.Optional, p.Vararg)).ToArray(), f.Returns.Select(t => ClassMembers.Replace(t, bindings)).ToArray(), f.Async);
						}

						var primary = Apply(fn);
						fn = new(primary.Params, primary.Returns, primary.Async) { Overloads = fn.Overloads.Select(Apply).ToArray(), };
					}
				}

				if (fn.Params.Any(p => p.TypeNameSlot != null) && expression.Parent?.SyntaxKind != CallExpr)

				{
					fn = new(fn.Params.Select(p => p.TypeNameSlot == null ? p : new(p.Name, LuaType.Named(p.TypeNameSlot), p.Optional, p.Vararg)).ToArray(), fn.Returns, fn.Async);
				}

				if (description.Length > 0)
				{
					pieces.Add(description);
				}

				foreach (var param in source.Model.Builder.FindLeadingDocs(owner).SelectMany(d => d.ChildrenOfKind(DocTagParam)))

				{
					if (Description(param) is { Length: > 0, } detail)
					{
						pieces.Add("@*param* `" + param.NameText() + "` — " + detail);
					}
				}

				foreach (var tag in source.Model.Builder.FindLeadingDocs(owner).SelectMany(d => d.ChildrenOfKind(DocTagReturnOverload)))
				{
					var content = tag.GetText().Trim();
					var start   = content.IndexOf("return_overload", StringComparison.Ordinal);
					if (start >= 0)
					{
						content = content[(start + 15)..].Trim();
					}

					var explanation = Description(tag);
					pieces.Add("@*return_overload* `" + content + "`" + (explanation.Length > 0 ? " — " + explanation : ""));
				}

				if (pieces.Count > 0)
				{
					doc = string.Join("\n\n", pieces);
				}

				foreach (var line in lines.Where(l => l.StartsWith("@see ") || (l.StartsWith('@') && !Enum.TryParse<LuaSyntaxKind>("DocTag" + l.Split(' ')[0][1..].Replace("_", ""), true, out _))))
				{
					var pair = line.Split(' ', 2);
					if (pair.Length == 2 && !line.StartsWith("@[") && !line.StartsWith("@return_overload"))
					{
						doc += (doc.Length > 0 ? separator : "") + "@*" + pair[0][1..] + "* " + pair[1];
					}
				}

				var signature = HoverSignature(fn, title.StartsWith("(method)"));
				var ret       = lines.Select(l => Regex.Match(l, @"^@return\s+(\S+)\s+(\w+)\s+(.+)$")).FirstOrDefault(m => m.Success);
				if (ret != null && signature.IndexOf(" -> ", StringComparison.Ordinal) is var pos && pos >= 0)
				{
					signature =  signature[..pos] + "\n  -> " + ret.Groups[2].Value + ": " + signature[(pos + 4)..] + "\n";
					doc       += (doc.Length > 0 ? "\n\n\n\n" : "") + "@*return* `" + ret.Groups[2].Value + "`  — " + ret.Groups[3].Value.TrimStart('@', '#', ' ');
				}

				if (fn.Overloads.Count > 0)
				{
					var extra = string.Join("\n\n", fn.Overloads.Select(f => Fence(title + HoverSignature(f, title.StartsWith("(method)")))));
					return Render(title + signature + " (+" + fn.Overloads.Count + " overloads)") + (doc.Length == 0 ? separator + "---\n\n" : separator) + extra;
				}

				return Render(title + signature);
			}
		}

		if (kind == "field")
		{
			if (node.Parent?.SyntaxKind == AssignStat && model.Builder.FindLeadingDocs(node.Parent).SelectMany(d => d.ChildrenOfKind(DocTagClass)).LastOrDefault()?.NameText() is { } className)
			{
				return Render("(field) " + name + ": " + className);
			}

			if (site.SyntaxKind == TableFieldAssign && source.Model.Builder.FindLeadingDocs(site).SelectMany(d => d.ChildrenOfKind(DocTagType)).LastOrDefault() is { } annotation)
			{
				doc = Description(annotation);
				return Render("(field) " + name + ": " + HoverType(DocTypeBinder.Bind(annotation.ChildNodes().FirstOrDefault())));
			}

			var tag = site;
			while (tag != null && tag.SyntaxKind != DocTagField)
			{
				tag = tag.Parent;
			}

			if (tag != null)
			{
				doc = Description(tag);
			}

			var value = HoverType(type);
			if (tag?.FirstToken(LuaTokenKind.TkDocQuestion) != null && !value.EndsWith('?'))
			{
				value += "?";
			}

			if (node.Parent?.SyntaxKind == AssignStat && node.End <= node.Parent.FirstToken(LuaTokenKind.TkAssign)?.Start)
			{
				value = value.TrimEnd('?');
			}

			return Render("(field) " + name + ": " + value);
		}

		if (kind is "local" or "global")
		{
			if (type is NullableType nullable && node.Parent?.SyntaxKind == AssignStat)
			{
				type = nullable.Inner;
			}

			var shape = ClassMembers.Name(type) is { } clsName && service.Symbols.FindClass(clsName) is { } named && named.Description != "stdlib" ? Shape(named) : "";
			return Render((kind == "local" ? "local " : "(global) ") + name + ": " + HoverType(type) + shape);
		}

		return original;
	}
}
