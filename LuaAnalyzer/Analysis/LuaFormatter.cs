using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public static partial class LuaFormatter
{
    public readonly record struct Change(SourceRange Range, string Text);
    public enum Expansion { Auto, Always, Never }
    public sealed record SpacingOptions(bool Call=false,bool Function=false,bool Lambda=false,
        bool Parens=false,bool Brackets=false,bool Braces=false,bool Assign=true,bool Math=true,bool Concat=true);
    public sealed record Layout(int MaxBlankLines = 1, bool PreferBinaryChainOperandPerLine = false,
        Expansion TableExpand = Expansion.Auto, Expansion CallArgsExpand = Expansion.Auto, Expansion FuncParamsExpand = Expansion.Auto)
    {
        public string Newline { get; init; }
        public bool? FinalNewline { get; init; }
        public string QuoteStyle { get; init; } = "preserve";
        public int CommentSpaces { get; init; } = 1;
        public SpacingOptions Spacing { get; init; } = new();
    }
    public static IReadOnlyList<Change> Edits(string source, ParserConfig config = null, int width = 4, bool spaces = true, SourceRange? selection = null, int maxLineWidth = 120, Layout layout = null)
    {
        config ??= ParserConfig.Default;
        var unit = spaces ? new string(' ', Math.Clamp(width,1,32)) : "\t";
        var tokens = new LuaLexer(source,config.LexerConfig).Tokenize();
        var changes = new List<Change>();
        var root = LuaParser.Parse(source,config).Root;
        var protectedRanges = new List<(int Start,int End)>();
        var disabled = new Dictionary<int,int>();
        int level = 0;
        foreach (var comment in tokens)
        {
            if (comment.Kind is TkEnd or TkUntil or TkElse or TkElseIf)
            {
                if (level > 0 && disabled.Remove(level,out int first)) protectedRanges.Add((first,comment.Range.Start));
                level = Math.Max(0,level-1);
            }
            if (comment.Kind is TkThen or TkElse or TkDo or TkFunction or TkRepeat or TkLeftBrace) level++;
            if (comment.Kind == TkRightBrace && level > 0)
            {
                if (disabled.Remove(level,out int first)) protectedRanges.Add((first,comment.Range.Start));
                level--;
            }
            if (comment.Kind != TkShortComment || comment.Range.Length < 2) continue;
            var body = source.AsSpan(comment.Range.Start+2,comment.Range.Length-2).TrimStart();
            if (!body.StartsWith("fmt:")) continue;
            body = body[4..].TrimStart();
            int boundary = body.IndexOfAny(' ','\t');
            if (boundary >= 0) body = body[..boundary];
            if (body is not ("off" or "on")) continue;
            if (body.SequenceEqual("off")) disabled.TryAdd(level,comment.Range.Start);
            else if (disabled.Remove(level,out int begin)) protectedRanges.Add((begin,comment.Range.End));
        }
        foreach (var begin in disabled.Values) protectedRanges.Add((begin,source.Length));
        var unary = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.UnaryExpr)
            .SelectMany(n => n.ChildTokens()).Where(t => t.TokenKind is TkMinus or TkLen or TkBitXor).Select(t => t.Start).ToHashSet();
        var gaps = new List<LayoutGap>();
        var operators = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.BinaryExpr)
            .SelectMany(n => n.ChildTokens()).Where(t => LuaOperators.ToBinaryOperator(t.TokenKind) != BinaryOperator.OpNop).Select(t => t.Start).ToHashSet();
        layout ??= new Layout();
        var functionBodies = root.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.ParamList)
            .Select(n => n.FirstToken(TkRightParen)).Where(t => t != null).Select(t => t.Start).ToHashSet();
        var parameters=root.DescendantsAndSelf().Where(n=>n.SyntaxKind==LuaSyntaxKind.ParamList)
            .Select(n=>n.FirstToken(TkLeftParen)).Where(t=>t!=null).Select(t=>t.Start).ToHashSet();
        var spacing=layout.Spacing;
        var rewrites=new Dictionary<int,string>();
        int previousStart=-1, lastContent=0;
        bool Compact(LuaTokenKind k,int offset) => k switch
        {
            TkAssign => !spacing.Assign,
            TkConcat => !spacing.Concat,
            TkPlus or TkMinus or TkMul or TkDiv or TkIDiv or TkPow or TkMod => !spacing.Math && operators.Contains(offset),
            _=>false
        };
        int depth=0, end=0, blankLines=0;
        bool prefix=false;
        LuaTokenKind prev=LuaTokenKind.None;
        void Replace(int start,int stop,string value)
        {
            if (protectedRanges.Any(r => stop >= r.Start && (stop < r.End || stop == source.Length && r.End == stop))) return;
            if (selection is { } range && (start < range.Start || stop > range.End || start >= range.End)) return;
            if (!source.AsSpan(start,stop-start).SequenceEqual(value)) changes.Add(new(new SourceRange(start,stop-start),value));
        }
        foreach (var token in tokens)
        {
            var kind=token.Kind;
            if (kind is TkWhitespace or TkEof) continue;
            int start=token.Range.Start;
            if (kind is TkEndOfLine)
            {
                bool excess=prev==LuaTokenKind.None && ++blankLines > Math.Max(0,layout.MaxBlankLines);
                if (excess) Replace(end,token.Range.End,"");
                else
                {
                    Replace(end,start,"");
                    if (layout.Newline is "\n" or "\r\n") Replace(start,token.Range.End,layout.Newline);
                }
                end=token.Range.End;
                prev=LuaTokenKind.None;
                prefix=false;
                continue;
            }
            if (kind is TkEnd or TkUntil or TkElse or TkElseIf or TkRightBrace or TkRightParen or TkRightBracket) depth=Math.Max(0,depth-1);
            blankLines=0;
            var gap=source[end..start];
            var desired=prev==LuaTokenKind.None ? string.Concat(Enumerable.Repeat(unit,Math.Min(depth,256))) :
                kind is TkShortComment or TkLongComment ? " " :
                prev==TkMinus && kind==TkMinus ? " " :
                prefix || prev is TkLeftParen or TkLeftBrace or TkLeftBracket or TkDot or TkColon or TkSafeNavigation ||
                kind is TkComma or TkSemicolon or TkRightParen or TkRightBrace or TkRightBracket or TkDot or TkColon or TkSafeNavigation ? "" :
                kind is TkLeftParen or TkLeftBracket && prev is TkName or TkFunction or TkRightParen or TkRightBracket ? "" : " ";
            if (prev == LuaTokenKind.None && operators.Contains(start)) desired += unit;
            if (gap.All(c=>c is ' ' or '\t')) gaps.Add(new(end,token,depth,desired,prev == LuaTokenKind.None));
            if (kind is TkThen or TkDo or TkRepeat or TkElse or TkLeftBrace or TkLeftParen or TkLeftBracket || functionBodies.Contains(start)) depth++;
            prefix=unary.Contains(start);
            prev=kind;
            end=token.Range.End;
        }
        if (source.AsSpan(end).Trim().IsEmpty && !source.AsSpan(end).ContainsAny('\n','\r')) Replace(end,source.Length,"");
        WrapLines(source,root,gaps,operators,unit,width,maxLineWidth > 0 ? maxLineWidth : int.MaxValue,selection,protectedRanges,layout);
        foreach (var gap in gaps) Replace(gap.Begin,gap.Token.Range.Start,gap.Space);
        changes.Sort((a,b) => a.Range.Start.CompareTo(b.Range.Start));
        if (changes.Count==0) return changes;
        // Whitespace must not turn separate tokens into a comment, long string or another operator.
        var formatted=Apply(source,changes);
        static bool Significant(LuaTokenData t) => t.Kind is not (TkWhitespace or TkEndOfLine or TkEof);
        var before=tokens.Where(Significant).Select(t=>(t.Kind,source.Substring(t.Range.Start,t.Range.Length)));
        var after=new LuaLexer(formatted,config.LexerConfig).Tokenize().Where(Significant).Select(t=>(t.Kind,formatted.Substring(t.Range.Start,t.Range.Length)));
        return before.SequenceEqual(after) ? changes : [];
    }
    private static string Apply(string source,IReadOnlyList<Change> edits)
    {
        var output=new System.Text.StringBuilder();
        int offset=0;
        foreach(var edit in edits)
        {
            output.Append(source,offset,edit.Range.Start-offset).Append(edit.Text);
            offset=edit.Range.End;
        }
        return output.Append(source,offset,source.Length-offset).ToString();
    }
    public static string Format(string source, ParserConfig config=null,int width=4,bool spaces=true,SourceRange? selection=null,int maxLineWidth=120,Layout layout=null)
        => Apply(source,Edits(source,config,width,spaces,selection,maxLineWidth,layout));
}
