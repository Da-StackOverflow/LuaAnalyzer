using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;

namespace LuaAnalyzer.Lsp;

public sealed partial class LspServer
{
	private static JsonObject Suggest(string label, int kind, string detail = null)
	{
		var item = new JsonObject { ["label"] = label, ["kind"] = kind, };
		if (detail != null)
		{
			item["labelDetails"] = new JsonObject { ["detail"] = detail, };
		}

		return item;
	}

	private bool CompleteDocLinks(LanguageService service, LuaFile file, string line, JsonArray items)
	{
		if (!line.StartsWith("---"))
		{
			return false;
		}

		var ws        = service.Workspace;
		var directive = Regex.Match(line, @"^---\s*@(namespace|using)\s+\w*$");
		if (directive.Success)
		{
			items.Clear();
			var use = directive.Groups[1].Value == "using";
			var own = file.Model.SyntaxTree.Root.Descendants().FirstOrDefault(x => x.SyntaxKind == DocTagNamespace)?.NameText();
			if (!use && own != null)
			{
				return true;
			}

			foreach (var ns in ws.Files.Where(f => f.Model != null).SelectMany(f => f.Model.SyntaxTree.Root.Descendants()).Where(x => x.SyntaxKind == DocTagNamespace).Select(x => x.NameText()).Distinct().Where(s => s != null && s != own))
			{
				items.Add(Suggest((use ? "using " : "") + ns, 9));
			}

			return true;
		}

		var see = Regex.IsMatch(line, @"^---\s*@see\s+");
		if (!see && !Regex.IsMatch(line, @"^---\s*(?:(?:\{lua:\w+\}|:lua:\w+:)|`|$)"))
		{
			return false;
		}

		items.Clear();
		if (!see && line.Count(c => c == '`') % 2 == 0)
		{
			return true;
		}

		var used = new HashSet<(string, int)>();

		void Add(string name, int kind, string detail = null)
		{
			if (!string.IsNullOrEmpty(name) && used.Add((name, kind)))
			{
				items.Add(Suggest(name, kind, detail));
			}
		}

		foreach (var source in ws.Files.Where(f => f.Model != null))
		{
			_requestToken.ThrowIfCancellationRequested();
			foreach (var c in source.Model.Classes)
			{
				Add(c.Name.Split('.')[0], c.Name.Contains('.') ? 9 : 7);
			}

			foreach (var s in source.Model.RootScope.Symbols.Where(s => s.Kind == SymbolKind.Global))
			{
				Add(s.Name, s.Type is FunctionType ? 3 : 21);
			}
		}

		// Stable label sorting preserves insertion order for same-named modules and files.
		foreach (var source in ws.Files.Where(f => f.Model != null && !f.ModuleName.Contains('.')))
		{
			_requestToken.ThrowIfCancellationRequested();
			Add(Path.GetFileNameWithoutExtension(source.Path), 17);
		}

		foreach (var c in file.Model.Classes)
		{
			foreach (var field in c.Fields.Where(f => f.Definition?.Parent?.SyntaxKind == DocTagField))
			{
				Add(field.Name, 6);
			}
		}

		foreach (var n in file.Model.SyntaxTree.Root.Descendants())
		{
			if (n.SyntaxKind == DocTagField)
			{
				Add(n.FirstToken(LuaTokenKind.TkName)?.Text, 6);
			}

			if (n.SyntaxKind is not (TableFieldAssign or IndexExpr))
			{
				continue;
			}

			if (n.SyntaxKind == IndexExpr && n.Parent?.SyntaxKind is not (AssignStat or FuncStat))
			{
				continue;
			}

			var name    = n.FirstToken(LuaTokenKind.TkName)?.Text;
			var closure = n.FirstChild(ClosureExpr) ?? n.Parent?.FirstChild(ClosureExpr);
			if (closure == null)
			{
				Add(name, 21);
			}
			else
			{
				var args = closure.FirstChild(ParamList)?.ChildrenOfKind(ParamName).Select(a => a.NameText()).ToList() ?? [];
				if (n.FirstToken(LuaTokenKind.TkColon) != null)
				{
					args.Insert(0, "self");
				}

				Add(name, 3, "(" + string.Join(", ", args) + ")" + (closure.GetText().Contains('\n') ? " -> nil" : ""));
			}
		}

		return true;
	}

