using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using static LuaAnalyzer.Parser.LuaTokenKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private void BindGenericSlot(SyntaxNode param, string name, Dictionary<string,LuaType> bounds, Dictionary<string,LuaType> defaults)
    {
        var split = param.FirstToken(TkDocMatch)?.Start ?? int.MaxValue;
        var bound = param.ChildNodes().FirstOrDefault(n => n.Start < split);
        bounds[name] = bound == null ? LuaType.Unknown : DocTypeBinder.Bind(bound);
        if (param.ChildNodes().FirstOrDefault(n => n.Start > split) is not { } value) return;
        defaults[name] = DocTypeBinder.Bind(value);
        if (bound != null && !ValidGenericDefault(bounds[name],defaults[name],bounds))
            ReportIssue("generic-constraint-mismatch", value.Range, $"Default type for {name} does not satisfy `{bounds[name]}`.");
    }

    private bool ValidGenericDefault(LuaType target,LuaType value,Dictionary<string,LuaType> bounds)
    {
        // An earlier parameter is rigid: its upper bound is not its actual type.
        var seen = new HashSet<string>();
        while (value is NamedType slot && bounds.TryGetValue(slot.Name,out var upper))
        {
            if (target.Equals(value)) return true;
            if (!seen.Add(slot.Name)) return true;
            value=upper;
        }
        if (target is NamedType required && bounds.ContainsKey(required.Name))
            return value.Equals(LuaType.Unknown) || value.Equals(LuaType.Any);
        if (target is KeyOfType keys)
        {
            if (target.Equals(value)) return true;
            // Only the upper bound guarantees fields across all legal instantiations.
            var guaranteed = ResolveAlias(ClassMembers.Replace(keys,bounds));
            return guaranteed is KeyOfType || SatisfiesBound(guaranteed,ResolveAlias(value));
        }
        if (target is ArrayType a && value is ArrayType b)
            return ValidGenericDefault(a.Element,b.Element,bounds);
        // Unresolved external declarations are checked once workspace types are available.
        if (target is NamedType parent && !Hierarchy(parent.Name).Any() ||
            value is NamedType child && !Hierarchy(child.Name).Any()) return true;
        return SatisfiesBound(target,value);
    }

    private void CheckClassBounds()
    {
        if (!_emmyrc.IsDiagnosticEnabled("generic-constraint-mismatch")) return;
        foreach (var node in _tree.Root.DescendantsAndSelf().Where(n => n.SyntaxKind == TypeGeneric))
        {
            if (DocTypeBinder.Bind(node) is not GenericType type) continue;
            var name = ClassMembers.Name(type);
            var cls = _globals?.FindClass(name) ?? _classByName.GetValueOrDefault(name);
            var alias = FindTypeAlias(name);
            var parameters = cls?.Generics ?? alias?.Generics;
            var bounds = cls?.GenericBounds ?? alias?.GenericBounds;
            if (parameters == null) continue;
            var sites = node.FirstChild(DocTypeList)?.ChildNodes().ToArray() ?? node.ChildNodes().Skip(1).ToArray();
            var map = new Dictionary<string,LuaType>();
            for (int i = 0; i < Math.Min(type.Args.Count, parameters.Count); i++)
            {
                var key = parameters[i];
                var arg = ResolveAlias(type.Args[i]);
                if (bounds.TryGetValue(key, out var bound) && !bound.Equals(LuaType.Unknown))
                {
                    var expected = ResolveAlias(ClassMembers.Replace(bound, map));
                    if (expected is not KeyOfType && !SatisfiesBound(expected, arg) &&
                        (arg is not NamedType named || Hierarchy(named.Name).Any()))
                        ReportIssue("generic-constraint-mismatch", sites.ElementAtOrDefault(i)?.Range ?? node.Range,
                            $"Type '{arg}' does not satisfy constraint '{expected}' for {key}.");
                }
                map[key] = arg;
            }
        }
    }

    private static bool IsRest(FunctionParam p) => p.Vararg || p.Type is VariadicType;
    private bool RequiredParameter(FunctionParam p) => !IsRest(p) && !p.Optional && !MayBeNil(ResolveAlias(p.Type));
    private readonly record struct CallSlot(SyntaxNode Site, LuaType Type);
    private CallSlot[] ArgumentSlots(SyntaxNode call, Scope scope, out bool open)
    {
        open = false;
        var result = new List<CallSlot>();
        if (Operands(call).FirstOrDefault() is { SyntaxKind: IndexExpr } method &&
            method.FirstToken(TkColon) != null && Operands(method).FirstOrDefault() is { } receiver)
            result.Add(new(receiver, InferExpr(receiver, scope)));
        var args = call.FirstChild(CallArgList) is { } list ? Operands(list).ToArray() : [];
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (i == args.Length - 1)
            {
                if (arg.SyntaxKind == LiteralExpr && arg.FirstToken(TkDots) != null) { open = true; break; }
                if (arg.SyntaxKind == CallExpr && _unpacked.TryGetValue(arg.Range, out var expanded))
                {
                    foreach (var item in expanded) result.Add(new(arg, item.Type));
                    break;
                }
                if (arg.SyntaxKind == CallExpr && Operands(arg).FirstOrDefault() is { } callee &&
                    CallTarget(InferExpr(callee, scope),callee) is { } fn)
                {
                    var signature = Instantiate(fn, arg, scope);
                    if (signature.Returns.Count > 0)
                    {
                        foreach (var type in signature.Returns)
                        {
                            if (type is VariadicType) { open = true; break; }
                            result.Add(new(arg, type));
                        }
                        break;
                    }
                }
            }
            result.Add(new(arg, InferExpr(arg, scope)));
        }
        return result.ToArray();
    }
}
