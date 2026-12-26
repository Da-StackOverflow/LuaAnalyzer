namespace LuaAnalyzer.Parser;

public static class LuaGrammar
{
    public static void ParseChunk(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.Block);
        p.Init();
        while (p.CurrentToken != LuaTokenKind.TkEof)
        {
            var consumeCount = p.CurrentTokenIndex;
            ParseStats(p);
            if (p.CurrentTokenIndex != consumeCount)
            {
                continue;
            }

            var errorRange = p.CurrentTokenRange;
            var unknown = p.Mark(LuaSyntaxKind.UnknownStat);
            p.PushError(UnexpectedTokenMessage(p.CurrentToken), errorRange);
            p.Bump();
            p.Complete(unknown);
        }

        p.Complete(m);
    }

    private static string UnexpectedTokenMessage(LuaTokenKind token) => token switch
    {
        LuaTokenKind.TkRightBrace => "unexpected '}' - missing opening '{' or extra closing brace",
        LuaTokenKind.TkRightParen => "unexpected ')' - missing opening '(' or extra closing parenthesis",
        LuaTokenKind.TkRightBracket => "unexpected ']' - missing opening '[' or extra closing bracket",
        LuaTokenKind.TkElse => "unexpected 'else' - missing corresponding 'if' statement",
        LuaTokenKind.TkElseIf => "unexpected 'elseif' - missing corresponding 'if' statement",
        LuaTokenKind.TkEnd => "unexpected 'end' - missing corresponding block statement",
        LuaTokenKind.TkUntil => "unexpected 'until' - missing corresponding 'repeat' statement",
        LuaTokenKind.TkThen => "unexpected 'then' - missing corresponding 'if' statement",
        LuaTokenKind.TkDo => "unexpected 'do' - missing corresponding loop statement",
        _ => $"unexpected token '{token}' - expected statement",
    };

    private static void ParseBlock(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.Block);
        ParseStats(p);
        p.Complete(m);
    }

    private static bool ExpectToken(LuaParser p, LuaTokenKind token)
    {
        if (p.CurrentToken == token)
        {
            p.Bump();
            return true;
        }

        return false;
    }

    private static bool IfTokenBump(LuaParser p, LuaTokenKind token)
    {
        if (p.CurrentToken != token)
        {
            return false;
        }

        p.Bump();
        return true;
    }

    private static bool IsStatementStartToken(LuaTokenKind token) => token is
        LuaTokenKind.TkLocal or LuaTokenKind.TkFunction or LuaTokenKind.TkIf or LuaTokenKind.TkFor
        or LuaTokenKind.TkWhile or LuaTokenKind.TkDo or LuaTokenKind.TkName or LuaTokenKind.TkReturn
        or LuaTokenKind.TkBreak or LuaTokenKind.TkContinue;

    private static bool BlockFollow(LuaParser p) => p.CurrentToken is
        LuaTokenKind.TkElse or LuaTokenKind.TkElseIf or LuaTokenKind.TkEnd
        or LuaTokenKind.TkEof or LuaTokenKind.TkUntil;

    private static void ParseStats(LuaParser p)
    {
        while (!BlockFollow(p))
        {
            var level = p.MarkLevel;
            if (ParseStat(p))
            {
                continue;
            }

            var currentLevel = p.MarkLevel;
            for (var i = 0; i < currentLevel - level; i++)
            {
                p.PushNodeEnd();
            }

            var canContinue = false;
            while (p.CurrentToken != LuaTokenKind.TkEof)
            {
                if (IsStatementStartToken(p.CurrentToken))
                {
                    canContinue = true;
                    break;
                }

                p.Bump();
            }

            if (!canContinue)
            {
                break;
            }
        }
    }

    private static bool ParseStat(LuaParser p)
    {
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkIf:
                ParseIf(p);
                return true;
            case LuaTokenKind.TkWhile:
                ParseWhile(p);
                return true;
            case LuaTokenKind.TkFor:
                ParseFor(p);
                return true;
            case LuaTokenKind.TkFunction:
                ParseFunction(p);
                return true;
            case LuaTokenKind.TkLocal:
                return ParseLocal(p);
            case LuaTokenKind.TkReturn:
                ParseReturn(p);
                return true;
            case LuaTokenKind.TkBreak:
                ParseBreak(p);
                return true;
            case LuaTokenKind.TkContinue:
                return TryParseContinue(p);
            case LuaTokenKind.TkConst:
                return TryParseConst(p);
            case LuaTokenKind.TkDo:
                ParseDo(p);
                return true;
            case LuaTokenKind.TkRepeat:
                ParseRepeat(p);
                return true;
            case LuaTokenKind.TkGoto:
                ParseGoto(p);
                return true;
            case LuaTokenKind.TkDbColon:
                ParseLabelStat(p);
                return true;
            case LuaTokenKind.TkSemicolon:
                ParseEmptyStat(p);
                return true;
            default:
                return ParseAssignOrExprOrSoftKeywordStat(p);
        }
    }

    private static bool ExpectKeywordWithRecovery(LuaParser p, LuaTokenKind expected, string error)
    {
        if (p.CurrentToken == expected)
        {
            p.Bump();
            return true;
        }

        p.PushError(error);
        return IsStatementStartToken(p.CurrentToken);
    }

    private static void ExpectEndKeyword(LuaParser p, SourceRange startRange, string error)
    {
        if (p.CurrentToken == LuaTokenKind.TkEnd)
        {
            p.Bump();
            return;
        }

        p.PushError(error, startRange);
        RecoverToBlockEnd(p);
    }

    private static void RecoverToBlockEnd(LuaParser p)
    {
        var depth = 1;
        while (p.CurrentToken != LuaTokenKind.TkEof && depth > 0)
        {
            switch (p.CurrentToken)
            {
                case LuaTokenKind.TkIf or LuaTokenKind.TkWhile or LuaTokenKind.TkFor
                    or LuaTokenKind.TkDo or LuaTokenKind.TkFunction:
                    depth++;
                    p.Bump();
                    break;
                case LuaTokenKind.TkEnd:
                    depth--;
                    if (depth == 0)
                    {
                        p.Bump();
                    }

                    break;
                case LuaTokenKind.TkElseIf or LuaTokenKind.TkElse:
                    if (depth == 1)
                    {
                        return;
                    }

                    p.Bump();
                    break;
                case LuaTokenKind.TkUntil:
                    depth--;
                    if (depth == 0)
                    {
                        return;
                    }

                    p.Bump();
                    break;
                default:
                    p.Bump();
                    break;
            }
        }
    }

    private static void RecoverToKeywords(LuaParser p, params LuaTokenKind[] keywords)
    {
        while (p.CurrentToken != LuaTokenKind.TkEof)
        {
            if (keywords.Contains(p.CurrentToken) || IsStatementStartToken(p.CurrentToken))
            {
                break;
            }

            p.Bump();
        }
    }

    private static bool ParseExprList(LuaParser p)
    {
        if (!ParseExpr(p))
        {
            return false;
        }

        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            if (!ParseExpr(p))
            {
                return false;
            }
        }

        return true;
    }

    private static void ParseVariableNameList(LuaParser p, bool supportAttrib)
    {
        ParseLocalName(p, supportAttrib);
        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            if (!ParseLocalName(p, supportAttrib))
            {
                p.PushError("expected variable name after ','");
            }
        }
    }

    private static void ParseGlobalNameList(LuaParser p)
    {
        ParseLocalName(p, true);
        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            if (!ParseLocalName(p, true))
            {
                p.PushError("expected variable name after ','");
            }
        }

        if (p.CurrentToken == LuaTokenKind.TkAssign)
        {
            p.Bump();
            if (!ParseExprList(p))
            {
                p.PushError("expected expression after '='");
            }
        }
    }

    private static void ParseIf(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.IfStat);
        var start = p.CurrentTokenRange;
        p.Bump();
        if (!ParseExpr(p))
        {
            p.PushError("expected condition expression after 'if'");
            RecoverToKeywords(p, LuaTokenKind.TkThen, LuaTokenKind.TkEnd);
        }

        if (!ExpectKeywordWithRecovery(p, LuaTokenKind.TkThen, "expected 'then' after if condition"))
        {
            RecoverToKeywords(p, LuaTokenKind.TkEnd, LuaTokenKind.TkElseIf, LuaTokenKind.TkElse);
        }

        if (p.CurrentToken is not (LuaTokenKind.TkEnd or LuaTokenKind.TkElseIf or LuaTokenKind.TkElse or LuaTokenKind.TkEof))
        {
            ParseBlock(p);
        }

        while (p.CurrentToken == LuaTokenKind.TkElseIf)
        {
            ParseElseIfClause(p);
        }

        if (p.CurrentToken == LuaTokenKind.TkElse)
        {
            ParseElseClause(p);
        }

        ExpectEndKeyword(p, start, "expected 'end' to close if statement");
        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
    }

    private static void ParseElseIfClause(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.ElseIfClauseStat);
        p.Bump();
        if (!ParseExpr(p))
        {
            p.PushError("expected condition expression after 'elseif'");
        }

        ExpectKeywordWithRecovery(p, LuaTokenKind.TkThen, "expected 'then' after 'elseif' condition");
        ParseBlock(p);
        p.Complete(m);
    }

    private static void ParseElseClause(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.ElseClauseStat);
        p.Bump();
        ParseBlock(p);
        p.Complete(m);
    }

    private static void ParseWhile(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.WhileStat);
        var start = p.CurrentTokenRange;
        p.Bump();
        if (!ParseExpr(p))
        {
            p.PushError("expected condition expression after 'while'");
            RecoverToKeywords(p, LuaTokenKind.TkDo, LuaTokenKind.TkEnd);
        }

        if (!ExpectKeywordWithRecovery(p, LuaTokenKind.TkDo, "expected 'do' after while condition"))
        {
            RecoverToKeywords(p, LuaTokenKind.TkEnd);
        }

        if (p.CurrentToken is not (LuaTokenKind.TkEnd or LuaTokenKind.TkEof))
        {
            ParseBlock(p);
        }

        ExpectEndKeyword(p, start, "expected 'end' to close while statement");
        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
    }

    private static void ParseDo(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.DoStat);
        var start = p.CurrentTokenRange;
        p.Bump();
        ParseBlock(p);
        ExpectEndKeyword(p, start, "expected 'end' after 'do' block");
        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
    }

    private static void ParseFor(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.ForStat);
        var start = p.CurrentTokenRange;
        p.Bump();
        if (p.CurrentToken == LuaTokenKind.TkName)
        {
            p.Bump();
        }
        else
        {
            p.PushError("expected variable name after 'for'");
            RecoverToKeywords(p, LuaTokenKind.TkAssign, LuaTokenKind.TkIn, LuaTokenKind.TkComma,
                LuaTokenKind.TkDo, LuaTokenKind.TkEnd);
        }

        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkAssign:
                p.Bump();
                if (!ParseExpr(p))
                {
                    p.PushError("expected start value expression in numeric for loop");
                }

                if (p.CurrentToken == LuaTokenKind.TkComma)
                {
                    p.Bump();
                }
                else
                {
                    p.PushError("expected ',' after start value in numeric for loop");
                }

                if (!ParseExpr(p))
                {
                    p.PushError("expected end value expression in numeric for loop");
                }

                if (p.CurrentToken == LuaTokenKind.TkComma)
                {
                    p.Bump();
                    if (!ParseExpr(p))
                    {
                        p.PushError("expected step value expression in numeric for loop");
                    }
                }
                break;
            case LuaTokenKind.TkComma or LuaTokenKind.TkIn:
                p.SetKind(m, LuaSyntaxKind.ForRangeStat);
                while (p.CurrentToken == LuaTokenKind.TkComma)
                {
                    p.Bump();
                    if (p.CurrentToken == LuaTokenKind.TkName)
                    {
                        p.Bump();
                    }
                    else
                    {
                        p.PushError("expected variable name after ','");
                    }
                }

                if (p.CurrentToken == LuaTokenKind.TkIn)
                {
                    p.Bump();
                }
                else
                {
                    p.PushError("expected 'in' after variable list in generic for loop");
                }

                if (!ParseExprList(p))
                {
                    p.PushError("expected iterator expression after 'in'");
                }

                break;
            default:
                p.PushError("expected '=' for numeric for loop or ',' or 'in' for generic for loop");
                break;
        }

        if (!ExpectKeywordWithRecovery(p, LuaTokenKind.TkDo, "expected 'do' in for statement"))
        {
            RecoverToKeywords(p, LuaTokenKind.TkEnd);
        }

        if (p.CurrentToken is not (LuaTokenKind.TkEnd or LuaTokenKind.TkEof))
        {
            ParseBlock(p);
        }

        ExpectEndKeyword(p, start, "expected 'end' to close for statement");
        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
    }

    private static void ParseFunction(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.FuncStat);
        p.Bump();
        ParseFuncName(p);
        ParseClosureExpr(p, consumeFunction: false);
        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
    }

    private static void ParseFuncName(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.NameExpr);
        if (!ExpectToken(p, LuaTokenKind.TkName))
        {
            p.PushError("expected function name after 'function'");
            p.Complete(m);
            return;
        }

        var cm = p.Complete(m);
        if (p.CurrentToken is not (LuaTokenKind.TkDot or LuaTokenKind.TkColon))
        {
            return;
        }

        while (p.CurrentToken == LuaTokenKind.TkDot)
        {
            var index = p.Precede(cm, LuaSyntaxKind.IndexExpr);
            p.Bump();
            if (!ExpectToken(p, LuaTokenKind.TkName))
            {
                p.PushError("expected name after '.'");
            }

            cm = p.Complete(index);
        }

        if (p.CurrentToken == LuaTokenKind.TkColon)
        {
            var index = p.Precede(cm, LuaSyntaxKind.IndexExpr);
            p.Bump();
            if (!ExpectToken(p, LuaTokenKind.TkName))
            {
                p.PushError("expected name after ':'");
            }

            p.Complete(index);
        }
    }

    private static bool ParseLocal(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.LocalStat);
        p.Bump();
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkFunction:
                p.Bump();
                p.SetKind(m, LuaSyntaxKind.LocalFuncStat);
                if (!ParseLocalName(p, false))
                {
                    p.PushError("expected function name after 'local function'");
                }

                ParseClosureExpr(p, consumeFunction: false);
                break;
            case LuaTokenKind.TkName:
                ParseVariableNameList(p, true);
                if (p.CurrentToken == LuaTokenKind.TkAssign)
                {
                    p.Bump();
                    if (!ParseExprList(p))
                    {
                        p.PushError("expected initialization expression after '='");
                    }
                }
                break;
            case LuaTokenKind.TkLt:
                if (p.Config.Level >= LuaLanguageLevel.Lua55)
                {
                    ParseAttrib(p);
                    ParseVariableNameList(p, true);
                    if (p.CurrentToken == LuaTokenKind.TkAssign)
                    {
                        p.Bump();
                        if (!ParseExprList(p))
                        {
                            p.PushError("expected initialization expression after '='");
                        }
                    }
                }
                else
                {
                    p.PushError($"local attributes are not supported in Lua version {p.Config.Level.ToDisplayString()}");
                    p.Undo(m);
                    return false;
                }
                break;
            default:
                p.PushError("expected 'function', variable name, or attribute after 'local'");
                p.Undo(m);
                return false;
        }

        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
        return true;
    }

    private static bool TryParseConst(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.ConstStat);
        switch (p.PeekNextToken())
        {
            case LuaTokenKind.TkFunction:
                p.SetCurrentTokenKind(LuaTokenKind.TkConst);
                p.Bump();
                p.Bump();
                p.SetKind(m, LuaSyntaxKind.LocalFuncStat);
                if (!ParseLocalName(p, false))
                {
                    p.PushError("expected function name after 'const function'");
                }

                ParseClosureExpr(p, consumeFunction: false);
                break;
            case LuaTokenKind.TkName:
                p.SetCurrentTokenKind(LuaTokenKind.TkConst);
                p.Bump();
                ParseVariableNameList(p, false);
                if (p.CurrentToken == LuaTokenKind.TkAssign)
                {
                    p.Bump();
                    if (!ParseExprList(p))
                    {
                        p.PushError("expected initialization expression after '='");
                    }
                }
                break;
            default:
                p.Undo(m);
                return false;
        }

        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
        return true;
    }

    private static bool ParseLocalName(LuaParser p, bool supportAttrib)
    {
        var m = p.Mark(LuaSyntaxKind.LocalName);
        if (!ExpectToken(p, LuaTokenKind.TkName))
        {
            p.PushError("expected variable name after 'local'");
        }

        if (supportAttrib && p.CurrentToken == LuaTokenKind.TkLt)
        {
            ParseAttrib(p);
        }

        p.Complete(m);
        return true;
    }

    private static void ParseAttrib(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.Attribute);
        var range = p.CurrentTokenRange;
        p.Bump();
        if (!ExpectToken(p, LuaTokenKind.TkName))
        {
            p.PushError("expected attribute name after '<'");
        }

        if (!ExpectToken(p, LuaTokenKind.TkGt))
        {
            p.PushError("expected '>' after attribute name");
        }

        if (!p.Config.Supports(LuaFeatures.LocalAttrib))
        {
            p.PushError($"local attribute is not supported for current version: {p.Config.Level.ToDisplayString()}", range);
        }

        p.Complete(m);
    }

    private static void ParseReturn(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.ReturnStat);
        p.Bump();
        if (!BlockFollow(p) && p.CurrentToken != LuaTokenKind.TkSemicolon && !ParseExprList(p))
        {
            p.PushError("expected expression in return statement");
        }

        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        if (!BlockFollow(p))
        {
            p.PushError("expected end of block after return");
        }

        p.Complete(m);
    }

    private static void ParseBreak(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.BreakStat);
        p.Bump();
        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
    }

    private static bool TryParseContinue(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.ContinueStat);
        switch (p.PeekNextToken())
        {
            case LuaTokenKind.TkEnd or LuaTokenKind.TkElseIf or LuaTokenKind.TkElse
                or LuaTokenKind.TkEof or LuaTokenKind.TkUntil or LuaTokenKind.TkSemicolon:
                p.SetCurrentTokenKind(LuaTokenKind.TkContinue);
                p.Bump();
                break;
            default:
                p.Undo(m);
                return false;
        }

        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
        return true;
    }

    private static void ParseRepeat(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.RepeatStat);
        p.Bump();
        ParseBlock(p);
        if (!ExpectToken(p, LuaTokenKind.TkUntil))
        {
            p.PushError("expected 'until' after repeat block");
        }

        if (!ParseExpr(p))
        {
            p.PushError("expected condition expression after 'until'");
        }

        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
    }

    private static void ParseGoto(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.GotoStat);
        p.Bump();
        if (!ExpectToken(p, LuaTokenKind.TkName))
        {
            p.PushError("expected label name after 'goto'");
        }

        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
    }

    private static void ParseEmptyStat(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.EmptyStat);
        p.Bump();
        p.Complete(m);
    }

    private static bool TryParseGlobalStat(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.GlobalStat);
        switch (p.PeekNextToken())
        {
            case LuaTokenKind.TkName:
                p.SetCurrentTokenKind(LuaTokenKind.TkGlobal);
                p.Bump();
                ParseGlobalNameList(p);
                break;
            case LuaTokenKind.TkLt:
                p.SetCurrentTokenKind(LuaTokenKind.TkGlobal);
                p.Bump();
                ParseAttrib(p);
                if (p.CurrentToken == LuaTokenKind.TkName)
                {
                    ParseGlobalNameList(p);
                }
                else if (p.CurrentToken == LuaTokenKind.TkMul)
                {
                    p.Bump();
                }
                else
                {
                    p.PushError("expected variable name after global attribute");
                }

                break;
            case LuaTokenKind.TkFunction:
                p.SetCurrentTokenKind(LuaTokenKind.TkGlobal);
                p.Bump();
                p.SetKind(m, LuaSyntaxKind.FuncStat);
                p.Bump();
                var name = p.Mark(LuaSyntaxKind.NameExpr);
                if (!ExpectToken(p, LuaTokenKind.TkName))
                {
                    p.PushError("expected function name after 'global function'");
                    p.Complete(name);
                    p.Undo(m);
                    return false;
                }
                p.Complete(name);
                ParseClosureExpr(p, consumeFunction: false);
                break;
            case LuaTokenKind.TkMul:
                p.SetCurrentTokenKind(LuaTokenKind.TkGlobal);
                p.Bump();
                p.Bump();
                break;
            default:
                p.Undo(m);
                return false;
        }

        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
        return true;
    }

    private static CompleteMarker TrySoftKeywordStat(LuaParser p)
    {
        var keyword = p.CurrentTokenText;
        return keyword switch
        {
            "global" when p.Config.Supports(LuaFeatures.GlobalDeclaration) =>
                TryParseGlobalStat(p) ? new CompleteMarker(0, LuaSyntaxKind.GlobalStat) : CompleteMarker.Empty,
            "const" when p.Config.Supports(LuaFeatures.ConstDeclaration) =>
                TryParseConst(p) ? new CompleteMarker(0, LuaSyntaxKind.ConstStat) : CompleteMarker.Empty,
            "continue" when p.Config.Supports(LuaFeatures.Continue) =>
                TryParseContinue(p) ? new CompleteMarker(0, LuaSyntaxKind.ContinueStat) : CompleteMarker.Empty,
            _ => CompleteMarker.Empty,
        };
    }

    private static bool ParseAssignOrExprOrSoftKeywordStat(LuaParser p)
    {
        if (p.CurrentToken == LuaTokenKind.TkName)
        {
            var soft = TrySoftKeywordStat(p);
            if (!soft.IsInvalid)
            {
                return true;
            }
        }

        var m = p.Mark(LuaSyntaxKind.AssignStat);
        var range = p.CurrentTokenRange;
        if (!ParseSimpleExpr(p, out var cm))
        {
            p.PushError("expected expression in assignment or statement", range);
            p.Undo(m);
            return false;
        }

        if (cm.Kind is LuaSyntaxKind.CallExpr or LuaSyntaxKind.AssertCallExpr or LuaSyntaxKind.ErrorCallExpr
            or LuaSyntaxKind.RequireCallExpr or LuaSyntaxKind.TypeCallExpr or LuaSyntaxKind.SetmetatableCallExpr)
        {
            p.SetKind(m, LuaSyntaxKind.CallExprStat);
            IfTokenBump(p, LuaTokenKind.TkSemicolon);
            p.Complete(m);
            return true;
        }

        if (cm.Kind is not (LuaSyntaxKind.NameExpr or LuaSyntaxKind.IndexExpr or LuaSyntaxKind.SafeIndexExpr))
        {
            p.PushError("invalid left-hand side in assignment (expected variable or table index)", range);
            p.Undo(m);
            return false;
        }

        if (IsCompoundAssignmentStart(p))
        {
            if (p.CurrentToken == LuaTokenKind.TkNe)
            {
                p.SetCurrentTokenKind(LuaTokenKind.TkXorAssign);
            }

            p.Bump();
            if (!ParseExpr(p))
            {
                p.PushError("expected expression after assignment operator");
            }

            IfTokenBump(p, LuaTokenKind.TkSemicolon);
            p.Complete(m);
            return true;
        }

        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            if (!ParseSimpleExpr(p, out var exprCm))
            {
                p.PushError("expected variable after ',' in assignment");
                continue;
            }

            if (exprCm.Kind is not (LuaSyntaxKind.NameExpr or LuaSyntaxKind.IndexExpr or LuaSyntaxKind.SafeIndexExpr))
            {
                p.PushError("invalid left-hand side in assignment (expected variable or table index)");
                p.Undo(m);
                return false;
            }
        }

        if (p.CurrentToken == LuaTokenKind.TkAssign)
        {
            p.Bump();
            if (!ParseExprList(p))
            {
                p.PushError("expected expression after '=' in assignment");
            }
        }
        else
        {
            p.PushError("expected '=' for assignment or this is an incomplete statement");
            if (cm.Kind is LuaSyntaxKind.IndexExpr or LuaSyntaxKind.SafeIndexExpr)
            {
                p.Complete(m);
                return true;
            }
            p.Undo(m);
            return false;
        }

        IfTokenBump(p, LuaTokenKind.TkSemicolon);
        p.Complete(m);
        return true;
    }

    private static bool IsCompoundAssignmentStart(LuaParser p) =>
        (p.CurrentToken == LuaTokenKind.TkNe && p.Config.Supports(LuaFeatures.XorAssign))
        || p.CurrentToken.IsCompoundAssignOp();

    private static void ParseLabelStat(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.LabelStat);
        p.Bump();
        if (!ExpectToken(p, LuaTokenKind.TkName))
        {
            p.PushError("expected label name after '::'");
        }

        if (!ExpectToken(p, LuaTokenKind.TkDbColon))
        {
            p.PushError("expected '::' after label name");
        }

        p.Complete(m);
    }

    private static bool ParseExpr(LuaParser p) => ParseSubExpr(p, 0);

    private static bool ParseSubExpr(LuaParser p, int limit)
    {
        CompleteMarker cm;
        var            uop = LuaOperators.ToUnaryOperator(p.CurrentToken);
        if (uop != UnaryOperator.OpNop)
        {
            var m = p.Mark(LuaSyntaxKind.UnaryExpr);
            var opRange = p.CurrentTokenRange;
            var opToken = p.CurrentToken;
            p.Bump();
            if (!ParseSubExpr(p, LuaOperators.UnaryPriority))
            {
                p.PushError($"unary operator '{opToken}' is not followed by an expression", opRange);
            }

            cm = p.Complete(m);
        }
        else if (!ParseSimpleExpr(p, out cm))
        {
            return false;
        }

        const int ternaryLeft = 1;
        while (true)
        {
            if (p.CurrentToken == LuaTokenKind.TkTernary && ternaryLeft > limit)
            {
                var m = p.Precede(cm, LuaSyntaxKind.TernaryExpr);
                p.Bump();
                p.EnterTernary();
                if (!ParseSubExpr(p, 0))
                {
                    p.PushError("expected expression after '?'");
                }

                p.LeaveTernary();
                if (!ExpectToken(p, LuaTokenKind.TkColon))
                {
                    p.PushError("expected ':' in ternary expression");
                }

                if (!ParseSubExpr(p, 0))
                {
                    p.PushError("expected expression after ':'");
                }

                cm = p.Complete(m);
                continue;
            }

            var bop = LuaOperators.ToBinaryOperator(p.CurrentToken);
            if (bop == BinaryOperator.OpNop || bop.GetPriority().Left <= limit)
            {
                break;
            }

            var opRange = p.CurrentTokenRange;
            var opToken = p.CurrentToken;
            var bin = p.Precede(cm, LuaSyntaxKind.BinaryExpr);
            p.Bump();
            if (!ParseSubExpr(p, bop.GetPriority().Right))
            {
                p.PushError($"binary operator '{opToken}' is not followed by an expression", opRange);
                p.Complete(bin);
                return false;
            }

            cm = p.Complete(bin);
        }

        return true;
    }

    private static bool ParseSimpleExpr(LuaParser p, out CompleteMarker cm)
    {
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkInt or LuaTokenKind.TkFloat or LuaTokenKind.TkComplex
                or LuaTokenKind.TkNil or LuaTokenKind.TkTrue or LuaTokenKind.TkFalse
                or LuaTokenKind.TkDots or LuaTokenKind.TkString or LuaTokenKind.TkLongString:
            {
                var m = p.Mark(LuaSyntaxKind.LiteralExpr);
                p.Bump();
                cm = p.Complete(m);
                return true;
            }
            case LuaTokenKind.TkLeftBrace:
                return ParseTableExpr(p, out cm);
            case LuaTokenKind.TkFunction:
                cm = ParseClosureExpr(p, consumeFunction: true);
                return true;
            case LuaTokenKind.TkName when p.Config.Supports(LuaFeatures.ShortFunction)
                                          && p.PeekNextToken() == LuaTokenKind.TkArrow:
                cm = ParseShortFunction(p);
                return true;
            case LuaTokenKind.TkLogicalOr or LuaTokenKind.TkBitOr when p.Config.Supports(LuaFeatures.ShortFunction):
                cm = ParseShortFunction(p);
                return true;
            case LuaTokenKind.TkName or LuaTokenKind.TkLeftParen:
                return ParseSuffixedExpr(p, out cm);
            default:
                p.PushError(p.CurrentToken switch
                {
                    LuaTokenKind.TkEof => "unexpected end of file, expected expression",
                    LuaTokenKind.TkRightParen => "unexpected ')', expected expression",
                    LuaTokenKind.TkRightBrace => "unexpected '}', expected expression",
                    LuaTokenKind.TkRightBracket => "unexpected ']', expected expression",
                    LuaTokenKind.TkComma => "unexpected ',', expected expression",
                    LuaTokenKind.TkSemicolon => "unexpected ';', expected expression",
                    LuaTokenKind.TkEnd => "unexpected 'end', expected expression",
                    LuaTokenKind.TkElse => "unexpected 'else', expected expression",
                    LuaTokenKind.TkElseIf => "unexpected 'elseif', expected expression",
                    LuaTokenKind.TkThen => "unexpected 'then', expected expression",
                    LuaTokenKind.TkDo => "unexpected 'do', expected expression",
                    LuaTokenKind.TkUntil => "unexpected 'until', expected expression",
                    _ => $"unexpected token '{p.CurrentToken}', expected expression",
                });
                cm = CompleteMarker.Empty;
                return false;
        }
    }

    private static CompleteMarker ParseClosureExpr(LuaParser p, bool consumeFunction)
    {
        var m = p.Mark(LuaSyntaxKind.ClosureExpr);
        if (consumeFunction)
        {
            IfTokenBump(p, LuaTokenKind.TkFunction);
        }

        ParseParamList(p, LuaTokenKind.TkLeftParen, LuaTokenKind.TkRightParen);
        if (p.CurrentToken != LuaTokenKind.TkEnd)
        {
            ParseBlock(p);
        }

        if (p.CurrentToken == LuaTokenKind.TkEnd)
        {
            p.Bump();
        }
        else
        {
            p.PushError("expected 'end' to close function definition");
        }

        return p.Complete(m);
    }

    private static CompleteMarker ParseShortFunction(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.ClosureExpr);
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkName:
            {
                var paramList = p.Mark(LuaSyntaxKind.ParamList);
                var paramName = p.Mark(LuaSyntaxKind.ParamName);
                p.Bump();
                p.Complete(paramName);
                p.Complete(paramList);
                break;
            }
            case LuaTokenKind.TkLogicalOr:
                p.SetCurrentTokenKind(LuaTokenKind.TkEmptyShortParam);
                p.Bump();
                break;
            case LuaTokenKind.TkBitOr:
                ParseParamList(p, LuaTokenKind.TkBitOr, LuaTokenKind.TkBitOr);
                break;
        }

        if (p.CurrentToken != LuaTokenKind.TkArrow)
        {
            p.PushError("expected '->' after parameter list in short function");
        }
        else
        {
            p.Bump();
        }

        if (p.CurrentToken == LuaTokenKind.TkDo)
        {
            p.Bump();
            ParseBlock(p);
            if (p.CurrentToken == LuaTokenKind.TkEnd)
            {
                p.Bump();
            }
            else
            {
                p.PushError("expected 'end' to close short function block");
            }
        }
        else
        {
            var block = p.Mark(LuaSyntaxKind.Block);
            var ret = p.Mark(LuaSyntaxKind.ReturnStat);
            if (!ParseExpr(p))
            {
                p.PushError("expected expression after '->' in short function");
            }

            p.Complete(ret);
            p.Complete(block);
        }

        return p.Complete(m);
    }

    private static void ParseParamList(LuaParser p, LuaTokenKind openToken, LuaTokenKind closeToken)
    {
        var m = p.Mark(LuaSyntaxKind.ParamList);
        if (p.CurrentToken == openToken)
        {
            p.Bump();
        }
        else
        {
            p.PushError("expected '(' to start parameter list");
        }

        var isVararg = false;
        if (p.CurrentToken != closeToken)
        {
            while (true)
            {
                if (!ParseParamName(p, ref isVararg))
                {
                    p.PushError("expected parameter name");
                    while (p.CurrentToken is not (LuaTokenKind.TkComma or LuaTokenKind.TkRightParen
                               or LuaTokenKind.TkEof or LuaTokenKind.TkEnd or LuaTokenKind.TkBitOr)
                           && !IsStatementStartToken(p.CurrentToken))
                    {
                        p.Bump();
                    }
                }
                else if (isVararg)
                {
                    break;
                }

                if (p.CurrentToken == LuaTokenKind.TkComma)
                {
                    p.Bump();
                    if (p.CurrentToken == closeToken)
                    {
                        p.PushError("expected parameter name after ','");
                        break;
                    }
                }
                else
                {
                    break;
                }
            }
        }

        if (p.CurrentToken == closeToken)
        {
            p.Bump();
        }
        else if (isVararg)
        {
            p.PushError("vararg '...' must be the last parameter");
        }
        else
        {
            p.PushError("expected ')' to close parameter list");
        }

        p.Complete(m);
    }

    private static bool ParseParamName(LuaParser p, ref bool isVararg)
    {
        var m = p.Mark(LuaSyntaxKind.ParamName);
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkName:
                p.Bump();
                break;
            case LuaTokenKind.TkDots:
                isVararg = true;
                p.Bump();
                if (p.Config.Supports(LuaFeatures.NamedVararg) && p.CurrentToken == LuaTokenKind.TkName)
                {
                    p.Bump();
                }

                break;
            default:
                p.PushError("expected parameter name or '...' (vararg)");
                p.Complete(m);
                return false;
        }

        p.Complete(m);
        return true;
    }

    private static bool ParseTableExpr(LuaParser p, out CompleteMarker cm)
    {
        var m = p.Mark(LuaSyntaxKind.TableEmptyExpr);
        p.Bump();
        if (p.CurrentToken == LuaTokenKind.TkRightBrace)
        {
            p.Bump();
            cm = p.Complete(m);
            return true;
        }

        if (ParseFieldWithRecovery(p, out var field))
        {
            if (field.Kind == LuaSyntaxKind.TableFieldAssign)
            {
                p.SetKind(m, LuaSyntaxKind.TableObjectExpr);
            }
            else if (field.Kind == LuaSyntaxKind.TableFieldValue)
            {
                p.SetKind(m, LuaSyntaxKind.TableArrayExpr);
            }
        }
        else
        {
            RecoverToTableBoundary(p);
        }

        while (p.CurrentToken is LuaTokenKind.TkComma or LuaTokenKind.TkSemicolon)
        {
            p.Bump();
            if (p.CurrentToken == LuaTokenKind.TkRightBrace)
            {
                break;
            }

            if (ParseFieldWithRecovery(p, out var next))
            {
                if (next.Kind == LuaSyntaxKind.TableFieldAssign)
                {
                    p.SetKind(m, LuaSyntaxKind.TableObjectExpr);
                }
            }
            else
            {
                RecoverToTableBoundary(p);
                if (p.CurrentToken == LuaTokenKind.TkRightBrace)
                {
                    break;
                }
            }
        }

        if (p.CurrentToken == LuaTokenKind.TkRightBrace)
        {
            p.Bump();
        }
        else
        {
            p.PushError("expected '}' to close table constructor");
            var foundBrace = false;
            var braceCount = 1;
            var lookahead = 0;
            const int maxLookahead = 50;
            while (p.CurrentToken != LuaTokenKind.TkEof && lookahead < maxLookahead)
            {
                switch (p.CurrentToken)
                {
                    case LuaTokenKind.TkRightBrace:
                        braceCount--;
                        if (braceCount == 0)
                        {
                            p.Bump();
                            foundBrace = true;
                        }
                        else
                        {
                            p.Bump();
                        }
                        break;
                    case LuaTokenKind.TkLeftBrace:
                        braceCount++;
                        p.Bump();
                        break;
                    case LuaTokenKind.TkEnd or LuaTokenKind.TkElse or LuaTokenKind.TkElseIf
                        or LuaTokenKind.TkUntil or LuaTokenKind.TkThen or LuaTokenKind.TkDo:
                        lookahead = maxLookahead;
                        continue;
                    default:
                        p.Bump();
                        break;
                }

                if (foundBrace)
                {
                    break;
                }

                lookahead++;
            }

            if (!foundBrace)
            {
                p.PushError("table constructor was not properly closed");
            }
        }

        cm = p.Complete(m);
        return true;
    }

    private static bool ParseFieldWithRecovery(LuaParser p, out CompleteMarker cm)
    {
        var m = p.Mark(LuaSyntaxKind.TableFieldValue);
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkLeftBracket:
                p.SetKind(m, LuaSyntaxKind.TableFieldAssign);
                p.Bump();
                if (!ParseExpr(p))
                {
                    p.PushError("expected expression inside table index brackets");
                    while (p.CurrentToken is not (LuaTokenKind.TkRightBracket or LuaTokenKind.TkAssign
                               or LuaTokenKind.TkComma or LuaTokenKind.TkSemicolon
                               or LuaTokenKind.TkRightBrace or LuaTokenKind.TkEof))
                    {
                        p.Bump();
                    }
                }

                if (p.CurrentToken == LuaTokenKind.TkRightBracket)
                {
                    p.Bump();
                }
                else
                {
                    p.PushError("expected ']' to close table index");
                }

                if (p.CurrentToken == LuaTokenKind.TkAssign)
                {
                    p.Bump();
                }
                else
                {
                    p.PushError("expected '=' after table index");
                }

                if (!ParseExpr(p))
                {
                    p.PushError("expected value expression after '='");
                }

                break;
            case LuaTokenKind.TkName:
                if (p.PeekNextToken() == LuaTokenKind.TkAssign)
                {
                    p.SetKind(m, LuaSyntaxKind.TableFieldAssign);
                    p.Bump();
                    p.Bump();
                    if (!ParseExpr(p))
                    {
                        p.PushError("expected value expression after field name");
                    }
                }
                else if (!ParseExpr(p))
                {
                    p.PushError("invalid table field expression");
                }
                break;
            case LuaTokenKind.TkEof or LuaTokenKind.TkLocal:
                p.PushError("unexpected end of table field");
                break;
            default:
                if (!ParseExpr(p))
                {
                    p.PushError("invalid table field, expected expression, field assignment, or table end");
                }

                break;
        }

        cm = p.Complete(m);
        return true;
    }

    private static void RecoverToTableBoundary(LuaParser p)
    {
        while (p.CurrentToken is not (LuaTokenKind.TkComma or LuaTokenKind.TkSemicolon
                   or LuaTokenKind.TkRightBrace or LuaTokenKind.TkEof))
        {
            p.Bump();
        }
    }

    private static bool ParseSuffixedExpr(LuaParser p, out CompleteMarker cm)
    {
        if (p.CurrentToken == LuaTokenKind.TkName)
        {
            if (!ParseNameOrSpecialFunction(p, out cm))
            {
                return false;
            }
        }
        else if (p.CurrentToken == LuaTokenKind.TkLeftParen)
        {
            var m = p.Mark(LuaSyntaxKind.ParenExpr);
            var parenRange = p.CurrentTokenRange;
            p.Bump();
            p.EnterParen();
            if (!ParseExpr(p))
            {
                p.PushError("expected expression inside parentheses", parenRange);
                p.LeaveParen();
                p.Complete(m);
                cm = CompleteMarker.Empty;
                return false;
            }

            p.LeaveParen();
            if (p.CurrentToken == LuaTokenKind.TkRightParen)
            {
                p.Bump();
            }
            else
            {
                p.PushError("expected ')' to close parentheses", parenRange);
            }

            cm = p.Complete(m);
        }
        else
        {
            p.PushError("expect primary expression (identifier or parenthesized expression)");
            cm = CompleteMarker.Empty;
            return false;
        }

        while (true)
        {
            switch (p.CurrentToken)
            {
                case LuaTokenKind.TkDot or LuaTokenKind.TkLeftBracket:
                {
                    var m = p.Precede(cm, LuaSyntaxKind.IndexExpr);
                    if (!ParseIndexStruct(p))
                    {
                        cm = p.Complete(m);
                        return p.CurrentToken == LuaTokenKind.TkEof;
                    }
                    cm = p.Complete(m);
                    break;
                }
                case LuaTokenKind.TkColon:
                {
                    if (p.InsideTernaryBranch && !p.ParenDepthExceedsTernaryRef)
                    {
                        return true;
                    }

                    var m = p.Precede(cm, LuaSyntaxKind.IndexExpr);
                    if (!ParseIndexStruct(p))
                    {
                        cm = p.Complete(m);
                        return p.CurrentToken == LuaTokenKind.TkEof;
                    }
                    cm = p.Complete(m);
                    break;
                }
                case LuaTokenKind.TkSafeNavigation:
                {
                    if (p.PeekNextToken() is LuaTokenKind.TkLeftParen or LuaTokenKind.TkLeftBrace
                        or LuaTokenKind.TkString or LuaTokenKind.TkLongString)
                    {
                        var m = p.Precede(cm, LuaSyntaxKind.CallExpr);
                        p.Bump();
                        if (!ParseArgs(p))
                        {
                            p.Complete(m);
                            return false;
                        }
                        cm = p.Complete(m);
                    }
                    else
                    {
                        var m = p.Precede(cm, LuaSyntaxKind.SafeIndexExpr);
                        p.Bump();
                        if (!ParseSafeIndexStruct(p))
                        {
                            p.Complete(m);
                            return false;
                        }
                        cm = p.Complete(m);
                    }
                    break;
                }
                case LuaTokenKind.TkLeftParen or LuaTokenKind.TkLongString
                    or LuaTokenKind.TkString or LuaTokenKind.TkLeftBrace:
                {
                    var m = p.Precede(cm, LuaSyntaxKind.CallExpr);
                    if (!ParseArgs(p))
                    {
                        p.Complete(m);
                        return false;
                    }
                    cm = p.Complete(m);
                    break;
                }
                default:
                    return true;
            }
        }
    }

    private static bool ParseNameOrSpecialFunction(LuaParser p, out CompleteMarker cm)
    {
        var m = p.Mark(LuaSyntaxKind.NameExpr);
        var specialKind = p.Config.GetSpecialFunction(p.CurrentTokenText) switch
        {
            SpecialFunction.Require => LuaSyntaxKind.RequireCallExpr,
            SpecialFunction.Assert => LuaSyntaxKind.AssertCallExpr,
            SpecialFunction.Error => LuaSyntaxKind.ErrorCallExpr,
            SpecialFunction.Type => LuaSyntaxKind.TypeCallExpr,
            SpecialFunction.Setmetatable => LuaSyntaxKind.SetmetatableCallExpr,
            _ => LuaSyntaxKind.None,
        };
        p.Bump();
        cm = p.Complete(m);
        if (specialKind == LuaSyntaxKind.None)
        {
            return true;
        }

        if (p.CurrentToken is LuaTokenKind.TkLeftParen or LuaTokenKind.TkLongString
                                                       or LuaTokenKind.TkString or LuaTokenKind.TkLeftBrace)
        {
            var call = p.Precede(cm, specialKind);
            if (!ParseArgs(p))
            {
                p.Complete(call);
                return false;
            }

            cm = p.Complete(call);
        }

        return true;
    }

    private static bool ParseIndexStruct(LuaParser p)
    {
        var indexOpRange = p.CurrentTokenRange;
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkLeftBracket:
                p.Bump();
                if (!ParseExpr(p))
                {
                    p.PushError("expected expression inside table index brackets", indexOpRange);
                    return false;
                }
                if (!ExpectToken(p, LuaTokenKind.TkRightBracket))
                {
                    p.PushError("expected ']' to close table index", indexOpRange);
                    return false;
                }
                return true;
            case LuaTokenKind.TkDot:
                p.Bump();
                if (!ExpectToken(p, LuaTokenKind.TkName))
                {
                    p.PushError("expected field name after '.'", indexOpRange);
                    return false;
                }
                return true;
            case LuaTokenKind.TkColon:
            {
                p.Bump();
                var nameRange = p.CurrentTokenRange;
                if (!ExpectToken(p, LuaTokenKind.TkName))
                {
                    p.PushError("expected method name after ':'", indexOpRange);
                    return false;
                }
                if (p.CurrentToken is not (LuaTokenKind.TkLeftParen or LuaTokenKind.TkLeftBrace
                    or LuaTokenKind.TkString or LuaTokenKind.TkLongString or LuaTokenKind.TkSafeNavigation))
                {
                    p.PushError("colon accessor must be followed by a function call or table constructor or string literal", nameRange);
                    return false;
                }
                return true;
            }
            default:
                p.PushError("expect index struct");
                return false;
        }
    }

    private static bool ParseSafeIndexStruct(LuaParser p)
    {
        var indexOpRange = p.CurrentTokenRange;
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkLeftBracket:
                p.Bump();
                if (!ParseExpr(p))
                {
                    p.PushError("expected expression inside table index brackets", indexOpRange);
                    return false;
                }
                if (!ExpectToken(p, LuaTokenKind.TkRightBracket))
                {
                    p.PushError("expected ']' to close table index", indexOpRange);
                    return false;
                }
                return true;
            case LuaTokenKind.TkName:
                p.Bump();
                return true;
            case LuaTokenKind.TkColon:
            {
                p.Bump();
                var nameRange = p.CurrentTokenRange;
                if (!ExpectToken(p, LuaTokenKind.TkName))
                {
                    p.PushError("expected method name after ':'", indexOpRange);
                    return false;
                }
                if (p.CurrentToken is not (LuaTokenKind.TkLeftParen or LuaTokenKind.TkLeftBrace
                    or LuaTokenKind.TkString or LuaTokenKind.TkLongString or LuaTokenKind.TkSafeNavigation))
                {
                    p.PushError("colon accessor must be followed by a function call or table constructor or string literal", nameRange);
                    return false;
                }
                return true;
            }
            case LuaTokenKind.TkString or LuaTokenKind.TkLongString or LuaTokenKind.TkLeftParen
                or LuaTokenKind.TkLeftBrace:
                return true;
            default:
                p.PushError("expect safe index struct after '?.'");
                return false;
        }
    }

    private static bool ParseArgs(LuaParser p)
    {
        var m = p.Mark(LuaSyntaxKind.CallArgList);
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkLeftParen:
                p.Bump();
                p.EnterParen();
                if (p.CurrentToken != LuaTokenKind.TkRightParen)
                {
                    while (true)
                    {
                        if (!ParseExpr(p))
                        {
                            p.PushError("expected argument expression");
                            while (p.CurrentToken is not (LuaTokenKind.TkComma or LuaTokenKind.TkRightParen or LuaTokenKind.TkEof)
                                   && !IsStatementStartToken(p.CurrentToken))
                            {
                                p.Bump();
                            }

                            if (p.CurrentToken == LuaTokenKind.TkComma)
                            {
                                p.Bump();
                                continue;
                            }
                            break;
                        }

                        if (p.CurrentToken == LuaTokenKind.TkComma)
                        {
                            p.Bump();
                            if (p.CurrentToken == LuaTokenKind.TkRightParen)
                            {
                                p.PushError("expected expression after ','");
                                break;
                            }
                        }
                        else
                        {
                            break;
                        }
                    }
                }

                p.LeaveParen();
                if (p.CurrentToken == LuaTokenKind.TkRightParen)
                {
                    p.Bump();
                }
                else
                {
                    p.PushError("expected ')' to close argument list");
                }

                break;
            case LuaTokenKind.TkLeftBrace:
                if (!ParseTableExpr(p, out _))
                {
                    p.PushError("invalid table constructor in function call");
                    p.Complete(m);
                    return false;
                }
                break;
            case LuaTokenKind.TkString or LuaTokenKind.TkLongString:
            {
                var lit = p.Mark(LuaSyntaxKind.LiteralExpr);
                p.Bump();
                p.Complete(lit);
                break;
            }
            default:
                p.PushError("expected '(', string, or table constructor for function call");
                p.Complete(m);
                return false;
        }

        p.Complete(m);
        return true;
    }
}
