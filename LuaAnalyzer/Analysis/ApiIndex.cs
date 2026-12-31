using LuaAnalyzer.Parser;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LuaAnalyzer.Analysis;

public static partial class ApiDocumentation
{
	internal sealed class SourceNotes
	{
		private readonly string        text;
		private readonly string[]      lines;
		private readonly LineIndex     index;
		private readonly SemanticModel model;

		internal SourceNotes(SemanticModel source)
		{
			model = source;
			text  = source.SyntaxTree.Root.GetText();
			index = LineIndex.Parse(text);
			lines = text.ReplaceLineEndings("\n").Split('\n');
		}

		internal int Line(int offset)
		{
			return index.GetLineCol(Math.Clamp(offset, 0, text.Length), text)?.Line ?? 0;
		}

		internal string At(int offset)
		{
			return lines[Math.Min(Line(offset), lines.Length - 1)].Trim();
		}

		internal int? Site(string name, LuaType type)
		{
			if (type is not FunctionType)
			{
				return null;
			}

			var candidates = model.RootScope.Symbols.Where(s => ReferenceEquals(s.Type, type)).ToArray();
			if (candidates.FirstOrDefault(s => s.Name == name) is { } exact)
			{
				return exact.Range.Start;
			}

			if (candidates.Length == 1)
			{
				return candidates[0].Range.Start;
			}

			foreach (var ret in model.SyntaxTree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.ReturnStat && Workspace.IsChunkLevelReturn(n) && model.Builder.ReachableModuleReturns?.Contains(n.Start) != false))
			{
				var expr = ret.ChildNodes().FirstOrDefault(n => SemanticModel.IsExpression(n.SyntaxKind));
				if (expr == null)
				{
					continue;
				}

				if (expr.SyntaxKind == LuaSyntaxKind.TableObjectExpr)
				{
					var field = expr.ChildrenOfKind(LuaSyntaxKind.TableFieldAssign).FirstOrDefault(f => SemanticBuilder.KeyToken(f) is { } key && SemanticBuilder.MemberToken(key).Name == name);
					expr = field?.ChildNodes().LastOrDefault(n => SemanticModel.IsExpression(n.SyntaxKind));
				}
				else if (name != "default")
				{
					continue;
				}

				if (expr?.SyntaxKind == LuaSyntaxKind.NameExpr && model.FindSymbol(expr.NameText()) is { Type: FunctionType, } source)
				{
					return source.Range.Start;
				}
			}

			return model.FindSymbol(name) is { Type: FunctionType, } named ? named.Range.Start : null;
		}

		internal string[] BeforeLine(int line)
		{
			return Leading(line >= 0 && line < lines.Length ? index.GetOffset(line, 0, text) : null);
		}

		internal string[] Leading(int? offset)
		{
			if (offset == null)
			{
				return [];
			}

			var docs = new List<string>();
			for (var i = Math.Min(Line(offset.Value), lines.Length) - 1; i >= 0; i--)
			{
				var line = lines[i].Trim();
				if (!line.StartsWith("---", StringComparison.Ordinal))
				{
					break;
				}

				docs.Add(line[3..].Trim());
			}

			docs.Reverse();
			return docs.ToArray();
		}

		internal static string Description(string[] docs)
		{
			return string.Join("\n", docs.Where(s => !s.StartsWith('@') && !s.StartsWith('|'))).Trim();
		}

		internal string Function(string name, LuaType type)
		{
			var docs = Leading(Site(name, type));
			return string.Join("\n", docs.Where(s => !s.StartsWith('@') || s.StartsWith("@deprecated") || s.StartsWith("@see ") || s.StartsWith("@nodiscard") || s.StartsWith("@async") || ((s.StartsWith("@param ") || s.StartsWith("@return ")) && s.Contains('#'))));
		}

