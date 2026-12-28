namespace LuaAnalyzer.Parser;

public static class LuaDocGrammar
{
    public static void ParseComment(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.Comment);
        ParseDocs(p);
        p.Complete(m);
    }

    private static void ParseDocs(LuaDocParser p)
    {
        while (p.CurrentToken != LuaTokenKind.TkEof)
        {
            switch (p.CurrentToken)
            {
                case LuaTokenKind.TkDocStart:
                    p.SetLexerState(LuaDocLexerState.Tag);
                    p.Bump();
                    ParseTag(p);
                    break;
                case LuaTokenKind.TkDocLongStart:
                    p.SetLexerState(LuaDocLexerState.Tag);
                    p.Bump();
                    ParseTag(p, longComment:true);
                    break;
                case LuaTokenKind.TkNormalStart:
                    ParseNormalDescription(p);
                    break;
                case LuaTokenKind.TkLongCommentStart:
                    p.SetLexerState(LuaDocLexerState.LongDescription);
                    p.Bump();
                    ParseDescription(p);
                    break;
                case LuaTokenKind.TkDocTriviaStart:
                    p.Bump();
                    break;
                default:
                    p.Bump();
                    break;
            }

            if (p.LexerReaderNotEof
                && p.CurrentToken is not (LuaTokenKind.TkDocStart or LuaTokenKind.TkDocLongStart))
            {
                p.BumpToEnd();
                continue;
            }

            p.SetLexerState(LuaDocLexerState.Init);
        }
    }

    private static void ParseNormalDescription(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.NormalDescription);
        var m = p.Mark(LuaSyntaxKind.DocDescription);
        p.Bump();
        IfTokenBump(p, LuaTokenKind.TkWhitespace);
        if (p.CurrentToken is LuaTokenKind.TkDocRegion or LuaTokenKind.TkDocEndRegion)
        {
            p.Undo(m);
            p.Bump();
            m = p.Mark(LuaSyntaxKind.DocDescription);
        }

        while (p.CurrentToken is LuaTokenKind.TkDocDetail or LuaTokenKind.TkEndOfLine
               or LuaTokenKind.TkWhitespace or LuaTokenKind.TkDocContinue or LuaTokenKind.TkNormalStart)
        {
            p.Bump();
        }

        p.Complete(m);
    }

    private static void ParseDescription(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.DocDescription);
        while (p.CurrentToken is LuaTokenKind.TkDocDetail or LuaTokenKind.TkEndOfLine
               or LuaTokenKind.TkWhitespace or LuaTokenKind.TkDocContinue or LuaTokenKind.TkNormalStart)
        {
            p.Bump();
        }

        p.Complete(m);
    }

    private static bool ExpectToken(LuaDocParser p, LuaTokenKind token)
    {
        if (p.CurrentToken == token)
        {
            p.Bump();
            return true;
        }

        p.PushError($"expected {token}, but get {p.CurrentToken}");
        return false;
    }

    private static bool IfTokenBump(LuaDocParser p, LuaTokenKind token)
    {
        if (p.CurrentToken != token)
        {
            return false;
        }

        p.Bump();
        return true;
    }

    private static void ParseTag(LuaDocParser p, bool longComment=false)
    {
        var level = p.MarkLevel;
        try
        {
            if(longComment && p.CurrentToken==LuaTokenKind.TkTagCast) ParseTagCast(p,inline:true);
            else ParseTagDetail(p);
        }
        catch (DocParseException ex)
        {
            p.PushError(ex.Message, ex.Range);
            var current = p.MarkLevel;
            for (var i = 0; i < current - level; i++)
            {
                p.PushNodeEnd();
            }
        }
    }

    private static void ParseTagDetail(LuaDocParser p)
    {
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkTagClass or LuaTokenKind.TkTagInterface:
                ParseTagClass(p);
                break;
            case LuaTokenKind.TkTagEnum:
                ParseTagEnum(p);
                break;
            case LuaTokenKind.TkTagAlias:
                ParseTagAlias(p);
                break;
            case LuaTokenKind.TkTagField:
                ParseTagField(p);
                break;
            case LuaTokenKind.TkTagType:
                ParseTagType(p);
                break;
            case LuaTokenKind.TkTagParam:
                ParseTagParam(p);
                break;
            case LuaTokenKind.TkTagReturn:
                ParseTagReturn(p);
                break;
            case LuaTokenKind.TkTagReturnOverload:
                ParseTagReturnOverload(p);
                break;
            case LuaTokenKind.TkTagReturnCast:
                ParseTagReturnCast(p);
                break;
            case LuaTokenKind.TkTagModule:
                ParseTagModule(p);
                break;
            case LuaTokenKind.TkTagSee:
                ParseTagSee(p);
                break;
            case LuaTokenKind.TkTagGeneric:
                ParseTagGeneric(p);
                break;
            case LuaTokenKind.TkTagAs:
                ParseTagAs(p);
                break;
            case LuaTokenKind.TkTagOverload:
                ParseTagOverload(p);
                break;
            case LuaTokenKind.TkTagCast:
                ParseTagCast(p);
                break;
            case LuaTokenKind.TkTagSource:
                ParseTagSource(p);
                break;
            case LuaTokenKind.TkTagDiagnostic:
                ParseTagDiagnostic(p);
                break;
            case LuaTokenKind.TkTagVersion:
                ParseTagVersion(p);
                break;
            case LuaTokenKind.TkTagOperator:
                ParseTagOperator(p);
                break;
            case LuaTokenKind.TkTagMapping:
                ParseTagSimpleNamed(p, LuaSyntaxKind.DocTagMapping);
                break;
            case LuaTokenKind.TkTagNamespace:
                ParseTagNamedNoDesc(p, LuaSyntaxKind.DocTagNamespace);
                break;
            case LuaTokenKind.TkTagUsing:
                ParseTagNamedNoDesc(p, LuaSyntaxKind.DocTagUsing);
                break;
            case LuaTokenKind.TkTagMeta:
                ParseTagMeta(p);
                break;
            case LuaTokenKind.TkTagLanguage:
                ParseTagSimpleNamed(p, LuaSyntaxKind.DocTagLanguage);
                break;
            case LuaTokenKind.TkDocAttributeUse:
                ParseTagAttributeUse(p, allowDescription: true);
                break;
            case LuaTokenKind.TkCallGeneric:
                ParseTagCallGeneric(p);
                break;
            case LuaTokenKind.TkTagSchema:
                ParseTagSourceLike(p, LuaSyntaxKind.DocTagSchema);
                break;
            case LuaTokenKind.TkTagVisibility:
                ParseTagSimple(p, LuaSyntaxKind.DocTagVisibility);
                break;
            case LuaTokenKind.TkTagReadonly:
                ParseTagSimple(p, LuaSyntaxKind.DocTagReadonly);
                break;
            case LuaTokenKind.TkTagDeprecated:
                ParseTagSimple(p, LuaSyntaxKind.DocTagDeprecated);
                break;
            case LuaTokenKind.TkTagAsync:
                ParseTagSimple(p, LuaSyntaxKind.DocTagAsync);
                break;
            case LuaTokenKind.TkTagNodiscard:
                ParseTagSimple(p, LuaSyntaxKind.DocTagNodiscard);
                break;
            case LuaTokenKind.TkTagOther:
                ParseTagSimple(p, LuaSyntaxKind.DocTagOther);
                break;
        }
    }

    private static void ParseTagSimple(LuaDocParser p, LuaSyntaxKind kind)
    {
        var m = p.Mark(kind);
        p.Bump();
        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagSimpleNamed(LuaDocParser p, LuaSyntaxKind kind)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(kind);
        p.Bump();
        ExpectToken(p, LuaTokenKind.TkName);
        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagNamedNoDesc(LuaDocParser p, LuaSyntaxKind kind)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(kind);
        p.Bump();
        ExpectToken(p, LuaTokenKind.TkName);
        p.Complete(m);
    }

    private static void ParseTagClass(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(p.CurrentToken == LuaTokenKind.TkTagInterface
            ? LuaSyntaxKind.DocTagInterface
            : LuaSyntaxKind.DocTagClass);
        p.Bump();
        if (p.CurrentToken == LuaTokenKind.TkLeftParen)
        {
            ParseDocTypeFlag(p);
        }

        ExpectToken(p, LuaTokenKind.TkName);
        if (p.CurrentToken == LuaTokenKind.TkLt)
        {
            ParseGenericDeclList(p, allowAngleBrackets: true);
        }

        if (p.CurrentToken == LuaTokenKind.TkColon)
        {
            p.Bump();
            ParseTypeList(p);
        }

        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseDocTypeFlag(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.DocTypeFlag);
        p.Bump();
        ExpectToken(p, LuaTokenKind.TkName);
        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            ExpectToken(p, LuaTokenKind.TkName);
        }

        ExpectToken(p, LuaTokenKind.TkRightParen);
        p.Complete(m);
    }

    private static void ParseGenericDeclList(LuaDocParser p, bool allowAngleBrackets)
    {
        var m = p.Mark(LuaSyntaxKind.DocGenericDeclareList);
        if (allowAngleBrackets)
        {
            ExpectToken(p, LuaTokenKind.TkLt);
        }

        ParseGenericParam(p);
        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            ParseGenericParam(p);
        }

        if (allowAngleBrackets)
        {
            ExpectToken(p, LuaTokenKind.TkGt);
        }

        p.Complete(m);
    }

    private static void ParseGenericParam(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.DocGenericParameter);
        if (p.CurrentToken == LuaTokenKind.TkName && p.CurrentTokenText == "const")
        {
            var range = p.CurrentTokenRange;
            p.SetCurrentTokenKind(LuaTokenKind.TkDocConst);
            p.Bump();
            if (p.CurrentToken != LuaTokenKind.TkName)
            {
                throw new DocParseException(
                    "Identifier expected. 'const' is a reserved word that cannot be used here.", range);
            }
        }

        ExpectToken(p, LuaTokenKind.TkName);
        if (p.CurrentToken == LuaTokenKind.TkDots)
        {
            p.Bump();
        }

        if (p.CurrentToken is LuaTokenKind.TkColon or LuaTokenKind.TkDocExtends)
        {
            p.Bump();
            ParseType(p);
        }

        if (p.CurrentToken == LuaTokenKind.TkDocMatch)
        {
            p.Bump();
            ParseType(p);
        }

        p.Complete(m);
    }

    private static void ParseTagEnum(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagEnum);
        p.Bump();
        if (p.CurrentToken == LuaTokenKind.TkLeftParen)
        {
            ParseDocTypeFlag(p);
        }

        ExpectToken(p, LuaTokenKind.TkName);
        if (p.CurrentToken == LuaTokenKind.TkColon)
        {
            p.Bump();
            ParseType(p);
        }

        if (p.CurrentToken == LuaTokenKind.TkDocContinueOr)
        {
            var list = p.Mark(LuaSyntaxKind.DocEnumFieldList);
            while (p.CurrentToken == LuaTokenKind.TkDocContinueOr)
            {
                p.Bump();
                var field = p.Mark(LuaSyntaxKind.DocEnumField);
                if (p.CurrentToken is LuaTokenKind.TkName or LuaTokenKind.TkString or LuaTokenKind.TkInt)
                {
                    p.Bump();
                }

                if (p.CurrentToken == LuaTokenKind.TkDocDetail)
                {
                    p.Bump();
                }

                p.Complete(field);
            }

            p.Complete(list);
        }

        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagAlias(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagAlias);
        p.Bump();
        if (p.CurrentToken == LuaTokenKind.TkLeftParen)
        {
            ParseDocTypeFlag(p);
        }

        ExpectToken(p, LuaTokenKind.TkName);
        if (p.CurrentToken == LuaTokenKind.TkLt)
        {
            ParseGenericDeclList(p, allowAngleBrackets: true);
        }

        IfTokenBump(p, LuaTokenKind.TkDocDetail);
        ParseType(p);
        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagModule(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagModule);
        p.Bump();
        ExpectToken(p, LuaTokenKind.TkString);
        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagField(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.FieldStart);
        var m = p.Mark(LuaSyntaxKind.DocTagField);
        p.Bump();
        if (p.CurrentToken == LuaTokenKind.TkLeftParen)
        {
            ParseDocTypeFlag(p);
        }

        p.SetLexerState(LuaDocLexerState.Normal);
        IfTokenBump(p, LuaTokenKind.TkDocVisibility);
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkName:
                p.Bump();
                break;
            case LuaTokenKind.TkLeftBracket:
                p.Bump();
                if (p.CurrentToken is LuaTokenKind.TkInt or LuaTokenKind.TkString)
                {
                    p.Bump();
                }
                else
                {
                    ParseType(p);
                }

                ExpectToken(p, LuaTokenKind.TkRightBracket);
                break;
            default:
                throw new DocParseException($"expect field name or '[', but get {p.CurrentToken}", p.CurrentTokenRange);
        }

        IfTokenBump(p, LuaTokenKind.TkDocQuestion);
        ParseType(p);
        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagType(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagType);
        p.Bump();
        ParseType(p);
        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            ParseType(p);
        }

        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagParam(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagParam);
        p.Bump();
        if (p.CurrentToken is LuaTokenKind.TkName or LuaTokenKind.TkDots)
        {
            p.Bump();
        }
        else
        {
            throw new DocParseException($"expect param name or '...', but get {p.CurrentToken}", p.CurrentTokenRange);
        }

        IfTokenBump(p, LuaTokenKind.TkDocQuestion);
        ParseType(p);
        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagReturn(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagReturn);
        p.Bump();
        ParseType(p);
        IfTokenBump(p, LuaTokenKind.TkName);
        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            ParseType(p);
            IfTokenBump(p, LuaTokenKind.TkName);
        }

        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagReturnOverload(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagReturnOverload);
        p.Bump();
        ParseType(p);
        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            ParseType(p);
        }

        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagReturnCast(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagReturnCast);
        p.Bump();
        ExpectToken(p, LuaTokenKind.TkName);
        ParseOpType(p);
        if (p.CurrentToken == LuaTokenKind.TkDocElse)
        {
            p.Bump();
            ParseOpType(p);
        }

        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagGeneric(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagGeneric);
        p.Bump();
        ParseGenericDeclList(p, allowAngleBrackets: false);
        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagSee(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.See);
        var m = p.Mark(LuaSyntaxKind.DocTagSee);
        p.Bump();
        ExpectToken(p, LuaTokenKind.TkDocSeeContent);
        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagAs(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagAs);
        p.Bump();
        ParseType(p);
        IfTokenBump(p, LuaTokenKind.TkLongCommentEnd);
        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagOverload(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagOverload);
        p.Bump();
        ParseFunType(p);
        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagCast(LuaDocParser p, bool inline=false)
    {
        p.SetLexerState(inline ? LuaDocLexerState.Normal : LuaDocLexerState.CastExpr);
        var m = p.Mark(LuaSyntaxKind.DocTagCast);
        p.Bump();
        if (!inline && p.CurrentToken == LuaTokenKind.TkName)
        {
            ParseCastExpr(p);
        }

        ParseOpType(p);
        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            ParseOpType(p);
        }

        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseCastExpr(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.NameExpr);
        p.Bump();
        var cm = p.Complete(m);
        while (p.CurrentToken == LuaTokenKind.TkDot)
        {
            var index = p.Precede(cm, LuaSyntaxKind.IndexExpr);
            p.Bump();
            if (p.CurrentToken == LuaTokenKind.TkName)
            {
                p.Bump();
            }

            cm = p.Complete(index);
        }
    }

    private static void ParseOpType(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocOpType);
        if (p.CurrentToken is LuaTokenKind.TkPlus or LuaTokenKind.TkMinus)
        {
            p.Bump();
            if (p.CurrentToken == LuaTokenKind.TkDocQuestion)
            {
                p.Bump();
            }
            else
            {
                ParseType(p);
            }
        }
        else
        {
            ParseType(p);
        }

        p.Complete(m);
    }

    private static void ParseTagSource(LuaDocParser p) => ParseTagSourceLike(p, LuaSyntaxKind.DocTagSource);

    private static void ParseTagSourceLike(LuaDocParser p, LuaSyntaxKind kind)
    {
        p.SetLexerState(LuaDocLexerState.Source);
        var m = p.Mark(kind);
        p.Bump();
        ExpectToken(p, LuaTokenKind.TkDocPath);
        p.Complete(m);
    }

    private static void ParseTagDiagnostic(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagDiagnostic);
        p.Bump();
        ExpectToken(p, LuaTokenKind.TkName);
        if (p.CurrentToken == LuaTokenKind.TkColon)
        {
            p.Bump();
            var list = p.Mark(LuaSyntaxKind.DocDiagnosticCodeList);
            ExpectToken(p, LuaTokenKind.TkName);
            while (p.CurrentToken == LuaTokenKind.TkComma)
            {
                p.Bump();
                ExpectToken(p, LuaTokenKind.TkName);
            }

            p.Complete(list);
        }

        p.Complete(m);
    }

    private static void ParseTagVersion(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Version);
        var m = p.Mark(LuaSyntaxKind.DocTagVersion);
        p.Bump();
        ParseVersion(p);
        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            ParseVersion(p);
        }

        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseVersion(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.DocVersion);
        if (p.CurrentToken is LuaTokenKind.TkLt or LuaTokenKind.TkGt)
        {
            p.Bump();
        }

        if (p.CurrentToken == LuaTokenKind.TkName)
        {
            p.Bump();
        }

        ExpectToken(p, LuaTokenKind.TkDocVersionNumber);
        p.Complete(m);
    }

    private static void ParseTagOperator(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagOperator);
        p.Bump();
        ExpectToken(p, LuaTokenKind.TkName);
        if (p.CurrentToken == LuaTokenKind.TkLeftParen)
        {
            p.Bump();
            ParseTypeList(p);
            ExpectToken(p, LuaTokenKind.TkRightParen);
        }

        if (p.CurrentToken == LuaTokenKind.TkColon)
        {
            p.Bump();
            ParseType(p);
        }

        p.SetLexerState(LuaDocLexerState.Description);
        ParseDescription(p);
        p.Complete(m);
    }

    private static void ParseTagMeta(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagMeta);
        p.Bump();
        IfTokenBump(p, LuaTokenKind.TkName);
        p.Complete(m);
    }

    private static void ParseTagAttributeUse(LuaDocParser p, bool allowDescription)
    {
        var m = p.Mark(LuaSyntaxKind.DocTagAttributeUse);
        p.Bump();
        while (p.CurrentToken == LuaTokenKind.TkName)
        {
            var use = p.Mark(LuaSyntaxKind.DocAttributeUse);
            ParseType(p);
            if (p.CurrentToken == LuaTokenKind.TkLeftParen)
            {
                ParseAttributeArgList(p);
            }

            p.Complete(use);
            if (p.CurrentToken != LuaTokenKind.TkComma)
            {
                break;
            }

            p.Bump();
        }

        ExpectToken(p, LuaTokenKind.TkRightBracket);
        if (allowDescription)
        {
            p.SetLexerState(LuaDocLexerState.Description);
            ParseDescription(p);
        }
        else
        {
            p.SetLexerState(LuaDocLexerState.Normal);
        }

        p.Complete(m);
    }

    private static void ParseAttributeArgList(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.DocAttributeCallArgList);
        p.Bump();
        if (p.CurrentToken != LuaTokenKind.TkRightParen)
        {
            while (p.CurrentToken != LuaTokenKind.TkEof)
            {
                var arg = p.Mark(LuaSyntaxKind.LiteralExpr);
                if (p.CurrentToken is LuaTokenKind.TkInt or LuaTokenKind.TkFloat or LuaTokenKind.TkComplex
                    or LuaTokenKind.TkNil or LuaTokenKind.TkTrue or LuaTokenKind.TkFalse
                    or LuaTokenKind.TkDots or LuaTokenKind.TkString or LuaTokenKind.TkLongString)
                {
                    p.Bump();
                }
                else
                {
                    throw new DocParseException("Expected attribute argument value", p.CurrentTokenRange);
                }

                p.Complete(arg);
                if (p.CurrentToken != LuaTokenKind.TkComma)
                {
                    break;
                }

                p.Bump();
                if (p.CurrentToken == LuaTokenKind.TkRightParen)
                {
                    break;
                }
            }
        }

        ExpectToken(p, LuaTokenKind.TkRightParen);
        p.Complete(m);
    }

    private static void ParseTagCallGeneric(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Normal);
        var m = p.Mark(LuaSyntaxKind.DocTagCallGeneric);
        p.Bump();
        ParseTypeList(p);
        ExpectToken(p, LuaTokenKind.TkGt);
        p.Complete(m);
    }

    private static CompleteMarker ParseType(LuaDocParser p)
    {
        if (p.CurrentToken == LuaTokenKind.TkDocContinueOr)
        {
            return ParseMultiLineUnionType(p);
        }

        var cm = ParseSubType(p, 0);
        while (true)
        {
            switch (p.CurrentToken)
            {
                case LuaTokenKind.TkDocQuestion:
                {
                    var m = p.Precede(cm, LuaSyntaxKind.TypeNullable);
                    p.Bump();
                    cm = p.Complete(m);
                    continue;
                }
                case LuaTokenKind.TkDocExtends:
                    ParseExtendsConditionalType(p, ref cm);
                    break;
                case LuaTokenKind.TkDots:
                    if (cm.Kind == LuaSyntaxKind.TypeVariadic)
                    {
                        break;
                    }

                    var v = p.Precede(cm, LuaSyntaxKind.TypeVariadic);
                    p.Bump();
                    cm = p.Complete(v);
                    break;
            }

            break;
        }

        return cm;
    }

    private static void ParseExtendsConditionalType(LuaDocParser p, ref CompleteMarker cm)
    {
        var extendsRange = p.CurrentTokenRange;
        var condition = p.Precede(cm, LuaSyntaxKind.TypeBinary);
        var prevLexer = p.Lexer.State;
        p.SetLexerState(LuaDocLexerState.Extends);
        p.Bump();
        p.Lexer.State = prevLexer;
        var prevState = p.State;
        p.State = LuaDocParserState.Extends;
        try
        {
            ParseSubType(p, LuaTypeBinaryOperator.Extends.GetPriority().Right);
        }
        catch (DocParseException)
        {
            p.PushError("binary operator not followed by type", extendsRange);
            throw;
        }
        finally
        {
            p.State = prevState;
        }

        cm = p.Complete(condition);
        if (p.CurrentToken != LuaTokenKind.TkAnd)
        {
            throw new DocParseException("expected \"and\"", p.CurrentTokenRange);
        }

        var m = p.Precede(cm, LuaSyntaxKind.TypeConditional);
        p.Bump();
        ParseType(p);
        if (p.CurrentToken != LuaTokenKind.TkOr)
        {
            throw new DocParseException("expected \"or\"", p.CurrentTokenRange);
        }

        p.Bump();
        ParseType(p);
        cm = p.Complete(m);
    }

    private static CompleteMarker ParseSubType(LuaDocParser p, int limit)
    {
        var uop = LuaTypeOperators.ToUnaryOperator(p.CurrentToken);
        CompleteMarker cm;
        if (uop != LuaTypeUnaryOperator.None)
        {
            var range = p.CurrentTokenRange;
            var m = p.Mark(LuaSyntaxKind.TypeUnary);
            p.Bump();
            try
            {
                ParseSubType(p, LuaTypeOperators.UnaryPriority);
            }
            catch (DocParseException)
            {
                p.PushError("unary operator not followed by type", range);
                throw;
            }

            cm = p.Complete(m);
        }
        else
        {
            cm = ParseSimpleType(p);
        }

        ParseBinaryOperator(p, ref cm, limit);
        return cm;
    }

    private static void ParseBinaryOperator(LuaDocParser p, ref CompleteMarker cm, int limit)
    {
        var bop = LuaTypeOperators.ToParseBinaryOperator(p.CurrentToken);
        while (bop is not (LuaTypeBinaryOperator.None or LuaTypeBinaryOperator.Extends)
               && bop.GetPriority().Left > limit)
        {
            var range = p.CurrentTokenRange;
            var m = p.Precede(cm, LuaSyntaxKind.TypeBinary);
            p.Bump();
            if (p.CurrentToken != LuaTokenKind.TkDocQuestion)
            {
                try
                {
                    ParseSubType(p, bop.GetPriority().Right);
                }
                catch (DocParseException)
                {
                    p.PushError("binary operator not followed by type", range);
                    throw;
                }
            }
            else
            {
                var lit = p.Mark(LuaSyntaxKind.TypeLiteral);
                p.Bump();
                p.Complete(lit);
            }

            cm = p.Complete(m);
            bop = LuaTypeOperators.ToParseBinaryOperator(p.CurrentToken);
        }
    }

    private static CompleteMarker ParseTypeList(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.DocTypeList);
        ParseType(p);
        while (p.CurrentToken == LuaTokenKind.TkComma)
        {
            p.Bump();
            ParseType(p);
        }

        return p.Complete(m);
    }

    private static CompleteMarker ParseSimpleType(LuaDocParser p)
    {
        var cm = ParsePrimaryType(p);
        return ParseSuffixedType(p, cm);
    }

    private static CompleteMarker ParsePrimaryType(LuaDocParser p) => p.CurrentToken switch
    {
        LuaTokenKind.TkLeftBrace => ParseObjectOrMappedType(p),
        LuaTokenKind.TkLeftBracket => ParseTupleType(p),
        LuaTokenKind.TkLeftParen => ParseParenType(p),
        LuaTokenKind.TkString or LuaTokenKind.TkInt or LuaTokenKind.TkTrue or LuaTokenKind.TkFalse or LuaTokenKind.TkNil =>
            ParseLiteralType(p),
        LuaTokenKind.TkName when p.State == LuaDocParserState.Extends && p.CurrentTokenText == "infer" =>
            ParseInferType(p),
        LuaTokenKind.TkName => ParseNameOrFunType(p),
        LuaTokenKind.TkStringTemplateType => ParseStringTemplateType(p),
        LuaTokenKind.TkDots => ParseVarargType(p),
        LuaTokenKind.TkDocNew => ParseConstructorType(p),
        _ => throw new DocParseException("expect type", p.CurrentTokenRange),
    };

    private static CompleteMarker ParseObjectOrMappedType(LuaDocParser p)
    {
        p.SetLexerState(LuaDocLexerState.Mapped);
        var m = p.Mark(LuaSyntaxKind.TypeObject);
        p.Bump();
        p.SetLexerState(LuaDocLexerState.Normal);
        if (p.CurrentToken != LuaTokenKind.TkRightBrace)
        {
            if (p.CurrentToken is LuaTokenKind.TkPlus or LuaTokenKind.TkMinus or LuaTokenKind.TkDocReadonly
                || (p.CurrentToken == LuaTokenKind.TkLeftBracket && IsMappedType(p)))
            {
                p.SetKind(m, LuaSyntaxKind.TypeMapped);
                return ParseMappedType(p, m);
            }

            ParseTypedField(p);
            while (p.CurrentToken == LuaTokenKind.TkComma)
            {
                p.Bump();
                if (p.CurrentToken == LuaTokenKind.TkRightBrace)
                {
                    break;
                }

                ParseTypedField(p);
            }
        }

        ExpectToken(p, LuaTokenKind.TkRightBrace);
        return p.Complete(m);
    }

    private static bool IsMappedType(LuaDocParser p)
    {
        var lexer = p.Lexer.Clone();
        while (true)
        {
            var kind = lexer.Lex();
            switch (kind)
            {
                case LuaTokenKind.TkIn:
                    return true;
                case LuaTokenKind.TkLeftBracket or LuaTokenKind.TkRightBracket or LuaTokenKind.TkEof:
                    return false;
            }
        }
    }

    private static CompleteMarker ParseMappedType(LuaDocParser p, Marker m)
    {
        p.State = LuaDocParserState.Mapped;
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkPlus or LuaTokenKind.TkMinus:
                p.SetLexerState(LuaDocLexerState.Mapped);
                p.Bump();
                p.SetLexerState(LuaDocLexerState.Normal);
                ExpectToken(p, LuaTokenKind.TkDocReadonly);
                break;
            case LuaTokenKind.TkDocReadonly:
                p.Bump();
                break;
            case LuaTokenKind.TkLeftBracket:
                break;
            default:
                throw new DocParseException("expect mapped field", p.CurrentTokenRange);
        }

        var key = p.Mark(LuaSyntaxKind.DocMappedKey);
        ExpectToken(p, LuaTokenKind.TkLeftBracket);
        var param = p.Mark(LuaSyntaxKind.DocGenericParameter);
        ExpectToken(p, LuaTokenKind.TkName);
        ExpectToken(p, LuaTokenKind.TkIn);
        ParseType(p);
        p.Complete(param);
        if (p.CurrentToken == LuaTokenKind.TkDocAs)
        {
            p.Bump();
            ParseType(p);
        }

        ExpectToken(p, LuaTokenKind.TkRightBracket);
        p.Complete(key);

        if (p.CurrentToken is LuaTokenKind.TkPlus or LuaTokenKind.TkMinus)
        {
            p.Bump();
            ExpectToken(p, LuaTokenKind.TkDocQuestion);
        }
        else if (p.CurrentToken == LuaTokenKind.TkDocQuestion)
        {
            p.Bump();
        }

        ExpectToken(p, LuaTokenKind.TkColon);
        ParseType(p);
        if (p.CurrentToken == LuaTokenKind.TkSemicolon)
        {
            p.Bump();
        }
        else if (p.CurrentToken != LuaTokenKind.TkRightBrace)
        {
            ExpectToken(p, LuaTokenKind.TkSemicolon);
        }

        ExpectToken(p, LuaTokenKind.TkRightBrace);
        p.State = LuaDocParserState.Normal;
        return p.Complete(m);
    }

    private static void ParseTypedField(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.DocObjectField);
        switch (p.CurrentToken)
        {
            case LuaTokenKind.TkName:
                p.Bump();
                IfTokenBump(p, LuaTokenKind.TkDocQuestion);
                break;
            case LuaTokenKind.TkLeftBracket:
                p.Bump();
                ParseType(p);
                ExpectToken(p, LuaTokenKind.TkRightBracket);
                IfTokenBump(p, LuaTokenKind.TkDocQuestion);
                break;
            default:
                throw new DocParseException("expect name or [<number>] or [<string>]", p.CurrentTokenRange);
        }

        if (p.CurrentToken == LuaTokenKind.TkColon)
        {
            p.Bump();
            p.ObjectFieldDepth++;
            try { ParseType(p); }
            finally { p.ObjectFieldDepth--; }
        }

        p.Complete(m);
    }

    private static CompleteMarker ParseTupleType(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.TypeTuple);
        p.Bump();
        if (p.CurrentToken != LuaTokenKind.TkRightBracket)
        {
            ParseType(p);
            while (p.CurrentToken == LuaTokenKind.TkComma)
            {
                p.Bump();
                ParseType(p);
            }
        }

        ExpectToken(p, LuaTokenKind.TkRightBracket);
        return p.Complete(m);
    }

    private static CompleteMarker ParseParenType(LuaDocParser p)
    {
        p.Bump();
        var cm = ParseType(p);
        ExpectToken(p, LuaTokenKind.TkRightParen);
        return cm;
    }

    private static CompleteMarker ParseLiteralType(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.TypeLiteral);
        p.Bump();
        return p.Complete(m);
    }

    private static CompleteMarker ParseNameOrFunType(LuaDocParser p) =>
        p.CurrentTokenText is "fun" or "async" or "sync" ? ParseFunType(p) : ParseNameType(p);

    private static CompleteMarker ParseFunType(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.TypeFun);
        if (p.CurrentTokenText is "async" or "sync")
        {
            p.Bump();
        }

        if (p.CurrentTokenText != "fun")
        {
            throw new DocParseException("expect fun", p.CurrentTokenRange);
        }

        p.Bump();
        if (p.CurrentToken == LuaTokenKind.TkLt)
        {
            ParseGenericDeclList(p, allowAngleBrackets: true);
        }

        ExpectToken(p, LuaTokenKind.TkLeftParen);
        if (p.CurrentToken != LuaTokenKind.TkRightParen)
        {
            ParseTypedParam(p);
            while (p.CurrentToken == LuaTokenKind.TkComma)
            {
                p.Bump();
                ParseTypedParam(p);
            }
        }

        ExpectToken(p, LuaTokenKind.TkRightParen);
        if (p.CurrentToken == LuaTokenKind.TkColon)
        {
            p.Bump();
            ParseFunReturnList(p);
        }

        return p.Complete(m);
    }

    private static void ParseFunReturnList(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.DocTypeList);
        var parseParen = false;
        if (p.CurrentToken == LuaTokenKind.TkLeftParen)
        {
            p.Bump();
            parseParen = true;
        }

        bool NextField()
        {
            if (parseParen || p.ObjectFieldDepth == 0) return false;
            var lexer = p.Lexer.Clone();
            LuaTokenKind Next()
            {
                LuaTokenKind token;
                do { token=lexer.Lex(); } while (token == LuaTokenKind.TkWhitespace);
                return token;
            }
            var first=Next();
            if (first == LuaTokenKind.TkRightBrace) return true;
            if (first == LuaTokenKind.TkLeftBracket)
            {
                int depth=1;
                while (depth>0)
                {
                    var part=Next();
                    if (part == LuaTokenKind.TkEof) return false;
                    if (part == LuaTokenKind.TkLeftBracket) depth++;
                    if (part == LuaTokenKind.TkRightBracket) depth--;
                }
            }
            else if (first != LuaTokenKind.TkName) return false;
            var separator=Next();
            if (separator == LuaTokenKind.TkDocQuestion) separator=Next();
            return separator == LuaTokenKind.TkColon;
        }
        ParseFunReturnType(p);
        while (p.CurrentToken == LuaTokenKind.TkComma && !NextField())
        {
            p.Bump();
            ParseFunReturnType(p);
        }

        if (parseParen)
        {
            ExpectToken(p, LuaTokenKind.TkRightParen);
        }

        p.Complete(m);
    }

    private static void ParseFunReturnType(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.DocNamedReturnType);
        if (p.CurrentToken == LuaTokenKind.TkDots)
        {
            p.Bump();
            p.Complete(m);
            return;
        }

        var cm = ParseType(p);
        if (cm.Kind == LuaSyntaxKind.TypeName && p.CurrentToken == LuaTokenKind.TkColon)
        {
            p.Bump();
            ParseType(p);
        }

        p.Complete(m);
    }

    private static void ParseTypedParam(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.DocTypedParameter);
        if (p.CurrentToken is LuaTokenKind.TkName or LuaTokenKind.TkDots)
        {
            p.Bump();
            IfTokenBump(p, LuaTokenKind.TkDocQuestion);
        }
        else
        {
            throw new DocParseException("expect name or ...", p.CurrentTokenRange);
        }

        if (p.CurrentToken == LuaTokenKind.TkColon)
        {
            p.Bump();
            ParseType(p);
        }

        p.Complete(m);
    }

    private static CompleteMarker ParseNameType(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.TypeName);
        p.Bump();
        return p.Complete(m);
    }

    private static CompleteMarker ParseInferType(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.TypeInfer);
        p.SetCurrentTokenKind(LuaTokenKind.TkDocInfer);
        p.Bump();
        var param = p.Mark(LuaSyntaxKind.DocGenericParameter);
        ExpectToken(p, LuaTokenKind.TkName);
        p.Complete(param);
        return p.Complete(m);
    }

    private static CompleteMarker ParseStringTemplateType(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.TypeStringTemplate);
        p.Bump();
        return p.Complete(m);
    }

    private static CompleteMarker ParseVarargType(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.TypeName);
        p.Bump();
        ParseNameType(p);
        return p.Complete(m);
    }

    private static CompleteMarker ParseSuffixedType(LuaDocParser p, CompleteMarker cm)
    {
        var onlyContinueArray = false;
        while (true)
        {
            switch (p.CurrentToken)
            {
                case LuaTokenKind.TkLeftBracket:
                {
                    var m = p.Precede(cm, LuaSyntaxKind.TypeArray);
                    p.Bump();
                    if (p.CurrentToken is LuaTokenKind.TkString or LuaTokenKind.TkInt or LuaTokenKind.TkName)
                    {
                        p.SetKind(m, LuaSyntaxKind.TypeIndexAccess);
                        ParseType(p);
                    }

                    ExpectToken(p, LuaTokenKind.TkRightBracket);
                    cm = p.Complete(m);
                    onlyContinueArray = true;
                    continue;
                }
                case LuaTokenKind.TkLt:
                    if (onlyContinueArray || cm.Kind != LuaSyntaxKind.TypeName)
                    {
                        return cm;
                    }

                    var g = p.Precede(cm, LuaSyntaxKind.TypeGeneric);
                    p.Bump();
                    ParseTypeList(p);
                    ExpectToken(p, LuaTokenKind.TkGt);
                    cm = p.Complete(g);
                    continue;
                case LuaTokenKind.TkDots:
                    if (onlyContinueArray || cm.Kind != LuaSyntaxKind.TypeName)
                    {
                        return cm;
                    }

                    var v = p.Precede(cm, LuaSyntaxKind.TypeVariadic);
                    p.Bump();
                    return p.Complete(v);
                default:
                    return cm;
            }
        }
    }

    private static CompleteMarker ParseMultiLineUnionType(LuaDocParser p)
    {
        var m = p.Mark(LuaSyntaxKind.TypeMultiLineUnion);
        while (p.CurrentToken == LuaTokenKind.TkDocContinueOr)
        {
            p.Bump();
            var field = p.Mark(LuaSyntaxKind.DocOneLineField);
            ParseSubType(p, 1);
            if (p.CurrentToken != LuaTokenKind.TkDocContinueOr)
            {
                p.SetLexerState(LuaDocLexerState.Description);
                ParseDescription(p);
                p.SetLexerState(LuaDocLexerState.Normal);
            }

            p.Complete(field);
        }

        return p.Complete(m);
    }

    private static CompleteMarker ParseConstructorType(LuaDocParser p)
    {
        var newRange = p.CurrentTokenRange;
        ExpectToken(p, LuaTokenKind.TkDocNew);
        var cm = ParseSubType(p, 0);
        if (cm.Kind != LuaSyntaxKind.TypeFun)
        {
            throw new DocParseException("new keyword must be followed by function type", newRange);
        }

        return cm;
    }

    private sealed class DocParseException(string message, SourceRange range) : Exception(message)
    {
        public SourceRange Range { get; } = range;
    }
}
