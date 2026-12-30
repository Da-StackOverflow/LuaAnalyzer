using System.Globalization;
using System.Text;

namespace LuaAnalyzer.Parser;

public static class LuaTokenValues
{
	public static string String(string text)
	{
		if (string.IsNullOrEmpty(text) || text.Length < 2)
		{
			return text;
		}

		if (text[0] == '[')
		{
			var n = 1;
			while (n < text.Length && text[n] == '=')
			{
				n++;
			}

			if (text.Length < 2 * (n + 1) || text[n] != '[' || text[^(n + 1)] != ']' || text[^1] != ']' || !text.AsSpan(1, n - 1).SequenceEqual(text.AsSpan(text.Length - n, n - 1)))
			{
				return text;
			}

			var value = text[(n + 1)..^(n + 1)];
			return value.StartsWith("\r\n") || value.StartsWith("\n\r") ? value[2..] : value.StartsWith('\n') || value.StartsWith('\r') ? value[1..] : value;
		}

		if (text[0] is not ('\'' or '"') || text[^1] != text[0])
		{
			return text;
		}

		var s = text[1..^1];
		if (!s.Contains('\\'))
		{
			return s;
		}

		var result = new StringBuilder();
		for (var i = 0; i < s.Length; i++)
		{
			if (s[i] != '\\' || i + 1 >= s.Length)
			{
				result.Append(s[i]);
				continue;
			}

			var c = s[++i];
			if (c == 'z')
			{
				while (i + 1 < s.Length && char.IsWhiteSpace(s[i + 1]))
				{
					i++;
				}

				continue;
			}

			if (c is '\r' or '\n')
			{
				if (i + 1 < s.Length && s[i + 1] != c && s[i + 1] is '\r' or '\n')
				{
					i++;
				}

				result.Append('\n');
				continue;
			}

			if (c == 'x' && i + 2 < s.Length && byte.TryParse(s.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
			{
				result.Append((char)hex);
				i += 2;
				continue;
			}

			if (c == 'u' && i + 1 < s.Length && s[i + 1] == '{' && s.IndexOf('}', i + 2) is var end && end > i + 2 && int.TryParse(s.AsSpan(i + 2, end - i - 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var scalar) && Rune.IsValid(scalar))
			{
				result.Append(char.ConvertFromUtf32(scalar));
				i = end;
				continue;
			}

			if (char.IsAsciiDigit(c))
			{
				var j = i;
				while (j + 1 < s.Length && j - i < 2 && char.IsAsciiDigit(s[j + 1]))
				{
					j++;
				}

				if (byte.TryParse(s.AsSpan(i, j - i + 1), out var b))
				{
					result.Append((char)b);
					i = j;
					continue;
				}
			}

			result.Append(c switch { 'a' => '\a', 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', 'v' => '\v', '\\' or '\'' or '"' => c, _ => "\\" + c, });
		}

		return result.ToString();
	}

	public static long Integer(string text)
	{
		return IntegerValue(text) is long value ? value : throw new OverflowException();
	}

	// Signed values take precedence even for LuaJIT unsigned suffixes.
	public static object IntegerValue(string text)
	{
		var raw      = text.Replace("_", "");
		var s        = raw.TrimEnd('u', 'U', 'l', 'L');
		var unsigned = raw.AsSpan(s.Length).IndexOfAny('u', 'U') >= 0;
		var radix    = s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? 16 : s.StartsWith("0b", StringComparison.OrdinalIgnoreCase) ? 2 : 10;
		if (radix == 10)
		{
			if (long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var signed))
			{
				return signed;
			}

			if (unsigned)
			{
				return ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var u) ? (object)u : null;
			}

			return double.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var d) ? (object)d : null;
		}

		if (s.Length == 2)
		{
			return null;
		}

		ulong  value    = 0;
		double wide     = 0;
		var    overflow = false;
		foreach (var c in s.AsSpan(2))
		{
			if (!char.IsAsciiHexDigit(c))
			{
				return null;
			}

			var digit = (uint)(c <= '9' ? c - '0' : char.ToLowerInvariant(c) - 'a' + 10);
			if (digit >= radix)
			{
				return null;
			}

			wide     =  wide * radix + digit;
			overflow |= value > (ulong.MaxValue - digit) / (uint)radix;
			if (!overflow)
			{
				value = value * (uint)radix + digit;
			}
		}

		if (overflow)
		{
			return unsigned ? null : (object)wide;
		}

		if (unsigned && value > long.MaxValue)
		{
			return value;
		}

		return unchecked((long)value);
	}

	public static double Float(string text)
	{
		var s = text.Replace("_", "");
		if (!s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			return double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);
		}

		var p        = s.IndexOfAny(['p', 'P',]);
		var exponent = p < 0 ? 0 : int.Parse(s[(p + 1)..], CultureInfo.InvariantCulture);
		var digits   = s[2..(p < 0 ? s.Length : p)];
		var point    = digits.IndexOf('.');
		if (point >= 0)
		{
			exponent -= 4 * (digits.Length - point - 1);
			digits   =  digits.Remove(point, 1);
		}

		if (digits.Length == 0)
		{
			throw new FormatException();
		}

		double mantissa = 0;
		foreach (var c in digits)
		{
			if (!char.IsAsciiHexDigit(c))
			{
				throw new FormatException();
			}

			mantissa = mantissa * 16 + (c <= '9' ? c - '0' : char.ToLowerInvariant(c) - 'a' + 10);
		}

		return Math.ScaleB(mantissa, exponent);
	}

	public static string AccessPath(this SyntaxNode expr)
	{
		if (expr == null)
		{
			return null;
		}

		if (expr.SyntaxKind == LuaSyntaxKind.NameExpr)
		{
			return expr.NameText();
		}

		if (expr.SyntaxKind is LuaSyntaxKind.CallExpr or LuaSyntaxKind.RequireCallExpr or LuaSyntaxKind.ParenExpr)
		{
			return expr.ChildNodes().FirstOrDefault().AccessPath();
		}

		if (expr.SyntaxKind != LuaSyntaxKind.IndexExpr)
		{
			return null;
		}

		var owner = expr.ChildNodes().FirstOrDefault().AccessPath();
		if (owner == null)
		{
			return null;
		}

		if (expr.FirstToken(LuaTokenKind.TkLeftBracket) == null)
		{
			return expr.FirstToken(LuaTokenKind.TkName) is { } name ? owner + "." + name.Text : null;
		}

		var key = expr.ChildNodes().Skip(1).FirstOrDefault();
		if (key == null)
		{
			return null;
		}

		var index = key.GetText();
		return owner + "." + (key.SyntaxKind == LuaSyntaxKind.LiteralExpr ? String(index) : "[" + index + "]");
	}
}
