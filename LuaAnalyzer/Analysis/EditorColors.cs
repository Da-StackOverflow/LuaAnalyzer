namespace LuaAnalyzer.Analysis;

// Fixed foreground colors shared by Lua and Protobuf. Keys are semantic token names.
public static class EditorColors
{
	public static IReadOnlyDictionary<string, string> Palette { get; } = new Dictionary<string, string>
	{
		["namespace"] = "#4DC9B0",
		["class"] = "#4DC9B0",
		["enum"] = "#9DC520",
		["enumMember"] = "#FD7F3F",
		["interface"] = "#85C490",
		["type"] = "#4DC9B0",
		["parameter"] = "#7FFDFD",
		["variable"] = "#FFFFFF",
		["property"] = "#C2FDC2",
		["function"] = "#46FF00",
		["method"] = "#46FF00",
		["keyword"] = "#2EAAFC",
		["comment"] = "#BEBEBE",
		["string"] = "#DFDF00",
		["number"] = "#7FFD7F",
		["operator"] = "#FF0000",
		["macro"] = "#E37AFF",
	}.AsReadOnly();
}
