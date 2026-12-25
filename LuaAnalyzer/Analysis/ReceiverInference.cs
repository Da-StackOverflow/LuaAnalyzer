using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private MethodResult DescribeReceiverResult(SyntaxNode closure, List<FunctionParam> parameters)
    {
        if (closure?.FirstChild(Block) is not { } body || OwnReturns(body).ToArray() is not [var ret] ||
            ret.Parent?.Start != body.Start || Operands(ret).ToArray() is not [var result]) return null;
        var steps = body.ChildNodes().Where(n => n.Start < ret.Start && n.SyntaxKind != Comment).ToArray();
        if (steps.Length > 0) return DescribeConstruction(steps, result, parameters);
        if (result.SyntaxKind == IndexExpr && Operands(result).FirstOrDefault() is { SyntaxKind: NameExpr } receiver &&
            receiver.NameText() == "self" && ExportKey(result) is { } field)
            return new(SemanticModel.UnquoteLuaString(field.Text), null);
        if (result.SyntaxKind != SetmetatableCallExpr || result.FirstChild(CallArgList) is not { } args ||
            Operands(args).ToArray() is not [var table, var meta] || meta.SyntaxKind != NameExpr || meta.NameText() != "self" ||
            table.SyntaxKind is not (TableObjectExpr or TableEmptyExpr)) return null;
        return ConstructionFields(table, parameters, []);
    }

    private MethodResult ConstructionFields(SyntaxNode table, List<FunctionParam> parameters, List<(string Key, SyntaxNode Value)> writes)
    {
        var fields = new Dictionary<string,(int,LuaType)>();
        void Store(string key, SyntaxNode value)
        {
            var slot = value.SyntaxKind == NameExpr ? parameters.FindIndex(p => p.Name == value.NameText()) : -1;
            fields[SemanticModel.UnquoteLuaString(key)] = (slot, value.SyntaxKind == LiteralExpr ? InferExpr(value, _root) : LuaType.Unknown);
        }
        foreach (var entry in table.ChildrenOfKind(TableFieldAssign))
            if (KeyToken(entry) is { } key && Operands(entry).LastOrDefault() is { } value) Store(key.Text, value);
        foreach (var (key, value) in writes) Store(key, value);
        return new(null, fields);
    }

    private MethodResult DescribeConstruction(SyntaxNode[] steps, SyntaxNode result, List<FunctionParam> parameters)
    {
        // Restrict substitution to a straight-line block with one stable local binding.
        if (steps[0].SyntaxKind != LocalStat || steps[0].ChildrenOfKind(LocalName).ToArray() is not [var local] ||
            CollectAssignValues(steps[0]) is not [var initial]) return null;
        var name = local.NameText();
        if (name == null || parameters.Any(p => p.Name == name || p.Name is "setmetatable" or "rawset")) return null;
        bool Instance(SyntaxNode n) => n?.SyntaxKind == NameExpr && n.NameText() == name;
        SyntaxNode Attach(SyntaxNode n) => n?.SyntaxKind == SetmetatableCallExpr && n.FirstChild(CallArgList) is { } args &&
            Operands(args).ToArray() is [var obj, var meta] && meta.SyntaxKind == NameExpr && meta.NameText() == "self" ? obj : null;
        var attached = Attach(initial);
        var table = attached ?? initial;
        if (table.SyntaxKind is not (TableObjectExpr or TableEmptyExpr)) return null;
        var writes = new List<(string, SyntaxNode)>();
        foreach (var step in steps.Skip(1))
        {
            if (step.SyntaxKind == AssignStat)
            {
                var targets = Operands(step).TakeWhile(n => n.Start < step.FirstToken(LuaTokenKind.TkAssign)?.Start).ToArray();
                var values = CollectAssignValues(step);
                if (values.Count != targets.Length) return null;
                foreach (var (target, value) in targets.Zip(values))
                {
                    if (target.SyntaxKind != IndexExpr || !Instance(Operands(target).FirstOrDefault()) || ExportKey(target) is not { } key) return null;
                    writes.Add((key.Text, value));
                }
                continue;
            }
            if (step.SyntaxKind != CallExprStat) return null;
            if (Instance(Attach(step.FirstChild(SetmetatableCallExpr)))) { attached = table; continue; }
            var call = step.FirstChild(CallExpr);
            if (call?.FirstChild(NameExpr)?.NameText() != "rawset" || call.FirstChild(CallArgList) is not { } args ||
                Operands(args).ToArray() is not [var obj, var literal, var rhs] || !Instance(obj) ||
                literal.FirstToken(LuaTokenKind.TkString) is not { } token) return null;
            writes.Add((token.Text, rhs));
        }
        if (!(Instance(result) && attached != null) && !Instance(Attach(result))) return null;
        return ConstructionFields(table, parameters, writes);
    }

    private LuaType ReceiverReturn(MethodResult plan, SyntaxNode call, Scope scope)
    {
        var slots = ArgumentSlots(call, scope, out _);
        if (slots.Length == 0) return LuaType.Unknown;
        var source = slots[0].Site;
        var receiver = UnwrapModule(slots[0].Type) as ObjectType;
        if (receiver == null && source.SyntaxKind == NameExpr) receiver = LocalExport(source, call.Start) as ObjectType;
        if (plan.ReadField != null)
            return receiver?.Fields.FirstOrDefault(f => f.Name == plan.ReadField)?.ValueType ?? LuaType.Unknown;
        var fields = new Dictionary<string,ObjectField>();
        foreach (var (name, binding) in plan.Fields)
            fields[name] = new(name, binding.Slot < 0 ? binding.Constant : binding.Slot < slots.Length ? slots[binding.Slot].Type : LuaType.Nil);
        var keys = fields.Keys.ToHashSet();
        var index = receiver?.Fields.FirstOrDefault(f => f.Name == "__index");
        var prototype = index?.ValueType as ObjectType;
        if (receiver?.IndexesSelf == true) prototype = receiver;
        if (prototype != null)
            foreach (var f in prototype.Fields) if (f.Name != null) fields.TryAdd(f.Name, f);
        return new ObjectType(fields.Values.ToArray()) { OwnKeys = keys, Metatable = receiver };
    }
}