	private void CompleteContext(LanguageService service, LuaFile file, int offset, JsonArray items, CompletionItem[] candidates, int trigger)
	{
		var text    = file.Text;
		var model   = file.Model;
		var symbols = service.Symbols;
		var before  = text[..offset];
		var line    = before[(before.LastIndexOf('\n') + 1)..].TrimStart();
		var labels  = new HashSet<string>();
		var scope   = model.RootScope.InnermostAt(Math.Max(0, offset - 1));
		var quoted  = Regex.IsMatch(line, "[\"'][^\"']*$") && line.Count(c => c is '\"' or '\'') % 2 == 1;

		void Literal(string value)
		{
			labels.Add(quoted ? value : new LiteralType(value).DisplayName);
		}

		var visited = new HashSet<string>();

		void Expand(LuaType type)
		{
			if (type == null || !visited.Add(type.DisplayName))
			{
				return;
			}

			switch (type)
			{
				case LiteralType { Value: string s, }: Literal(s); break;
				case LiteralType l when !quoted:       labels.Add(l.DisplayName); break;
				case UnionType u:
					foreach (var t in u.Types)
					{
						Expand(t);
					}

					break;
				case NullableType opt:                                        Expand(opt.Inner); break;
				case ArrayType array:                                         Expand(array.Element); break;
				case NamedType n when symbols.FindAlias(n.Name) is { } alias: Expand(alias.Type); break;
				case NamedType n when symbols.FindEnum(n.Name) is { } en:
					var decl     = model.SyntaxTree.Root.Descendants().FirstOrDefault(x => x.SyntaxKind == LocalStat && model.Builder.FindLeadingDocs(x).Any(d => d.FirstChild(DocTagEnum)?.NameText() == n.Name));
					var variable = decl?.FirstChild(LocalName)?.NameText() ?? n.Name;
					foreach (var (key, entry) in en.TableMembers)

					{
						if (quoted && entry.Value is string v)
						{
							labels.Add(v);
						}
						else if (!quoted)
						{
							labels.Add(variable + "." + key);
						}
					}

					break;
			}
		}

		if (CompleteDocLinks(service, file, line, items))
		{
			return;
		}

		ClassSymbol Receiver(string name)
		{
			var symbol = scope.Lookup(name) ?? symbols.FindValue(name);
			if (symbol?.Syntax?.Parent is { } stmt && model.Builder.FindLeadingDocs(stmt).SelectMany(d => d.ChildrenOfKind(DocTagClass)).LastOrDefault()?.NameText() is { } own && symbols.FindClass(own) is { } declared)
			{
				return declared;
			}

			var type = ClassMembers.Name(symbol?.Type ?? LuaType.Unknown);
			if (type != null && symbols.FindClass(type) is { } resolved)
			{
				return resolved;
			}

			if (symbol?.Kind == SymbolKind.Param && type != null)
			{
				var outer = scope.Parent?.Symbols.LastOrDefault(s => s.Type is FunctionType && s.Range.Start < offset)?.Type as FunctionType;
				if (outer?.TypeParameters.GetValueOrDefault(type) is NamedType parent)
				{
					return symbols.FindClass(parent.Name);
				}
			}

			return symbols.FindClass(name);
		}

		IEnumerable<FieldSymbol> Fields(ClassSymbol cls)
		{
			if (cls == null)
			{
				yield break;
			}

			var pending = new Queue<ClassSymbol>();
			pending.Enqueue(cls);
			var seen = new HashSet<string>();
			while (pending.TryDequeue(out var current))
			{
				if (!seen.Add(current.Name))
				{
					continue;
				}

				foreach (var field in current.Fields)
				{
					yield return field;
				}

				foreach (var parent in current.Bases)
				{
					if (symbols.FindClass(parent) is { } b)
					{
						pending.Enqueue(b);
					}
				}
			}
		}

		FunctionType Callable(LuaType type)
		{
			if (type is NullableType opt)
			{
				type = opt.Inner;
			}

			if (type is NamedType n)
			{
				type = symbols.FindAlias(n.Name)?.Type ?? type;
			}

			return type as FunctionType;
		}

		var assign = Regex.Match(line, @"^(\w+)\.(\w+)\s*=\s*$");
		if (assign.Success && Callable(Fields(Receiver(assign.Groups[1].Value)).FirstOrDefault(f => f.Name == assign.Groups[2].Value)?.Type) is { } callback)
		{
			var names = string.Join(", ", callback.Params.Select(p => p.Name));
			items.Clear();
			var item = Suggest("function(" + names + ") end", 3);
			item["insertText"]       = "function(" + names + ")\n\t" + (_snippetSupport ? "$0" : "") + "\nend";
			item["insertTextFormat"] = _snippetSupport ? 2 : 1;
			items.Add(item);
			return;
		}

		var table = Regex.Match(before, @"(?:local\s+(\w+)\s*=|([\w.]+)\s*\()\s*\{([^}]*)$");
		if (table.Success)
		{
			var contract = table.Groups[1].Success ? scope.Lookup(table.Groups[1].Value)?.Type : ((scope.Lookup(table.Groups[2].Value) ?? symbols.FindValue(table.Groups[2].Value))?.Type as FunctionType)?.Params.FirstOrDefault()?.Type;
			var body     = table.Groups[3].Value;

			IEnumerable<(string Name, LuaType Type)> Members(LuaType t)
			{
				return t is ObjectType obj ? obj.Fields.Select(f => (f.Name, f.ValueType)) : Fields(t != null && ClassMembers.Name(t) is { } id ? symbols.FindClass(id) : null).Select(f => (f.Name, f.Type));
			}

			foreach (Match inner in Regex.Matches(body, @"(\w+)\s*=\s*\{"))
			{
				contract = Members(contract).FirstOrDefault(f => f.Name == inner.Groups[1].Value).Type;
			}

			var fields = Members(contract).ToArray();
			var entry  = Regex.Match(body, @"(\w+)\s*=\s*$");
			if (entry.Success && fields.FirstOrDefault(f => f.Name == entry.Groups[1].Value).Type is { } target)
			{
				if (Callable(target) is { } func)
				{
					var args = "(" + string.Join(", ", func.Params.Select(p => p.Name)) + ")";
					items.Clear();
					var snippet = Suggest("fun", 15, args);
					snippet["insertText"]       = "function" + args + "\n\t" + (_snippetSupport ? "$0" : "") + "\nend";
					snippet["insertTextFormat"] = _snippetSupport ? 2 : 1;
					items.Add(snippet);
					return;
				}

				Expand(target);
				if (target is NamedType enumName && symbols.FindEnum(enumName.Name) is { } en && IsKeyEnum(service.Workspace, en))
				{
					labels.Clear();
					foreach (var key in en.TableMembers.Keys)
					{
						Literal(key);
					}
				}
			}
			else if (fields.Length > 0 && Regex.IsMatch(line, @"^\w*$"))
			{
				items.Clear();
				foreach (var field in fields.Where(f => f.Name != null && LanguageService.MatchesCompletionWord(line, f.Name) && !Regex.IsMatch(body, @"\b" + Regex.Escape(f.Name) + @"\s*=")))
				{
					items.Add(Suggest(field.Name + (Callable(field.Type) != null ? " =" : " = "), 10));
				}

				return;
			}
		}

		var attr = Regex.Match(line, @"^---\s*@(class|enum)\s*\(([^)]*)$");
		if (attr.Success)
		{
			var      used    = attr.Groups[2].Value.Split(',', StringSplitOptions.TrimEntries);
			string[] choices = attr.Groups[1].Value == "class" ? ["internal", "partial", "exact", "constructor", "file", "public", "private",] : ["internal", "key", "partial", "file", "public", "private",];
			items.Clear();
			foreach (var word in choices.Except(used))
			{
				items.Add(Suggest(word, 20));
			}

			return;
		}

		if (Regex.IsMatch(line, @"^---\s*@return\s+\w+\s+$"))
		{
			items.Clear();
			return;
		}

		var member = Regex.Match(line, @"([\w]+)([.:])\w*$");
		var colon  = member.Success && member.Groups[2].Value == ":";
		var dot    = member.Success || line.EndsWith("):") || line.EndsWith(").");
		if (Regex.IsMatch(line, @"\btype\s*\([^()]*\)\s*[=~]=\s*['""\w]*$"))
		{
			Expand(symbols.FindAlias("std.type")?.Type);
		}

		var call = Regex.Match(line, @"([\w.]+)\(([^()]*)$");
		if (call.Success && !dot)
		{
			var path      = call.Groups[1].Value.Split('.');
			int slot      = 0, depth = 0;
			var quote     = '\0';
			var arguments = call.Groups[2].Value;
			for (var i = 0; i < arguments.Length; i++)
			{
				var c = arguments[i];
				if (quote != '\0')
				{
					if (c == '\\')
					{
						i++;
					}
					else if (c == quote)
					{
						quote = '\0';
					}

					continue;
				}

				if (c is '\'' or '"')
				{
					quote = c;
				}
				else if (c is '{' or '[')
				{
					depth++;
				}
				else if (c is '}' or ']')
				{
					depth--;
				}
				else if (c == ',' && depth == 0)
				{
					slot++;
				}
			}

			var bound = scope.Lookup(path[0]) ?? symbols.FindValue(path[0]);
			var funcs = new List<FunctionType>();
			if (path.Length == 1 && bound?.Type is FunctionType fun)
			{
				funcs.Add(fun);
				funcs.AddRange(fun.Overloads);
				funcs.AddRange(fun.UnionBranches);
			}

			if (path.Length == 2)
			{
				var cls = Receiver(path[0]);
				funcs.AddRange(Fields(cls).Where(f => f.Name == path[1]).Select(f => Callable(f.Type)).OfType<FunctionType>());
				if (bound?.Syntax?.Parent is { } owner)

				{
					foreach (var tag in model.Builder.FindLeadingDocs(owner).SelectMany(d => d.ChildrenOfKind(DocTagField)).Where(t => t.FirstToken(LuaTokenKind.TkName)?.Text == path[1]))

					{
						if (DocTypeBinder.Bind(tag.ChildNodes().FirstOrDefault()) is FunctionType overload)
						{
							funcs.Add(overload);
						}
					}
				}
			}

			foreach (var fn in funcs)
			{
				if (slot >= fn.Params.Count)
				{
					continue;
				}

				var param = fn.Params[slot];
				Expand(param.Type);
				if (param.TypeNameSlot is { } key)
				{
					var tick       = key.IndexOf('`');
					var prefix     = tick < 0 ? "" : key[..tick];
					var constraint = fn.TypeParameters.GetValueOrDefault(key[(tick + 1)..]);
					Expand(constraint);
					foreach (var cls in symbols.Classes.Where(c => c.Description != "stdlib" && c.Range.Length > 0 && c.Name.StartsWith(prefix, StringComparison.Ordinal)))
					{
						_requestToken.ThrowIfCancellationRequested();
						var pending = new Stack<ClassSymbol>();
						pending.Push(cls);
						var seen = new HashSet<string>();
						while (pending.TryPop(out var current) && seen.Add(current.Name))
						{
							if (constraint == null || constraint == LuaType.Unknown || constraint == LuaType.Any || current.Name == constraint.DisplayName || current.BaseTypes.Any(t => t.Equals(constraint)))
							{
								Literal(cls.Name[prefix.Length..]);
								break;
							}

							foreach (var parent in current.Bases)
							{
								if (symbols.FindClass(parent) is { } baseClass)
								{
									pending.Push(baseClass);
								}
							}
						}
					}
				}

				if (param.Type is NamedType generic && fn.TypeParameters.TryGetValue(generic.Name, out var limit))
				{
					Expand(limit);
					if (limit is KeyOfType && slot > 0)
					{
						var arg     = call.Groups[2].Value.Split(',')[0].Trim();
						var argType = scope.Lookup(arg)?.Type;
						if (argType != null && ClassMembers.Name(argType) is { } cn && symbols.FindClass(cn) is { } cls)

						{
							foreach (var field in cls.Fields)
							{
								Literal(field.Name);
							}
						}

						if (arg.StartsWith('{'))
						{
							foreach (Match m in Regex.Matches(call.Groups[2].Value, @"\b(\w+)\s*="))
							{
								Literal(m.Groups[1].Value);
							}
						}
					}
				}
			}
		}

		if (labels.Count > 0 && (quoted || trigger == 2 || !call.Success || service.Workspace.Config.LoadStandardLibrary))
		{
			items.Clear();
		}
		else
		{
			var seen = new HashSet<string>();
			for (var i = items.Count - 1; i >= 0; i--)
			{
				var item      = items[i];
				var label     = (string)item["label"];
				var candidate = candidates[i];
				if (!dot && !service.Workspace.Config.LoadStandardLibrary && (candidate.Kind is CompletionItemKind.Keyword or CompletionItemKind.Module || (scope.Lookup(label) == null && symbols.FindValue(label) == null && candidate.Kind != CompletionItemKind.Class)))
				{
					items.RemoveAt(i);
					continue;
				}

				if (!dot && call.Success && labels.Count > 0 && scope.Lookup(label)?.Kind is not (SymbolKind.Local or SymbolKind.Param or SymbolKind.Global))
				{
					items.RemoveAt(i);
					continue;
				}

				if (!seen.Add(label))
				{
					items.RemoveAt(i);
					continue;
				}

				if (candidate.Type is FunctionType fn)
				{
					var parameters = fn.Params.Skip(colon && fn.Params.FirstOrDefault()?.Name == "self" ? 1 : 0);
					item["kind"]         = 3;
					item["labelDetails"] = new JsonObject { ["detail"] = "(" + string.Join(", ", parameters.Select(p => p.Name)) + ")", };
				}
				else if (dot && candidate.Kind == CompletionItemKind.Field)
				{
					item["kind"] = 6;
				}
			}
		}

		var chained = Regex.Match(line, @"(\w+):(\w+)\([^()]*\):$");
		if (chained.Success && Receiver(chained.Groups[1].Value) is { } ownerClass && ownerClass.FilePath != null && service.Workspace.FindFile(ownerClass.FilePath) is { } ownerFile)
		{
			var sites  = ownerFile.Model.Builder.MethodSites.Where(s => s.Class == ownerClass.Name).ToArray();
			var target = sites.FirstOrDefault(s => s.Member == chained.Groups[2].Value);
			var method = ownerFile.Model.SyntaxTree.Root.Descendants().FirstOrDefault(n => n.SyntaxKind == FuncStat && n.Start <= target.Range.Start && n.End >= target.Range.End);
			if (method?.Descendants().Any(n => n.SyntaxKind == ReturnStat && n.FirstChild(NameExpr)?.NameText() == "self") == true)

			{
				foreach (var site in sites.Where(s => !items.Any(i => (string)i["label"] == s.Member)))
				{
					var args = Fields(ownerClass).FirstOrDefault(f => f.Name == site.Member)?.Type as FunctionType;
					items.Add(Suggest(site.Member, 3, "(" + string.Join(", ", args?.Params.Where(p => p.Name != "self").Select(p => p.Name) ?? []) + ")"));
				}
			}
		}

		var afterCall = Regex.Match(line, @"(\w+)\([^()]*\)([.:])$");
		if (afterCall.Success && Receiver(afterCall.Groups[1].Value) is { } targetClass)
		{
			foreach (var result in targetClass.Operators.Where(o => o.Name == "call").Select(o => (o.Operand as FunctionType)?.Returns.FirstOrDefault()).OfType<LuaType>())

			{
				foreach (var field in ClassMembers.Resolve(result, symbols.FindClass))

				{
					if (Callable(field.Type) is { } method && !items.Any(i => (string)i["label"] == field.Name))
					{
						items.Add(Suggest(field.Name, 3, "(" + string.Join(", ", method.Params.Skip(afterCall.Groups[2].Value == ":" && method.Params.FirstOrDefault()?.Name == "self" ? 1 : 0).Select(p => p.Name)) + ")"));
					}
				}
			}
		}

		if (member.Success && !line.StartsWith("---"))
		{
			var name     = member.Groups[1].Value;
			var receiver = scope.Lookup(name) ?? symbols.FindValue(name);
			var cls      = Receiver(name);
			var prefix   = line[(member.Index + name.Length + 1)..];
			var owner    = (scope.Lookup(name) == null && cls?.Name == name) || (receiver?.Kind == SymbolKind.Global && cls?.Name == name) || (receiver?.Syntax?.Parent is { } declaration && model.Builder.FindLeadingDocs(declaration).Any(d => d.FirstChild(DocTagClass) != null));

			bool Hidden(string label)
			{
				return !owner && service.Workspace.Config.PrivateName.Any(pattern => Regex.IsMatch(label, "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$"));
			}

			for (var i = items.Count - 1; i >= 0; i--)
			{
				if (Hidden((string)items[i]["label"]))
				{
					items.RemoveAt(i);
				}
			}

			var known = items.Select(t => (string)t["label"]).ToHashSet();

			void Offer(string label, FunctionType fn, int kind = 6)
			{
				if (string.IsNullOrEmpty(label) || Hidden(label) || !LanguageService.MatchesCompletionWord(prefix, label) || !known.Add(label))
				{
					return;
				}

				if (fn != null)
				{
					items.Add(Suggest(label, 3, "(" + string.Join(", ", fn.Params.Skip(colon && fn.Params.FirstOrDefault()?.Name == "self" ? 1 : 0).Select(p => p.Name)) + ")"));
				}
				else if (!colon)
				{
					items.Add(Suggest(label, kind));
				}
			}

			foreach (var field in Fields(cls).Where(f => f.Visibility == "public" && f.Definition?.Parent?.SyntaxKind == DocTagField))
			{
				Offer(field.Name, Callable(field.Type));
			}

			if (cls?.FilePath != null && service.Workspace.FindFile(cls.FilePath) is { } declaringFile)
			{
				foreach (var indexer in cls.Indexers)
				{
					var comment = indexer.Definition?.Parent;
					while (comment != null && comment.SyntaxKind != Comment)
					{
						comment = comment.Parent;
					}

					var aliasTag = comment?.Descendants().LastOrDefault(t => t.SyntaxKind == DocAttributeUse && t.Start < indexer.Definition.Start && t.FirstChild(TypeName)?.NameText() == "index_alias");
					if (aliasTag != null)
					{
						Offer(aliasTag.FirstChild(DocAttributeCallArgList)?.FirstChild(LiteralExpr)?.GetText().Trim('"', '\''), Callable(indexer.ValueType), 21);
					}
				}

				foreach (var site in declaringFile.Model.Builder.MethodSites.Where(m => m.Class == cls.Name))
				{
					var entry = items.FirstOrDefault(i => (string)i["label"] == site.Member);
					if (entry != null && declaringFile.Model.SyntaxTree.Root.Descendants().FirstOrDefault(n => n.SyntaxKind == FuncStat && n.Start <= site.Range.Start && n.End > site.Range.Start) is { } declarationNode)
					{
						foreach (var tag in declaringFile.Model.Builder.FindLeadingDocs(declarationNode).SelectMany(d => d.ChildrenOfKind(DocTagOverload)))
						{
							if (DocTypeBinder.Bind(tag.FirstChild(TypeFun)) is not FunctionType overload || overload.Params.Count == 0 || !overload.Params.All(p => p.Type is LiteralType || p.Type.Equals(LuaType.Nil)))
							{
								continue;
							}

							var detailText = "(" + string.Join(", ", overload.Params.Select(p => p.Type.DisplayName)) + ")";
							if (overload.Returns.Count > 0)
							{
								detailText += "-> " + string.Join(", ", overload.Returns.Select(HoverType));
							}

							var alternative = entry.DeepClone();
							alternative["labelDetails"] = new JsonObject { ["detail"] = detailText, };
							items.Add(alternative);
						}
					}

					if (entry?["labelDetails"]?["detail"] is JsonValue detail && ((string)detail).EndsWith(')') && declaringFile.Model.SyntaxTree.Root.Descendants().Any(n => n.SyntaxKind == FuncStat && n.Start <= site.Range.Start && n.End > site.Range.Start && n.GetText().Contains('\n') && !n.Descendants().Any(t => t.SyntaxKind == ReturnStat)))
					{
						entry["labelDetails"]["detail"] = (string)detail + " -> nil";
					}
				}
			}

			if (receiver?.Syntax?.Parent is { } statement)
			{
				foreach (var tag in model.Builder.FindLeadingDocs(statement).SelectMany(d => d.ChildrenOfKind(DocTagField)))

				{
					if (tag.FirstToken(LuaTokenKind.TkName) is { } key)
					{
						Offer(key.Text, Callable(DocTypeBinder.Bind(tag.ChildNodes().FirstOrDefault())));
					}
				}

				var tableNode = statement.ChildNodes().FirstOrDefault(t => t.SyntaxKind is TableArrayExpr or TableObjectExpr);
				if (tableNode != null)
				{
					foreach (var attribute in tableNode.Descendants().Where(t => t.SyntaxKind == DocAttributeUse && t.FirstChild(TypeName)?.NameText() == "index_alias"))

					{
						Offer(attribute.FirstChild(DocAttributeCallArgList)?.FirstChild(LiteralExpr)?.GetText().Trim('"', '\''), null, 21);
					}
				}
			}

			if (receiver?.Type is GenericType { Base.DisplayName: "table", } genericTable && genericTable.Args.FirstOrDefault() is KeyOfType keys && keys.Target is NamedType enumType && symbols.FindEnum(enumType.Name) is { } enumeration)

			{
				foreach (var key in enumeration.TableMembers.Keys)
				{
					Offer(key, null);
				}
			}
		}

		foreach (var label in labels)
		{
			items.Add(Suggest(label, 20));
		}
	}
}
