using System.Globalization;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private readonly Dictionary<string,int> _requiredTypeArgs = [];

    private void CheckAnalysisErrors()
    {
        foreach (var error in _tree.Errors)
        {
            var code = error.Kind == LuaParseErrorKind.DocError ? "doc-syntax-error" : "syntax-error";
            if (_emmyrc.IsDiagnosticEnabled(code)) _diagnostics.Add(new() { Code = code, Range = error.Range, Message = error.Message });
        }
        foreach (var node in _tree.Root.DescendantsAndSelf())
        {
            if (node.SyntaxKind is DocTagClass or DocTagInterface or DocTagAlias && node.NameText() is { } name)
            {
                var parameters = node.FirstChild(DocGenericDeclareList)?.ChildrenOfKind(DocGenericParameter).ToArray() ?? [];
                _requiredTypeArgs[name] = Array.FindLastIndex(parameters, p => p.FirstToken(TkDocMatch) == null && p.FirstToken(TkDots) == null) + 1;
            }
            if (!_emmyrc.IsDiagnosticEnabled("syntax-error")) continue;
            foreach (var token in node.ChildTokens())
            {
                if (token.TokenKind == TkDots && node.SyntaxKind == LiteralExpr)
                {
                    var fn = node.Parent;
                    while (fn != null && fn.SyntaxKind != ClosureExpr) fn = fn.Parent;
                    if (fn?.FirstChild(ParamList) is { } list && list.FirstDescendantToken(TkDots) == null)
                        ReportIssue("syntax-error", token.Range, "Cannot use `...` outside a vararg function.");
                }
                if (token.TokenKind == TkString && EscapeError(token.Text) is { } message)
                    ReportIssue("syntax-error", token.Range, message);
                if (token.TokenKind is TkInt or TkFloat && !ValidNumber(token.Text, token.TokenKind == TkInt))
                    ReportIssue("syntax-error", token.Range, $"Invalid numeric literal '{token.Text}'.");
            }
        }
        if (!_emmyrc.IsDiagnosticEnabled("missing-type-argument")) return;
        foreach (var comment in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == Comment))
        {
            var scope = comment.Descendants().Where(n => n.SyntaxKind == DocGenericParameter).Select(n => n.NameText()).ToHashSet();
            foreach (var reference in comment.Descendants().Where(n => n.SyntaxKind == TypeName))
            {
                if (reference.FirstToken(TkName) is not { } token || scope.Contains(token.Text)) continue;
                if (!_requiredTypeArgs.TryGetValue(token.Text, out var required) && _workspace != null)
                    foreach (var file in _workspace.Files)
                        if (file.Model.SyntaxTree != _tree && file.Model.Builder._requiredTypeArgs.TryGetValue(token.Text, out required)) break;
                if (required == 0) continue;
                var parent = reference.Parent;
                int supplied = parent?.SyntaxKind == TypeGeneric && parent.FirstChild(TypeName)?.Start == reference.Start
                    ? parent.FirstChild(DocTypeList)?.ChildNodes().Count() ?? parent.ChildNodes().Count() - 1 : 0;
                if (supplied < required) ReportIssue("missing-type-argument", token.Range,
                    $"Type `{token.Text}` requires at least {required} type argument(s), found {supplied}.");
            }
        }
    }

    private static bool ValidNumber(string raw, bool integer)
    {
        var text = raw.Replace("_", "");
        if (integer) return LuaTokenValues.IntegerValue(text) != null;
        if (text.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) return text.Length > 2 && text.Skip(2).All(c => c is '0' or '1');
        if (!text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
        var split = text.IndexOfAny(['p','P']);
        if (split >= 0 && !int.TryParse(text.AsSpan(split + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) return false;
        var digits = text[2..(split < 0 ? text.Length : split)];
        return digits.Any(char.IsAsciiHexDigit) && digits.Count(c => c == '.') <= 1 && digits.All(c => c == '.' || char.IsAsciiHexDigit(c));
    }

    private static string EscapeError(string text)
    {
        for (int i = 1; i + 1 < text.Length; i++)
        {
            if (text[i] != '\\') continue;
            var escape = text[++i];
            if (escape == 'x')
            {
                if (i + 2 >= text.Length || !char.IsAsciiHexDigit(text[i+1]) || !char.IsAsciiHexDigit(text[i+2])) return "Invalid hex escape sequence.";
                i += 2;
            }
            else if (escape == 'u' && i + 1 < text.Length && text[i+1] == '{')
            {
                int end = text.IndexOf('}', i + 2);
                if (end < 0 || !uint.TryParse(text.AsSpan(i + 2, end - i - 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var scalar)
                    || scalar > 0x10ffff || scalar is >= 0xd800 and <= 0xdfff) return "Invalid unicode escape sequence.";
                i = end;
            }
        }
        return null;
    }
}
