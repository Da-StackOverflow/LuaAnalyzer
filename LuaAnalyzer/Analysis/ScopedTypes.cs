using System.Text.Json;
using System.Text.Json.Serialization;

namespace LuaAnalyzer.Analysis;

[JsonConverter(typeof(Converter))]
public readonly record struct TypeDeclarationId(string Name, int? WorkspaceId = null, int? FileId = null)
{
	public override string ToString()
	{
		return FileId is int f ? $"{f}|{Name}" : WorkspaceId is int w ? $"ws:{w}|{Name}" : Name;
	}

	public sealed class Converter : JsonConverter<TypeDeclarationId>
	{
		public override TypeDeclarationId Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
		{
			var text  = reader.GetString() ?? throw new JsonException();
			var split = text.IndexOf('|');
			if (split < 0)
			{
				return new(text);
			}

			var ws = text.StartsWith("ws:", StringComparison.Ordinal);
			if (!int.TryParse(text.AsSpan(ws ? 3 : 0, split - (ws ? 3 : 0)), out var id) || id < 0 || split == text.Length - 1)
			{
				throw new JsonException();
			}

			return ws ? new(text[(split + 1)..], id) : new(text[(split + 1)..], FileId: id);
		}

		public override void Write(Utf8JsonWriter writer, TypeDeclarationId value, JsonSerializerOptions options)
		{
			writer.WriteStringValue(value.ToString());
		}
	}
}

public sealed partial class GlobalSymbolTable
{
	private readonly Dictionary<int, GlobalSymbolTable>            _fileTypes      = [];
	private readonly Dictionary<int, GlobalSymbolTable>            _workspaceTypes = [];
	private readonly Dictionary<string, (int File, int Workspace)> _contexts       = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, int>                       _workspaceIds   = new(StringComparer.OrdinalIgnoreCase);
	private          GlobalSymbolTable                             _localTypes, _internalTypes;
	private          int?                                          _scopeFile,  _scopeWorkspace;

	internal void RegisterContext(LuaFile file, string library)
	{
		var id = 0;
		if (library != null && !_workspaceIds.TryGetValue(library, out id))
		{
			_workspaceIds[library] = id = _workspaceIds.Count + 1;
		}

		_contexts[file.Path] = (file.FileId, id);
	}

	private GlobalSymbolTable Owner(SemanticModel model, string path, string name)
	{
		if (path == null || !_contexts.TryGetValue(path, out var context))
		{
			return this;
		}

		var access = model.Builder.TypeAccess(name);
		if (access == null)
		{
			return this;
		}

		var tables = access == "file" ? _fileTypes : _workspaceTypes;
		var key    = access == "file" ? context.File : context.Workspace;
		if (!tables.TryGetValue(key, out var table))
		{
			tables[key] = table = new();
		}

		return table;
	}

	public GlobalSymbolTable ScopeFor(LuaFile file)
	{
		return ForFile(file.Model.SyntaxTree.Root, file.Path);
	}

	private IEnumerable<(GlobalSymbolTable Table, int? Workspace, int? File)> Layers()
	{
		if (_localTypes != null)
		{
			yield return (_localTypes, null, _scopeFile);
		}

		if (_internalTypes != null)
		{
			yield return (_internalTypes, _scopeWorkspace, null);
		}

		yield return (this, null, null);
	}

	public IReadOnlyDictionary<string, TypeDeclarationId?> VisibleTypes(string prefix = "")
	{
		var result = new Dictionary<string, TypeDeclarationId?>(StringComparer.Ordinal);
		foreach (var space in _imports.Append(""))
		{
			var start = (space.Length == 0 ? "" : space + ".") + (prefix.Length == 0 ? "" : prefix.TrimEnd('.') + ".");
			foreach (var (table, ws, file) in Layers())

			{
				foreach (var name in table._classes.Keys.Concat(table._aliases.Keys).Concat(table._enums.Keys))
				{
					if (!name.StartsWith(start, StringComparison.Ordinal))
					{
						continue;
					}

					var rest = name[start.Length..];
					var end  = rest.IndexOf('.');
					if (end < 0)
					{
						result.TryAdd(rest, new TypeDeclarationId(name, ws, file));
					}
					else
					{
						result.TryAdd(rest[..end], null);
					}
				}
			}
		}

		return result;
	}

	private T Scoped<T>(string name, Func<GlobalSymbolTable, Dictionary<string, T>> select) where T : class
	{
		if (name == null)
		{
			return null;
		}

		T Exact(string key)
		{
			return (_localTypes == null ? null : select(_localTypes).GetValueOrDefault(key)) ??
				(_internalTypes == null ? null : select(_internalTypes).GetValueOrDefault(key)) ?? select(this).GetValueOrDefault(key);
		}

		foreach (var ns in _imports)
		{
			if (Exact(ns + "." + name) is { } t)
			{
				return t;
			}
		}

		return Exact(name);
	}
}
