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
        if (bound != null) _genericDefaultChecks[value.Range] = (name, bounds, defaults[name]);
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

    private readonly Dictionary<SourceRange, (string Name, Dictionary<string,LuaType> Bounds, LuaType Value)> _genericDefaultChecks = [];

    private void CheckClassBounds()
    {
        if (!_emmyrc.IsDiagnosticEnabled("generic-constraint-mismatch")) return;
        // Wait for the whole parameter list and all local declarations to be bound.
        foreach (var (range, check) in _genericDefaultChecks.ToArray())
        {
            var bound = check.Bounds[check.Name];
            if (!ValidGenericDefault(bound, check.Value, check.Bounds))
                ReportIssue("generic-constraint-mismatch", range, $"Default type for {check.Name} does not satisfy `{bound}`.");
        }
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
            // Bounds may refer to later slots, including omitted slots with defaults.
            var map = new Dictionary<string,LuaType>();
            var supplied = Math.Min(type.Args.Count, parameters.Count);
            for (int i = 0; i < supplied; i++) map[parameters[i]] = ResolveAlias(type.Args[i]);
            ClassMembers.FillGenericDefaults(parameters, cls?.GenericDefaults ?? alias.GenericDefaults, map);
            for (int i = 0; i < supplied; i++)
            {
                var key = parameters[i];
                var arg = map[key];
                if (bounds.TryGetValue(key, out var bound) && !bound.Equals(LuaType.Unknown))
                {
                    var expected = ResolveAlias(ClassMembers.Replace(bound, map));
                    if (expected is not KeyOfType && !SatisfiesBound(expected, arg) &&
                        (arg is not NamedType named || Hierarchy(named.Name).Any()))
                        ReportIssue("generic-constraint-mismatch", sites.ElementAtOrDefault(i)?.Range ?? node.Range,
                            $"Type '{arg}' does not satisfy constraint '{expected}' for {key}.");
                }
            }
        }
    }

    private static bool IsRest(FunctionParam p) => p.Vararg || p.Type is VariadicType;
    private bool RequiredParameter(FunctionParam p) => !IsRest(p) && !p.Optional && !MayBeNil(ResolveAlias(p.Type));
    private readonly record struct CallSlot(SyntaxNode Site, LuaType Type);

    // Only a bare call in the last argument position can supply extra parameters.
    // Reuse evaluated results so table identities and closure effects are not lost.
    private bool BindExpandedArgument(State frame, Symbol parameter, SyntaxNode[] args, int index)
    {
        if (args.Length == 0 || index < args.Length || args[^1].SyntaxKind is not (CallExpr or AssertCallExpr)) return false;
        var tail = args[^1];
        var slot = index - args.Length + 1;
        if (_unpacked.TryGetValue(tail.Range, out var values))
        {
            if (slot >= values.Length)
            {
                if (values.LastOrDefault().Type is not VariadicType rest) return false;
                frame[parameter] = rest.Inner;
                return true;
            }
            frame[parameter] = values[slot].Type is VariadicType item ? item.Inner : values[slot].Type;
            if (values[slot].Child is int child) frame.Tables[parameter] = child;
            BindChoice(frame, parameter, frame, tail, slot);
            if (_returnedFunctions.TryGetValue(tail.Range, out var functions) &&
                functions.TryGetValue(slot, out var target)) frame.Functions[parameter] = target;
            return true;
        }
        if (slot == 0 || Operands(tail).FirstOrDefault() is not { } callee) return false;
        var scope = _root.InnermostAt(tail.Start);
        var callable = InferExpr(callee, scope);
        if (callable.Equals(LuaType.Function))
        {
            // A bare function annotation has no known return arity.
            frame[parameter] = LuaType.Unknown;
            return true;
        }
        if (CallTarget(callable, callee) is not { } fn) return false;
        var expandedReturns=Instantiate(fn, tail, scope).Returns;
        frame[parameter] = slot>=expandedReturns.Count && fn.Params.LastOrDefault() is {Vararg:true,Type:NamedType scalar} && fn.TypeParameters.ContainsKey(scalar.Name) && fn.DeclaredReturns is [NamedType single] && single.Name==scalar.Name ? LuaType.Any : FunctionType.SlotAt(expandedReturns,slot);
        return true;
    }
    private CallSlot[] ArgumentSlots(SyntaxNode call, Scope scope, out bool open, bool retainTail = false)
    {
        open = false;
        var result = new List<CallSlot>();
        if (Operands(call).FirstOrDefault() is { SyntaxKind: IndexExpr } method &&
            method.FirstToken(TkColon) != null && Operands(method).FirstOrDefault() is { } receiver)
        {
            var receiverType=InferExpr(receiver,scope);
            if(receiverType.Equals(LuaType.Table) && ReceiverClassName(receiver) is {} className)
                receiverType=new NamedType(className);
            result.Add(new(receiver,receiverType));
        }
        var args = call.FirstChild(CallArgList) is { } list ? Operands(list).ToArray() : [];
        for (int i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (i == args.Length - 1)
            {
                if (arg.SyntaxKind == LiteralExpr && arg.FirstToken(TkDots) != null)
                {
                    open = true;
                    if (retainTail)
                    {
                        var element = InferExpr(arg, scope);
                        result.Add(new(arg, element is VariadicType ? element : new VariadicType(element)));
                    }
                    break;
                }
                if (arg.SyntaxKind == CallExpr && _unpacked.TryGetValue(arg.Range, out var expanded))
                {
                    foreach (var item in expanded)
                    {
                        if (item.Type is VariadicType)
                        {
                            open = true;
                            if (retainTail) result.Add(new(arg, item.Type));
                            break;
                        }
                        result.Add(new(arg, item.Type));
                    }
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
                            if (type is VariadicType)
                            {
                                open = true;
                                if (retainTail) result.Add(new(arg, type));
                                break;
                            }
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
