namespace LuaAnalyzer.Analysis;

public sealed partial class GlobalSymbolTable
{
	private readonly Dictionary<string, ClassSymbol> _classes = new(StringComparer.Ordinal);
	private readonly Dictionary<string, AliasSymbol> _aliases = new(StringComparer.Ordinal);
	private readonly Dictionary<string, EnumSymbol>  _enums   = new(StringComparer.Ordinal);

	public IReadOnlyCollection<ClassSymbol> Classes
	{
		get => _classes.Values;
	}

	public IReadOnlyCollection<AliasSymbol> Aliases
	{
		get => _aliases.Values;
	}

	public IReadOnlyCollection<EnumSymbol> Enums
	{
		get => _enums.Values;
	}

	public void AddClass(ClassSymbol cls, string filePath = null)
	{
		cls.FilePath ??= filePath;
		MergeClass(cls, cls.Name);
	}

	private string[] _imports = [];

	private static string[] Names(Parser.SyntaxNode root, Parser.LuaSyntaxKind kind)
	{
		return root.DescendantsAndSelf()
				   .Where(n => n.SyntaxKind == kind).Select(n => n.FirstToken(Parser.LuaTokenKind.TkName)?.Text)
				   .Where(n => !string.IsNullOrEmpty(n)).Distinct(StringComparer.Ordinal).ToArray();
	}

	internal GlobalSymbolTable ForFile(Parser.SyntaxNode root, string path = null)
	{
		var space   = Names(root, Parser.LuaSyntaxKind.DocTagNamespace).LastOrDefault();
		var imports = Names(root, Parser.LuaSyntaxKind.DocTagUsing);
		if (space == null && imports.Length == 0 && _fileTypes.Count == 0 && _workspaceTypes.Count == 0)
		{
			return this;
		}

		var view = (GlobalSymbolTable)MemberwiseClone();
		view._imports = space == null ? imports : [space, .. imports,];
		if (path != null && _contexts.TryGetValue(path, out var context))
		{
			view._localTypes     = _fileTypes.GetValueOrDefault(context.File);
			view._internalTypes  = _workspaceTypes.GetValueOrDefault(context.Workspace);
			view._scopeFile      = context.File;
			view._scopeWorkspace = context.Workspace;
		}

		return view;
	}

	private readonly Dictionary<string, Dictionary<string, Symbol>>  _values     = new(StringComparer.Ordinal);
	private readonly Dictionary<string, Dictionary<string, LuaType>> _extensions = new(StringComparer.Ordinal);

	internal IEnumerable<(string Path, string File, LuaType Signature)> UniqueExtensions
	{
		get
		{
			foreach (var (path, entries) in _extensions)

			{
				if (entries.Count == 1)
				{
					var entry = entries.First();
					yield return (path, entry.Key, entry.Value);
				}
			}
		}
	}

	internal string UniqueMethodFile(string path)
	{
		return _extensions.TryGetValue(path, out var entries) && entries.Count == 1 ? entries.Keys.First() : null;
	}

	internal LuaType ExternalMethod(string path, string caller)
	{
		if (!_extensions.TryGetValue(path, out var entries) || entries.Count != 1)
		{
			return null;
		}

		var entry = entries.First();
		return CommandInputs.Paths.Equals(entry.Key, caller) ? null : entry.Value;
	}

	internal void IndexValues(SemanticModel model, string filePath)
	{
		if (filePath == null)
		{
			return;
		}

		foreach (var (path, signature) in model.Builder.GlobalMethods())
		{
			if (!_extensions.TryGetValue(path, out var entries))
			{
				_extensions[path] = entries = new(CommandInputs.Paths);
			}

			entries[filePath] = signature;
		}

		foreach (var s in model.RootScope.Symbols.Where(s => s.Kind == SymbolKind.Global && s.Syntax != null))
		{
			if (!_values.TryGetValue(s.Name, out var definitions))
			{
				_values[s.Name] = definitions = new(CommandInputs.Paths);
			}

			definitions[filePath] = new() { Name = s.Name, Kind = s.Kind, Type = s.Type, Range = s.Range, FilePath = filePath, Syntax = s.Syntax, };
		}
	}

