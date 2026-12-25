using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private FunctionType PatternSignature(FunctionType fn, SyntaxNode call)
    {
        bool find = ReferenceEquals(fn, StdLib.FindMember("string", "find"));
        bool iterator = ReferenceEquals(fn, StdLib.FindMember("string", "gmatch", _emmyrc.RuntimeVersion));
        if (!find && !iterator && !ReferenceEquals(fn, StdLib.FindMember("string", "match"))) return null;
        if (call.FirstChild(LuaSyntaxKind.CallArgList) is not { } list) return null;
        var args = Operands(list).ToArray();
        int index = Operands(call).FirstOrDefault()?.FirstToken(LuaTokenKind.TkColon) != null ? 0 : 1;
        if (args.Length <= index) return null;
        var captures = new List<LuaType>();
        if (find && args.Length > index + 2)
        {
            var plain = LiteralKey(args[index + 2]);
            if (plain is true) return new FunctionType(fn.Params, fn.Returns.Take(2).ToArray());
            if (plain is not false) return null;
        }
        if (LiteralKey(args[index]) is not string pattern || !CaptureTypes(pattern, captures)) return null;
        if (find) return new FunctionType(fn.Params, [fn.Returns[0], fn.Returns[1], ..captures]);
        if (captures.Count == 0) captures.Add(new NullableType(LuaType.String));
        return iterator ? new FunctionType(fn.Params, [new FunctionType([], captures)]) : new FunctionType(fn.Params, captures);
    }

    private static bool CaptureTypes(string pattern, List<LuaType> results)
    {
        int depth = 0;
        for (int p = 0; p < pattern.Length; p++)
        {
            switch (pattern[p])
            {
                case '%':
                    if (++p >= pattern.Length) return false;
                    if (pattern[p] == 'b' && (p += 2) >= pattern.Length) return false;
                    break;
                case '[':
                    if (++p < pattern.Length && pattern[p] == '^') p++;
                    do
                    {
                        if (p >= pattern.Length) return false;
                        if (pattern[p] == '%') p++;
                        p++;
                    } while (p < pattern.Length && pattern[p] != ']');
                    if (p >= pattern.Length) return false;
                    break;
                case '(':
                    if (results.Count >= 32) return false;
                    depth++;
                    results.Add(new NullableType(p + 1 < pattern.Length && pattern[p + 1] == ')' ? LuaType.Integer : LuaType.String));
                    break;
                case ')':
                    if (--depth < 0) return false;
                    break;
            }
        }
        return depth == 0;
    }
}
