using System.Collections.Concurrent;
using YamlDotNet.Serialization;

namespace LuaAnalyzer.Analysis;

public static class ToolLocales
{
	private static readonly ConcurrentDictionary<string, Dictionary<string, string>> Tables = new();
	private static readonly Lazy<Dictionary<string, Dictionary<string, string>>>     Misc   = new(() => new DeserializerBuilder().Build().Deserialize<Dictionary<string, Dictionary<string, string>>>(string.Join('\n', UpstreamData.Read("locales/misc.yaml").Split('\n').Where(l => !l.StartsWith("_version:")))));

	private static string Language(string locale)
	{
		return locale?.ToLowerInvariant().Replace('_', '-') switch { "zh-hk" or "zh-hant" or "zh-tw" => "zh_HK", "zh" or "zh-cn" or "zh-hans" => "zh_CN", _ => "en", };
	}

	public static string Lookup(string group, string key, string locale)
	{
		var lang = Language(locale);
		if (group == "misc")
		{
			return Misc.Value.TryGetValue(key, out var row) ? row.GetValueOrDefault(lang) ?? row.GetValueOrDefault("en") ?? key : key;
		}

		if (group == "action" && lang == "en")
		{
			return key;
		}

		if (group is not ("action" or "tags" or "keywords"))
		{
			throw new ArgumentException(nameof(group));
		}

		if (group == "action")
		{
			lang = "zh_CN";
		}

		var map = Tables.GetOrAdd(group + "/" + lang, path => new DeserializerBuilder().Build().Deserialize<Dictionary<string, string>>(UpstreamData.Read("locales/" + path + ".yaml")));
		return map.GetValueOrDefault(group == "action" ? key : group + "." + key)?.TrimEnd() ?? (group == "action" ? key : lang == "en" ? null : Lookup(group, key, "en"));
	}

	public static string Action(string key, string name, string locale)
	{
		return Lookup("action", key, locale).Replace("%{name}", name);
	}
}
