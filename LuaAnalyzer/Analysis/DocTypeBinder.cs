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
            LuaSyntaxKind.TypeIndexAccess => new IndexedType(Bind(FirstTypeChild(node)), Bind(TypeChildren(node).Skip(1).FirstOrDefault())),
            LuaSyntaxKind.TypeMapped => BindMapped(node),
            LuaSyntaxKind.TypeConditional => TypeChildren(node).ToArray() is [var test,var yes,var no] &&
                TypeChildren(test).ToArray() is [var subject,var pattern]
                ? new ConditionalType(Bind(subject),Bind(pattern),Bind(yes),Bind(no)) { ConstructorPattern = test.FirstToken(LuaTokenKind.TkDocNew)!=null } : LuaType.Unknown,
            LuaSyntaxKind.TypeInfer => node.FirstChild(LuaSyntaxKind.DocGenericParameter)?.FirstToken(LuaTokenKind.TkName)?.Text is { } slot
                ? new InferSlot(slot) : LuaType.Unknown,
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
        if (types.Length==2 && node.ChildTokens().FirstOrDefault(t=>t.TokenKind is LuaTokenKind.TkPlus or LuaTokenKind.TkMinus) is {} op)
            return new TypeArithmetic(types[0],types[1],op.TokenKind==LuaTokenKind.TkMinus);
        if (node.FirstToken(LuaTokenKind.TkDocAnd) is not null)
        {
            return LuaType.IntersectionOf(types);
        }

        return LuaType.UnionOf(types);
    }

    private static LuaType BindUnary(SyntaxNode node)
    {
        var inner = Bind(FirstTypeChild(node));
        if (node.FirstToken(LuaTokenKind.TkMinus) != null && inner is LiteralType { Value: long number })
            return new LiteralType(-number);
        return node.FirstToken(LuaTokenKind.TkDocKeyOf) is not null
            ? new KeyOfType(inner)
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
        if (@base is NamedType { Name: "std.RawGet" } && args.Length == 2)
            return new IndexedType(args[0],args[1]);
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
                fields.Add(new(name, value, optional) { Definition=field.FirstToken(LuaTokenKind.TkName) });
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

    private static LuaType BindMapped(SyntaxNode node)
    {
        var key = node.FirstChild(LuaSyntaxKind.DocMappedKey);
        var param = key?.FirstChild(LuaSyntaxKind.DocGenericParameter);
        if (param?.FirstToken(LuaTokenKind.TkName)?.Text is not { } name) return LuaType.Unknown;
        var rename = FirstTypeChild(key);
        bool? optional = node.FirstToken(LuaTokenKind.TkDocQuestion) == null ? null :
            !node.ChildTokens().Any(t=>t.Start >= key.Range.End && t.Text == "-");
        return new MappedType(name,Bind(FirstTypeChild(param)),Bind(FirstTypeChild(node)),
            rename == null ? null : Bind(rename),optional,
            node.FirstToken(LuaTokenKind.TkDocReadonly) == null ? null :
                !node.ChildTokens().Any(t=>t.Start < key.Start && t.TokenKind == LuaTokenKind.TkMinus));
    }

    private static LuaType BindFun(SyntaxNode node)
    {
        var async = node.ChildTokens().Any(t => t.Text is "async");
        var parameters = new List<FunctionParam>();
        foreach (var param in node.ChildrenOfKind(LuaSyntaxKind.DocTypedParameter))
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
                var inner = TypeChildren(ret).LastOrDefault();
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

        var bounds = new Dictionary<string,LuaType>();
        var defaults = new Dictionary<string,LuaType>();
        if (node.FirstChild(LuaSyntaxKind.DocGenericDeclareList) is { } list)
            foreach (var slot in list.ChildrenOfKind(LuaSyntaxKind.DocGenericParameter))
            {
                if (slot.FirstToken(LuaTokenKind.TkName)?.Text is not { } name) continue;
                var split = slot.FirstToken(LuaTokenKind.TkDocMatch)?.Start ?? int.MaxValue;
                bounds[name] = Bind(TypeChildren(slot).FirstOrDefault(t=>t.Start < split));
                if (TypeChildren(slot).FirstOrDefault(t=>t.Start > split) is { } fallback)
                    defaults[name] = Bind(fallback);
            }
        var constants=node.FirstChild(LuaSyntaxKind.DocGenericDeclareList)?.ChildrenOfKind(LuaSyntaxKind.DocGenericParameter)
            .Where(p=>p.FirstToken(LuaTokenKind.TkDocConst)!=null).Select(p=>p.FirstToken(LuaTokenKind.TkName)?.Text).OfType<string>().ToHashSet();
        return new FunctionType(parameters, returns, async) { TypeParameters=bounds,GenericDefaults=defaults,ConstParameters=constants ?? [] };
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
