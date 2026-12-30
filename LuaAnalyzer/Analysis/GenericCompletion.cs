namespace LuaAnalyzer.Analysis;

public sealed record GenericCompletion(int MissingRequiredCount, IReadOnlyList<LuaType> CompletedArguments);

public sealed partial class GlobalSymbolTable
{
	public GenericCompletion CompleteGenericArguments(string name, params LuaType[] supplied)
	{
		var cls        = FindClass(name);
		var alias      = FindAlias(name);
		var parameters = cls?.Generics ?? alias?.Generics;
		var defaults   = cls?.GenericDefaults ?? alias?.GenericDefaults;
		if (parameters == null || supplied.Length > parameters.Count)
		{
			return new(0, null);
		}

		var missing = parameters.Skip(supplied.Length).Count(p => !defaults.ContainsKey(p));
		if (missing > 0)
		{
			return new(missing, null);
		}

		var map = parameters.Zip(supplied).ToDictionary(p => p.First, p => p.Second);
		ClassMembers.FillGenericDefaults(parameters, defaults, map);
		return new(0, parameters.Select(p => map.GetValueOrDefault(p, LuaType.Unknown)).ToArray());
	}
}
