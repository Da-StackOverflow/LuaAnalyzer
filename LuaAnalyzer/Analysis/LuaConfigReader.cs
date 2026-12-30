using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaTokenKind;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LuaAnalyzer.Analysis;

// Only literal tables are accepted. Never run project code while opening a workspace.
internal static class LuaConfigReader
{
	internal static JsonObject Parse(string source)
	{
		var errors = new List<LuaParseError>();
		var tokens = new LuaLexer(source, new ParserConfig(LuaLanguageLevel.Lua55).LexerConfig, errors).Tokenize()
																									   .Where(t => t.Kind is not (TkWhitespace or TkEndOfLine or TkShortComment or TkLongComment or TkEof)).ToArray();
		var pos = 0;

		JsonException Invalid()
		{
			return new("Expected a literal Lua configuration table at token " + pos);
		}

		string At(int delta = 0)
		{
			return pos + delta >= tokens.Length ? null : source.Substring(tokens[pos + delta].Range.Start, tokens[pos + delta].Range.Length);
		}

		bool Eat(string value)
		{
			if (At() != value)
			{
				return false;
			}

			pos++;
			return true;
		}

		void Require(string value)
		{
			if (!Eat(value))
			{
				throw Invalid();
			}
		}

		string Quoted()
		{
			if (pos >= tokens.Length || tokens[pos].Kind is not (TkString or TkLongString))
			{
				throw Invalid();
			}

			var text = At();
			pos++;
			return SemanticModel.UnquoteLuaString(text);
		}

		JsonNode Value(int depth, string field = null)
		{
			if (depth > 48 || pos >= tokens.Length)
			{
				throw Invalid();
			}

			if (Eat("{"))
			{
				var obj   = new JsonObject();
				var array = new JsonArray();
				while (!Eat("}"))
				{
					string key = null;
					if (Eat("["))
					{
						key = Quoted();
						Require("]");
						Require("=");
					}
					else if (At(1) == "=" && tokens[pos].Kind == TkName)
					{
						key =  At();
						pos += 2;
					}

					if (key == null)
					{
						array.Add(Value(depth + 1));
					}
					else
					{
						obj[key] = Value(depth + 1, key);
					}

					if (array.Count > 0 && obj.Count > 0)
					{
						throw Invalid();
					}

					if (!Eat(",") && !Eat(";"))
					{
						Require("}");
						break;
					}
				}

				if (array.Count > 0 || (obj.Count == 0 && field is "disable" or "enable" or "globals" or "ignoreDir" or "ignoreGlobs" or "library" or "workspaceRoots" or "extensions" or "requirePattern"))
				{
					return array;
				}

				return obj;
			}

			if (Eat("true"))
			{
				return true;
			}

			if (Eat("false"))
			{
				return false;
			}

			if (Eat("nil"))
			{
				return null;
			}

			if (tokens[pos].Kind is TkString or TkLongString)
			{
				return Quoted();
			}

			var negative = Eat("-");
			if (pos >= tokens.Length || tokens[pos].Kind != TkInt)
			{
				throw Invalid();
			}

			var number = At();
			pos++;
			return JsonNode.Parse((negative ? "-" : "") + number);
		}

		if (errors.Count != 0)
		{
			throw Invalid();
		}

		Require("return");
		var result = Value(0) as JsonObject ?? throw Invalid();
		Eat(";");
		if (pos != tokens.Length)
		{
			throw Invalid();
		}

		return result;
	}
}
