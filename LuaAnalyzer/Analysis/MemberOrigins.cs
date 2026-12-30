using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;

namespace LuaAnalyzer.Analysis;

public static class MemberOrigins
{
	public static Location FindMethodOrigin(this Workspace workspace, string path)
	{
		Location found = null;
		foreach (var file in workspace.Files)

		{
			foreach (var node in file.Model.SyntaxTree.Root.Descendants().Where(n => n.SyntaxKind == FuncStat))

			{
				if (node.FirstChild(IndexExpr)?.GetText().Trim() == path && node.FirstChild(ClosureExpr) is { } signature)
				{
					if (found != null)
					{
						return null;
					}

					found = new() { Name = path, FilePath = file.Path, Range = signature.Range, };
				}
			}
		}

		return found;
	}

	public static Location FindFieldOrigin(this Workspace workspace, LuaFile caller, int fileId, int offset)
	{
		if (workspace.FileById(caller.FileId) != caller || workspace.FileById(fileId) is not { } owner)
		{
			return null;
		}

		var field = owner.Model.SyntaxTree.Root.Descendants().LastOrDefault(n => n.SyntaxKind == TableFieldAssign && n.Start <= offset && offset < n.Range.End);
		if (field?.Parent?.Parent is not { SyntaxKind: LocalStat, } declaration || declaration.FirstChild(LocalName) is not { } local || SemanticBuilder.KeyToken(field) is not { } key)
		{
			return null;
		}

		var symbol = owner.Model.RootScope.InnermostAt(local.Start).Lookup(local.NameText());
		if (symbol?.Type is not NamedType type)
		{
			return null;
		}

		var cls    = workspace.Symbols.ScopeFor(owner).FindClass(type.Name);
		var member = cls?.Fields.FirstOrDefault(f => f.Name == SemanticModel.UnquoteLuaString(key.Text));
		return member == null ? null : new Location { Name = member.Name, FilePath = cls.FilePath, Range = member.Range, };
	}
}