		internal string Field(int offset)
		{
			var line   = At(offset);
			var marker = line.IndexOf(" #", StringComparison.Ordinal);
			if (marker >= 0 && line.StartsWith("---"))
			{
				return line[(marker + 2)..].Trim();
			}

			return string.Join(" ", Leading(offset).Reverse().TakeWhile(s => !s.StartsWith('@')).Reverse());
		}
	}

	internal static IEnumerable<(string Label, string Type)> ClassMembers(ClassSymbol c, SourceNotes notes)
	{
		foreach (var name in c.Generics)
		{
			var bound    = c.GenericBounds.GetValueOrDefault(name);
			var fallback = c.GenericDefaults.GetValueOrDefault(name);
			if (bound != null || fallback != null)
			{
				yield return ("Generic", name + (bound == null ? "" : ": " + bound.DisplayName) + (fallback == null ? "" : " = " + fallback.DisplayName));
			}
		}

		foreach (var field in c.Fields.Where(f => f.Visibility != "private"))
		{
			var label = field.Name + (field.Optional ? "?" : "");
			yield return (label, field.Type.DisplayName);
			if (notes.Field(field.Range.Start) is { Length: > 0, } note)
			{
				yield return (label + " description", note);
			}

			if (field.Type is FunctionType fn)
			{
				foreach (var row in Signatures(fn).Skip(1))
				{
					yield return (label + " " + row.Label, row.Type);
				}
			}
		}

		foreach (var item in c.Indexers)
		{
			yield return ("[" + (item.KeyType?.DisplayName ?? "any") + "]", item.ValueType.DisplayName);
		}

		foreach (var op in c.Operators)
		{
			yield return ("Operator " + op.Name, (op.Operand == null ? "" : "(" + op.Operand.DisplayName + ") -> ") + op.Result.DisplayName);
		}
	}

	internal static IEnumerable<(string Name, SourceRange Range)> EnumMembers(EnumSymbol e)
	{
		return e.Fields.Concat(e.TableMembers.Select(p => (Name: p.Key, Range: p.Value.Range))).DistinctBy(p => p.Name);
	}

	internal static string EnumValue(EnumSymbol e, string key)
	{
		var value = e.TableMembers.TryGetValue(key, out var field) ? field.Value : e.ConstantNames.FirstOrDefault(p => p.Value == key).Key;
		return value == null ? null : new LiteralType(value).DisplayName;
	}

	internal static string AliasTitle(AliasSymbol a)
	{
		return a.Name + (a.Generics.Count == 0 ? "" : "<" + string.Join(", ", a.Generics) + ">");
	}

	public static string Json(IEnumerable<(string Module, SemanticModel Model)> documents, IReadOnlyDictionary<SemanticModel, string> files = null, AnalyzerConfig config = null, bool upstream = false, bool site = false)
	{
		config ??= AnalyzerConfig.Default;
		var modules = new List<object>();
		var types   = new List<object>();
		var globals = new List<object>();
		foreach (var (name, model) in documents.OrderBy(p => p.Module, StringComparer.Ordinal))
		{
			var file  = files?.GetValueOrDefault(model) ?? name;
			var notes = new SourceNotes(model);

			object Loc(int? site)
			{
				return site == null ? null : new { file, line = notes.Line(site.Value) + 1, };
			}

			object Member(string key, LuaType type, int? site, bool optional = false, string visibility = "public", object constant = null)
			{
				var docs        = notes.Leading(site);
				var deprecated  = docs.FirstOrDefault(d => d == "@deprecated" || d.StartsWith("@deprecated "));
				var reason      = deprecated?[11..].Trim();
				var description = SourceNotes.Description(docs);
				if (site != null && notes.At(site.Value).StartsWith("---@field"))
				{
					description = notes.Field(site.Value);
				}

				if (type is not FunctionType fn)
				{
					return new { type = "field", name = key, typ = type.DisplayName, optional, visibility, description, deprecated = deprecated != null, deprecation_reason = reason, loc = Loc(site), literal = constant == null ? type is LiteralType ? type.DisplayName : null : new LiteralType(constant).DisplayName, };
				}

				string Detail(string tag)
				{
					return tag?.Contains('#') == true ? tag[(tag.IndexOf('#') + 1)..].Trim() : null;
				}

				var returns = docs.Where(d => d.StartsWith("@return ")).ToArray();
				return new
				{
					type            = "fn", name = key, typ = fn.DisplayName, description, visibility, optional, deprecated = deprecated != null, deprecation_reason = reason, loc = Loc(site),
					generics        = fn.TypeParameters.Select(p => new { name = p.Key, @base        = p.Value?.DisplayName, @default = fn.GenericDefaults.GetValueOrDefault(p.Key)?.DisplayName, }),
					@params         = fn.Params.Select(p => new { name         = p.Name, typ         = p.Type.DisplayName, optional   = p.Optional, vararg = p.Vararg, desc = Detail(docs.FirstOrDefault(d => d.StartsWith("@param " + p.Name + " ") || d.StartsWith("@param " + p.Name + "? "))), }),
					returns         = fn.Returns.Select((r, i) => new { typ    = r.DisplayName, desc = Detail(returns.ElementAtOrDefault(i)), }),
					return_variants = fn.ReturnRows.Select(row => row.Select(t => t.DisplayName)), overloads = fn.Overloads.Select(o => o.DisplayName),
					is_async        = docs.Contains("@async"), is_meth                                       = site.HasValue && Regex.IsMatch(notes.At(site.Value), @"^function\s+[\w.]+:"), is_nodiscard = fn.NoDiscardMessage != null, nodiscard_message = fn.NoDiscardMessage,
				};
			}

			object[] Fields(ObjectType table)
			{
				return table.Fields.Where(f => f.Name != null).OrderBy(f => f.Name, StringComparer.Ordinal)
							.Select(f => Member(f.Name, f.ValueType, notes.Site(f.Name, f.ValueType) ?? f.Definition?.Range.Start, f.Optional, constant: f.Constant)).ToArray();
			}

			var exported = Workspace.InferExportType(model);
			if (exported is ModuleType m)
			{
				exported = m.ExportType;
			}

			var members = exported switch { ObjectType t => Fields(t), FunctionType f => [Member("default", f, notes.Site("default", f)),], _ => [], };
			var tags    = model.SyntaxTree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind is LuaSyntaxKind.DocTagNamespace or LuaSyntaxKind.DocTagUsing).ToArray();

			IEnumerable<string> TagNames(LuaSyntaxKind kind)
			{
				return tags.Where(t => t.SyntaxKind == kind).Select(t => t.FirstToken(LuaTokenKind.TkName)?.Text).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.Ordinal);
			}

			int typeStart = types.Count, globalStart = globals.Count;
			var ret       = model.SyntaxTree.Root.DescendantsAndSelf().FirstOrDefault(n => n.SyntaxKind == LuaSyntaxKind.ReturnStat && Workspace.IsChunkLevelReturn(n) && model.Builder.ReachableModuleReturns?.Contains(n.Start) != false);
			if (!upstream || ret != null)
			{
				object module = new { name, file, typ = upstream && exported is ObjectType ? null : exported?.DisplayName, members = upstream && !site && exported is FunctionType ? Array.Empty<object>() : members, @namespace = TagNames(LuaSyntaxKind.DocTagNamespace).LastOrDefault(), @using = TagNames(LuaSyntaxKind.DocTagUsing).ToArray(), };
				modules.Add(upstream ? ProjectItem(module, notes, site, notes.Leading(ret?.Start)) : module);
			}

			foreach (var c in model.Classes.OrderBy(c => c.Name, StringComparer.Ordinal))

			{
				types.Add(new
				{
					type     = "class", name = c.Name, is_interface = c.IsInterface, description = c.Description, loc = new[] { Loc(c.Range.Start), }, bases = c.BaseTypes.Select(t => t.DisplayName),
					generics = c.Generics.Select(g => new { name = g, @base = c.GenericBounds.GetValueOrDefault(g)?.DisplayName, @default = c.GenericDefaults.GetValueOrDefault(g)?.DisplayName, }),
					members  = Analysis.ClassMembers.DeclaredFields(c, true).Select(f => Member(f.Name, f.Type, f.Range.Start, f.Optional, f.Visibility)),
					indexers = c.Indexers.Select(i => new { key = i.KeyType?.DisplayName, typ = i.ValueType.DisplayName, }), operators = c.Operators.Select(o => new { name = o.Name, operand = o.Operand?.DisplayName, result = o.Result?.DisplayName, }),
				});
			}

			foreach (var e in model.Enums.OrderBy(e => e.Name, StringComparer.Ordinal))

			{
				types.Add(new { type = "enum", name = e.Name, typ = e.BaseType?.DisplayName, loc = new[] { Loc(e.Range.Start), }, description = SourceNotes.Description(notes.Leading(e.Range.Start)), members = EnumMembers(e).Select(f => new { type = "field", name = f.Name, literal = EnumValue(e, f.Name), loc = Loc(f.Range.Start), }), });
			}

			foreach (var a in model.Aliases.OrderBy(a => a.Name, StringComparer.Ordinal))

			{
				types.Add(new { type = "alias", name = a.Name, typ = a.Type.DisplayName, loc = new[] { Loc(a.Range.Start), }, description = SourceNotes.Description(notes.Leading(a.Range.Start)), generics = a.Generics.Select(g => new { name = g, @base = a.GenericBounds.GetValueOrDefault(g)?.DisplayName, @default = a.GenericDefaults.GetValueOrDefault(g)?.DisplayName, }), });
			}

			foreach (var s in model.RootScope.Symbols.Where(s => s.Kind == SymbolKind.Global && s.Syntax != null).OrderBy(s => s.Name, StringComparer.Ordinal))

			{
				globals.Add(s.Type is ObjectType table ? new { type = "table", name = s.Name, loc = Loc(s.Range.Start), members = Fields(table), } : new { type = "field", name = s.Name, typ = s.Type.DisplayName, loc = Loc(s.Range.Start), description = SourceNotes.Description(notes.Leading(s.Range.Start)), signature = s.Type is FunctionType ? Member(s.Name, s.Type, s.Range.Start) : null, });
			}

			if (upstream)
			{
				for (var i = typeStart; i < types.Count; i++)
				{
					types[i] = ProjectItem(types[i], notes, site);
				}

				for (var i = globalStart; i < globals.Count; i++)
				{
					globals[i] = ProjectItem(globals[i], notes, site);
				}
			}
		}

		var settings = new
		{
			runtime = new { version = config.RuntimeVersion.ToString(), requirePattern = config.RequirePattern, extensions = config.Extensions, requireLikeFunction = config.RequireLikeFunction, },
			strict = new
			{
				requirePath            = config.StrictRequirePath, arrayIndex                     = config.StrictArrayIndex, typeCall = config.StrictTypeCall,
				metaOverrideFileDefine = config.MetaOverrideFileDefine, docBaseConstMatchBaseType = config.DocBaseConstMatchBaseType,
			},
			workspace      = new { enableReindex = config.EnableReindex, reindexDuration                       = config.ReindexDuration, encoding                     = config.WorkspaceEncoding, ignoreDir                               = config.IgnoreDir, ignoreGlobs                              = config.IgnoreGlobs, },
			diagnostics    = new { enable        = config.DiagnosticsEnabled, diagnosticInterval               = config.DiagnosticInterval, disable                   = config.DisabledDiagnostics.Order(StringComparer.Ordinal), globals = config.Globals.Order(StringComparer.Ordinal), globalsRegex = config.GlobalsRegex, },
			completion     = new { enable        = config.CompletionEnabled, autoRequire                       = config.AutoRequire, autoRequireSeparator             = config.AutoRequireSeparator, autoRequireFunction                  = config.AutoRequireFunction, autoRequireNamingConvention    = config.AutoRequireNamingConvention, callSnippet = config.CallSnippet, baseFunctionIncludesName = config.BaseFunctionIncludesName, postfix = config.Postfix, },
			hint           = new { enable        = config.HintsEnabled, paramHint                              = config.ParamHint, localHint                          = config.LocalHint, indexHint                                       = config.IndexHint, metaCallHint                             = config.MetaCallHint, enumParamHint              = config.EnumParamHint, overrideHint           = config.OverrideHint, },
			hover          = new { enable        = config.HoverEnabled, }, references           = new { enable = config.ReferencesEnabled, }, codeLens = new { enable = config.CodeLensEnabled, },
			documentColor  = new { enable        = config.DocumentColorEnabled, }, inlineValues = new { enable = config.InlineValuesEnabled, },
			semanticTokens = new { enable        = config.SemanticTokensEnabled, renderDocumentationMarkup     = config.RenderDocumentationMarkup, }, doc = new { knownTags = config.KnownTags.Order(StringComparer.Ordinal), },
		};
		return JsonSerializer.Serialize(new { modules, types, globals, config = upstream ? DocumentConfig(config, settings) : (object)settings, }, new JsonSerializerOptions { WriteIndented = true, });
	}
}
