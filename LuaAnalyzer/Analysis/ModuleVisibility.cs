namespace LuaAnalyzer.Analysis;

public enum ModuleVisibility { Default, Public, Internal, Hide }

public static class ModuleVisibilityRules
{
    public static ModuleVisibility Merge(this ModuleVisibility current, ModuleVisibility next) =>
        (current, next) switch
        {
            (ModuleVisibility.Hide, _) or (_, ModuleVisibility.Hide) => ModuleVisibility.Hide,
            (_, ModuleVisibility.Default) => current,
            _ => next
        };

    public static bool Allows(this ModuleVisibility visibility, bool sameWorkspace) =>
        visibility is ModuleVisibility.Default or ModuleVisibility.Public ||
        visibility == ModuleVisibility.Internal && sameWorkspace;
}

public sealed record ModuleNode(string Name, LuaFile File, IReadOnlySet<string> Children);
