namespace LuaAnalyzer.Analysis;

// Fixed foreground colors shared by Lua and Protobuf. Keys are semantic token names.
public static class EditorColors
{
	public static IReadOnlyDictionary<string, string> Palette { get; } = new Dictionary<string, string>
	{
		["namespace"] = "#82AAFF",
		["class"] = "#4EC9B0",
		["enum"] = "#C3A6FF",
		["enumMember"] = "#FFCB6B",
		["interface"] = "#7FDBCA",
		["type"] = "#56B6C2",
		["parameter"] = "#F7AB77",
		["variable"] = "#D4D4D4",
		["property"] = "#9CDCFE",
		["function"] = "#DCDCAA",
		["method"] = "#DCDCAA",
		["keyword"] = "#C586C0",
		["comment"] = "#78A96D",
		["string"] = "#CE9178",
		["number"] = "#B5CEA8",
		["operator"] = "#D4D4D4",
		["macro"] = "#D7BA7D",
	}.AsReadOnly();
}
