using LuaAnalyzer.Parser;

namespace LuaAnalyzer.Analysis;

public static class DocTypeBinder
{
    public static LuaType Bind(SyntaxNode node)
    {
        if (node is null)
        {
            return LuaType.Unknown;
        }

        return node.SyntaxKind switch
        {
            LuaSyntaxKind.TypeName => BindName(node),
            LuaSyntaxKind.TypeLiteral => BindLiteral(node),
            LuaSyntaxKind.TypeBinary => BindBinary(node),
            LuaSyntaxKind.TypeUnary => BindUnary(node),
            LuaSyntaxKind.TypeNullable => new NullableType(Bind(FirstTypeChild(node))),
            LuaSyntaxKind.TypeArray => new ArrayType(Bind(FirstTypeChild(node))),
            LuaSyntaxKind.TypeVariadic => new VariadicType(Bind(FirstTypeChild(node))),
            LuaSyntaxKind.TypeGeneric => BindGeneric(node),
            LuaSyntaxKind.TypeTuple => new TupleType(TypeChildren(node).Select(Bind).ToArray()),
            LuaSyntaxKind.TypeObject => BindObject(node),
            LuaSyntaxKind.TypeFun => BindFun(node),
            LuaSyntaxKind.TypeStringTemplate => LuaType.String,
            LuaSyntaxKind.TypeMultiLineUnion => BindMultiLineUnion(node),
            LuaSyntaxKind.DocTypeList => LuaType.UnionOf(TypeChildren(node).Select(Bind).ToArray()),
            LuaSyntaxKind.TypeIndexAccess => Bind(FirstTypeChild(node)),
            LuaSyntaxKind.TypeMapped => LuaType.Table,
            LuaSyntaxKind.TypeConditional => Bind(FirstTypeChild(node)),
            LuaSyntaxKind.TypeInfer => LuaType.Unknown,
            _ => Bind(FirstTypeChild(node)),
        };
    }

    private static LuaType BindName(SyntaxNode node)
    {
        var name = node.NameText();
        return name is null ? LuaType.Unknown : LuaType.Named(name);
    }

    private static LuaType BindLiteral(SyntaxNode node)
    {
        foreach (var token in node.ChildTokens())
        {
            switch (token.TokenKind)
            {
                case LuaTokenKind.TkTrue:
                    return LuaType.True;
                case LuaTokenKind.TkFalse:
                    return LuaType.False;
                case LuaTokenKind.TkNil:
                    return LuaType.Nil;
                case LuaTokenKind.TkInt:
                    return long.TryParse(token.Text, out var i)
                        ? new LiteralType(i)
                        : LuaType.Integer;
                case LuaTokenKind.TkString:
                    return new LiteralType(Unquote(token.Text));
                case LuaTokenKind.TkDocQuestion:
                    return LuaType.Nil;
            }
        }

        return LuaType.Unknown;
    }

    private static LuaType BindBinary(SyntaxNode node)
    {
        var types = TypeChildren(node).Select(Bind).ToArray();
        if (node.FirstToken(LuaTokenKind.TkDocAnd) is not null)
        {
            return LuaType.IntersectionOf(types);
        }

        return LuaType.UnionOf(types);
    }

    private static LuaType BindUnary(SyntaxNode node)
    {
        var inner = Bind(FirstTypeChild(node));
        return node.FirstToken(LuaTokenKind.TkDocKeyOf) is not null
            ? new NamedType($"keyof {inner.DisplayName}")
            : inner;
    }

    private static LuaType BindGeneric(SyntaxNode node)
    {
        var typeChildren = TypeChildren(node).ToList();
        if (typeChildren.Count == 0)
        {
            return LuaType.Unknown;
        }

        var @base = Bind(typeChildren[0]);
        var argsNode = node.FirstChild(LuaSyntaxKind.DocTypeList);
        var args = argsNode is null
            ? typeChildren.Skip(1).Select(Bind).ToArray()
            : TypeChildren(argsNode).Select(Bind).ToArray();
        return new GenericType(@base, args);
    }