	internal IEnumerable<Symbol> UniqueValues
	{
		get => _values.Values.Where(d => d.Count == 1).Select(d => d.Values.First());
	}

	internal IEnumerable<string> ValuePaths(string name)
	{
		return name != null && _values.TryGetValue(name, out var entries) ? entries.Keys : [];
	}

	internal Symbol FindValue(string name)
	{
		if (name == null || !_values.TryGetValue(name, out var defs) || defs.Count == 0)
		{
			return null;
		}

		var first = defs.Values.First();
		if (defs.Count == 1)
		{
			return first;
		}

		// Multiple declarations cannot supply a unique navigation site. Only expose a common value shape.
		if (first.Type is not FunctionType fn || fn.TypeParameters.Count != 0 || fn.Overloads.Count != 0 ||
			!defs.Values.All(d => d.Type is FunctionType other && other.TypeParameters.Count == 0 && other.Overloads.Count == 0 && other.Equals(fn)))
		{
			return null;
		}

		return new() { Name = name, Kind = SymbolKind.Global, Range = default, Type = new FunctionType(fn.Params, fn.Returns, fn.Async), };
	}

	private readonly Dictionary<(string Type, string Field), bool> _metaFields = new();

	private readonly Dictionary<string, List<(GlobalSymbolTable Owner, string Key)>> _fileKeys = new(CommandInputs.Paths);
	private readonly Dictionary<string, Dictionary<string, SemanticModel>> _providers = new();

	internal void RemoveEditorFile(LuaFile file, bool metaOverride)
	{
		var path = file.Path;
		foreach (var s in file.Model.RootScope.Symbols.Where(s => s.Kind == SymbolKind.Global))
		{
			if (_values.TryGetValue(s.Name, out var values) && values.Remove(path) && values.Count == 0)
			{
				_values.Remove(s.Name);
			}
		}

		foreach (var (name, _) in file.Model.Builder.GlobalMethods())
		{
			if (_extensions.TryGetValue(name, out var entries) && entries.Remove(path) && entries.Count == 0)
			{
				_extensions.Remove(name);
			}
		}

		_contexts.Remove(path);
		if (!_fileKeys.Remove(path, out var keys))
		{
			return;
		}

		foreach (var (owner, key) in keys)
		{
			var providers = owner._providers[key];
			providers.Remove(path);
			if (owner._classes.Remove(key, out var cls))
			{
				foreach (var field in cls.Fields)
				{
					owner._metaFields.Remove((key, field.Name));
				}
			}

			owner._aliases.Remove(key);
			owner._enums.Remove(key);
			foreach (var (source, declaration) in providers)
			{
				AddTypes(declaration, source, metaOverride, false, key);
			}
		}
	}

	internal void AddEditorFile(LuaFile file, bool metaOverride)
	{
		IndexValues(file.Model, file.Path);
		AddTypes(file.Model, file.Path, metaOverride, true);
	}

	public void AddFrom(SemanticModel model, string filePath = null, bool metaOverride = true)
	{
		IndexValues(model, filePath);
		AddTypes(model, filePath, metaOverride, false);
	}

