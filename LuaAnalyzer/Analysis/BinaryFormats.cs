using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private FunctionType BinaryFormatSignature(FunctionType fn, SyntaxNode call, bool report)
    {
        var pack = ReferenceEquals(fn, StdLib.FindMember("string", "pack"));
        var size = ReferenceEquals(fn, StdLib.FindMember("string", "packsize"));
        if (!pack && !size && !ReferenceEquals(fn, StdLib.FindMember("string", "unpack"))) return null;
        if (call.FirstChild(LuaSyntaxKind.CallArgList) is not { } list ||
            Operands(list).FirstOrDefault() is not { } site || LiteralKey(site) is not string format) return null;
        if (!ParseBinaryFormat(format, size, out var values))
        {
            if (report) ReportIssue("param-type-mismatch", site.Range, "Invalid binary format for this string operation.");
            return fn;
        }
        if (size) return fn;
        if (!pack) return new FunctionType(fn.Params, [..values, LuaType.Integer]);
        // Lua ignores surplus values, but requires every format operand.
        return new FunctionType([fn.Params[0], ..values.Select((v, i) => new FunctionParam($"v{i + 1}", v, false, false)), fn.Params[^1]], fn.Returns);
    }

    private static bool ParseBinaryFormat(string format, bool fixedSize, out List<LuaType> values)
    {
        values = [];
        for (int p = 0; p < format.Length;)
        {
            char op = format[p++];
            if (op is ' ' or '<' or '>' or '=' or 'x') continue;
            bool alignment = op == 'X';
            if (alignment)
            {
                if (p == format.Length) return false;
                op = format[p++];
                if (op == 'x') continue;
                if (op is 'c' or 'z' or '!') return false;
            }
            if (op is '!' or 'i' or 'I' or 'c' or 's')
            {
                int start = p, width = 0;
                while (p < format.Length && char.IsAsciiDigit(format[p]))
                {
                    int digit = format[p++] - '0';
                    if (width > (int.MaxValue - digit) / 10) return false;
                    width = width * 10 + digit;
                }
                if (op == 'c' && start == p) return false;
                if (op != 'c' && start != p && (width < 1 || width > 16)) return false;
                if (op == '!') continue;
            }
            LuaType type = op switch
            {
                'b' or 'B' or 'h' or 'H' or 'l' or 'L' or 'j' or 'J' or 'T' or 'i' or 'I' => LuaType.Integer,
                'n' or 'f' or 'd' => LuaType.Number,
                'c' or 's' or 'z' => LuaType.String,
                _ => null
            };
            if (type == null) return false;
            if (alignment) continue;
            if (fixedSize && op is 's' or 'z') return false;
            values.Add(type);
        }
        return true;
    }
}