    private static LuaType BindObject(SyntaxNode node)
    {
        var fields = new List<ObjectField>();
        foreach (var field in node.ChildrenOfKind(LuaSyntaxKind.DocObjectField))
        {
            var optional = field.FirstToken(LuaTokenKind.TkDocQuestion) is not null;
            var name = field.FirstToken(LuaTokenKind.TkName)?.Text;
            var value = Bind(FirstTypeChild(field));
            if (name is not null)
            {
                fields.Add(new(name, value, optional));
            }
            else
            {
                var types = TypeChildren(field).ToArray();
                fields.Add(types.Length >= 2
                    ? new ObjectField(null, Bind(types[^1]), optional, Bind(types[0]))
                    : new ObjectField(null, value, optional, LuaType.Any));
            }
        }

        return new ObjectType(fields);
    }

    private static LuaType BindFun(SyntaxNode node)
    {
        var async = node.ChildTokens().Any(t => t.Text is "async");
        var parameters = new List<FunctionParam>();
        foreach (var param in node.DescendantsAndSelf().Where(n => n.SyntaxKind == LuaSyntaxKind.DocTypedParameter))
        {
            var vararg = param.FirstToken(LuaTokenKind.TkDots) is not null;
            var optional = param.FirstToken(LuaTokenKind.TkDocQuestion) is not null;
            var name = param.FirstToken(LuaTokenKind.TkName)?.Text;
            var type = Bind(FirstTypeChild(param));
            parameters.Add(new FunctionParam(name, type, optional, vararg));
        }

        var returns = new List<LuaType>();
        var returnList = node.FirstChild(LuaSyntaxKind.DocTypeList);
        if (returnList is not null)
        {
            foreach (var ret in returnList.ChildrenOfKind(LuaSyntaxKind.DocNamedReturnType))
            {
                var inner = FirstTypeChild(ret);
                if (inner is not null)
                {
                    returns.Add(Bind(inner));
                }
            }

            if (returns.Count == 0)
            {
                foreach (var t in TypeChildren(returnList))
                {
                    returns.Add(Bind(t));
                }
            }
        }

        return new FunctionType(parameters, returns, async);
    }

    private static LuaType BindMultiLineUnion(SyntaxNode node)
    {
        var types = node.ChildrenOfKind(LuaSyntaxKind.DocOneLineField)
            .Select(FirstTypeChild)
            .Select(Bind)
            .ToArray();
        return LuaType.UnionOf(types);
    }

    private static SyntaxNode FirstTypeChild(SyntaxNode node)
    {
        if (node is null)
        {
            return null;
        }

        foreach (var child in node.ChildNodes())
        {
            if (IsTypeNode(child.SyntaxKind))
            {
                return child;
            }
        }

        return null;
    }

    private static IEnumerable<SyntaxNode> TypeChildren(SyntaxNode node)
    {
        foreach (var child in node.ChildNodes())
        {
            if (IsTypeNode(child.SyntaxKind))
            {
                yield return child;
            }
        }
    }

    private static bool IsTypeNode(LuaSyntaxKind kind) => kind is
        LuaSyntaxKind.TypeName or LuaSyntaxKind.TypeLiteral or LuaSyntaxKind.TypeBinary
        or LuaSyntaxKind.TypeUnary or LuaSyntaxKind.TypeNullable or LuaSyntaxKind.TypeArray
        or LuaSyntaxKind.TypeVariadic or LuaSyntaxKind.TypeGeneric or LuaSyntaxKind.TypeTuple
        or LuaSyntaxKind.TypeObject or LuaSyntaxKind.TypeFun or LuaSyntaxKind.TypeStringTemplate
        or LuaSyntaxKind.TypeMultiLineUnion or LuaSyntaxKind.TypeIndexAccess
        or LuaSyntaxKind.TypeMapped or LuaSyntaxKind.TypeConditional or LuaSyntaxKind.TypeInfer
        or LuaSyntaxKind.DocTypeList;

    private static string Unquote(string text)
    {
        if (text.Length >= 2 && (text[0] == '"' || text[0] == '\''))
        {
            return text[1..^1];
        }

        return text;
    }
}