	private void AddTypes(SemanticModel model, string filePath, bool metaOverride, bool track, string only = null)
	{
		if (model.Classes.Count == 0 && model.Aliases.Count == 0 && model.Enums.Count == 0)
		{
			return;
		}

		var space = Names(model.SyntaxTree.Root, Parser.LuaSyntaxKind.DocTagNamespace).LastOrDefault();

		string Qualify(string name)
		{
			return space == null || name.StartsWith(space + ".", StringComparison.Ordinal) ? name : space + "." + name;
		}

		bool Include(string name)
		{
			var key = Qualify(name);
			if (track)
			{
				var owner = Owner(model, filePath, key);
				if (!owner._providers.TryGetValue(key, out var providers))
				{
					owner._providers[key] = providers = new(CommandInputs.Paths);
				}

				if (providers.TryAdd(filePath, model))
				{
					if (!_fileKeys.TryGetValue(filePath, out var keys))
					{
						_fileKeys[filePath] = keys = [];
					}

					keys.Add((owner, key));
				}
			}

			return only == null || only == key;
		}

		var meta = model.SyntaxTree.Root.Descendants().Any(n => n.SyntaxKind == Parser.LuaSyntaxKind.DocTagMeta);
		foreach (var cls in model.Classes.Where(c => Include(c.Name)))
		{
			cls.FilePath ??= filePath;
			Owner(model, filePath, Qualify(cls.Name)).MergeClass(cls, Qualify(cls.Name), meta, metaOverride);
		}

		foreach (var alias in model.Aliases.Where(a => Include(a.Name)))
		{
			alias.FilePath ??= filePath;
			var key = Qualify(alias.Name);
			if (key == alias.Name)
			{
				Owner(model, filePath, key)._aliases[key] = alias;
			}
			else
			{
				var copy = new AliasSymbol { Name = key, Type = alias.Type, Range = alias.Range, FilePath = alias.FilePath, };
				copy.Generics.AddRange(alias.Generics);
				copy.ConstParameters.UnionWith(alias.ConstParameters);
				foreach (var (name, type) in alias.GenericBounds)
				{
					copy.GenericBounds[name] = type;
				}

				foreach (var (name, type) in alias.GenericDefaults)
				{
					copy.GenericDefaults[name] = type;
				}

				Owner(model, filePath, key)._aliases[key] = copy;
			}
		}

		foreach (var en in model.Enums.Where(e => Include(e.Name)))
		{
			en.FilePath ??= filePath;
			Owner(model, filePath, Qualify(en.Name)).MergeEnum(en, Qualify(en.Name));
		}
	}

	public ClassSymbol FindClass(string name)
	{
		return Scoped(name, t => t._classes);
	}

	public AliasSymbol FindAlias(string name)
	{
		return Scoped(name, t => t._aliases);
	}

	public EnumSymbol FindEnum(string name)
	{
		return Scoped(name, t => t._enums);
	}

	public LuaType ResolveNamed(string name)
	{
		if (FindAlias(name) is { } alias)
		{
			return alias.Type;
		}

		return LuaType.Named(name);
	}

	public IEnumerable<FieldSymbol> GetFields(string className, HashSet<string> visited = null)
	{
		visited ??= new(StringComparer.Ordinal);
		if (!visited.Add(className))
		{
			yield break;
		}

		if (FindClass(className) is not { } cls)
		{
			yield break;
		}

		foreach (var field in cls.Fields)
		{
			yield return field;
		}

		foreach (var @base in cls.Bases)
		{
			foreach (var field in GetFields(@base, visited))
			{
				yield return field;
			}
		}
	}

	public FieldSymbol FindField(string className, string fieldName)
	{
		return GetFields(className).FirstOrDefault(f => f.Name == fieldName);
	}

	public IEnumerable<CompletionItem> CompleteTypeName(string prefix)
	{
		var visible = new HashSet<string>(StringComparer.Ordinal);
		foreach (var space in _imports)

		{
			foreach (var item in CompleteQualified(space + "." + prefix))
			{
				if (!item.Label.StartsWith(space + ".", StringComparison.Ordinal))
				{
					continue;
				}

				var shortName = item.Label[(space.Length + 1)..];
				if (Matches(shortName, prefix) && visible.Add(shortName))

				{
					yield return new() { Label = shortName, InsertText = shortName, Kind = item.Kind, Detail = item.Detail, Type = item.Type, };
				}
			}
		}

		foreach (var item in CompleteQualified(prefix))
		{
			if (visible.Add(item.Label))
			{
				yield return item;
			}
		}
	}

	private IEnumerable<CompletionItem> CompleteQualified(string prefix)
	{
		foreach (var cls in _classes.Values)
		{
			if (Matches(cls.Name, prefix))
			{
				yield return new()
				{
					Label      = cls.Name,
					Kind       = CompletionItemKind.Class,
					Detail     = cls.IsInterface ? "interface" : "class",
					InsertText = cls.Name,
					Type       = LuaType.Named(cls.Name),
				};
			}
		}

		foreach (var alias in _aliases.Values)
		{
			if (Matches(alias.Name, prefix))
			{
				yield return new()
				{
					Label      = alias.Name,
					Kind       = CompletionItemKind.Alias,
					Detail     = alias.Type.DisplayName,
					InsertText = alias.Name,
					Type       = alias.Type,
				};
			}
		}

		foreach (var en in _enums.Values)
		{
			if (Matches(en.Name, prefix))
			{
				yield return new()
				{
					Label      = en.Name,
					Kind       = CompletionItemKind.Enum,
					Detail     = "enum",
					InsertText = en.Name,
					Type       = LuaType.Named(en.Name),
				};
			}
		}
	}

	private void MergeClass(ClassSymbol incoming, string qualified, bool meta = false, bool metaOverride = true)
	{
		if (!_classes.TryGetValue(qualified, out var existing))
		{
			// Merge into an index-owned shell, never into a file's declaration lists.
			existing = new()
			{
				Name        = qualified, Range               = incoming.Range,
				IsInterface = incoming.IsInterface, FilePath = incoming.FilePath, Description = incoming.Description,
			};
			_classes[qualified] = existing;
		}

		foreach (var index in incoming.Indexers)

		{
			if (!existing.Indexers.Contains(index))
			{
				existing.Indexers.Add(index);
			}
		}

		existing.Constructor ??= incoming.Constructor;
		existing.ConstParameters.UnionWith(incoming.ConstParameters);
		foreach (var op in incoming.Operators)

		{
			if (!existing.Operators.Contains(op))
			{
				existing.Operators.Add(op);
			}
		}

		foreach (var parent in incoming.BaseTypes)

		{
			if (!existing.BaseTypes.Contains(parent))
			{
				existing.BaseTypes.Add(parent);
			}
		}

		foreach (var b in incoming.Bases)
		{
			if (!existing.Bases.Contains(b))
			{
				existing.Bases.Add(b);
			}
		}

		foreach (var (name, value) in incoming.GenericDefaults)
		{
			existing.GenericDefaults.TryAdd(name, value);
		}

		foreach (var (name, value) in incoming.GenericBounds)
		{
			existing.GenericBounds.TryAdd(name, value);
		}

		foreach (var g in incoming.Generics)
		{
			if (!existing.Generics.Contains(g))
			{
				existing.Generics.Add(g);
			}
		}

		foreach (var field in ClassMembers.DeclaredFields(incoming))
		{
			var old = existing.Fields.FindIndex(f => f.Name == field.Name);
			if (old >= 0)
			{
				if (_metaFields.TryGetValue((qualified, field.Name), out var prior) && prior != meta)
				{
					if (metaOverride && prior)
					{
						continue;
					}

					if (!metaOverride)
					{
						existing.Fields[old] = new()
						{
							Name       = field.Name, Range                                                  = field.Range,
							Type       = LuaType.UnionOf(existing.Fields[old].Type, field.Type), Definition = field.Definition,
							Visibility = field.Visibility, DeclaringClass                                   = field.DeclaringClass, Optional = field.Optional,
						};
						continue;
					}
				}

				existing.Fields[old] = field;
			}
			else
			{
				existing.Fields.Add(field);
			}

			_metaFields[(qualified, field.Name)] = meta;
		}

		existing.Description ??= incoming.Description;
		existing.FilePath    ??= incoming.FilePath;
	}

	private void MergeEnum(EnumSymbol incoming, string qualified)
	{
		if (!_enums.TryGetValue(qualified, out var existing))
		{
			existing          = new() { Name = qualified, Range = incoming.Range, FilePath = incoming.FilePath, };
			_enums[qualified] = existing;
		}

		existing.BaseType ??= incoming.BaseType;
		existing.Constants.UnionWith(incoming.Constants);
		foreach (var (value, name) in incoming.ConstantNames)
		{
			existing.ConstantNames.TryAdd(value, name);
		}

		foreach (var (name, member) in incoming.TableMembers)
		{
			existing.TableMembers.TryAdd(name, member);
		}

		existing.HasDynamicValues |= incoming.HasDynamicValues;
		foreach (var field in incoming.Fields)
		{
			if (existing.Fields.All(f => f.Name != field.Name))
			{
				existing.Fields.Add(field);
			}
		}
	}

	private static bool Matches(string name, string prefix)
	{
		return prefix.Length == 0 || name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
			|| name.Contains(prefix, StringComparison.OrdinalIgnoreCase);
	}
}
