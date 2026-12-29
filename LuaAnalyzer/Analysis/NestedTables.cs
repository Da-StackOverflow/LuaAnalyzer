using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private int? TableIdentity(SyntaxNode expr, State state)
    {
        if (expr?.SyntaxKind is BinaryExpr or UnaryExpr or ParenExpr && _sequenceResults.TryGetValue(expr.Range,out var operation)) return operation.Child;
        if (expr?.SyntaxKind == NameExpr && VisibleDeclaration(expr) is { } symbol &&
            state.Tables.TryGetValue(symbol, out var id)) return id;
        if (expr?.SyntaxKind==IndexExpr && state.Children.Count>0)
        {
            var path=new Stack<object>();
            while(expr?.SyntaxKind==IndexExpr)
            {
                if(IndexKey(expr) is not {} key) return null;
                path.Push(key);
                expr=Operands(expr).FirstOrDefault();
            }
            if(TableIdentity(expr,state) is not int parent) return null;
            while(path.TryPop(out var key))
            {
                if(!state.Children.TryGetValue((parent,key),out var child)) return null;
                parent=child;
            }
            return parent;
        }
        return null;
    }

    private LuaType TableValue(SyntaxNode expr, State state, State input, int parent, object key)
    {
        var slot = (parent, key);
        if (FunctionValue(expr, input) is { } method) state.Methods[slot] = method;
        else state.Methods.Remove(slot);
        state.Children.Remove(slot);
        if (expr.SyntaxKind is TableObjectExpr or TableArrayExpr or TableEmptyExpr)
        {
            state.Children[slot] = Allocation(expr.Start);
            return expr.SyntaxKind == TableEmptyExpr ? new ObjectType([]) : InitializeTable(expr, state, input);
        }
        var identity = expr.SyntaxKind == CallExpr && _sequenceResults.TryGetValue(expr.Range, out var result)
            ? result.Child : TableIdentity(expr, input);
        if (identity is int child)
        {
            // Do not expand a recursive table into an unbounded structural type.
            if (Reaches(state, child, parent)) return LuaType.Table;
            state.Children[slot] = child;
        }
        return InferExpr(expr, _root.InnermostAt(expr.Start));
    }

    private static bool Reaches(State state, int child, int parent)
    {
        var pending = new Stack<int>();
        var seen = new HashSet<int>();
        pending.Push(child);
        while (pending.TryPop(out var current))
        {
            if (current == parent) return true;
            if (!seen.Add(current)) continue;
            foreach (var (edge, target) in state.Children)
                if (edge.Parent == current) pending.Push(target);
        }
        return false;
    }

    private LuaType InitializeTable(SyntaxNode expr, State state, State input)
    {
        var fields = new Dictionary<object, ObjectField>();
        long next = 1;
        var entries = expr.ChildNodes().Where(n => n.SyntaxKind is TableFieldValue or TableFieldAssign).ToArray();
        foreach (var entry in entries)
        {
            var parts = Operands(entry).ToArray();
            if (parts.LastOrDefault() is not { } value) continue;
            object key;
            if (entry.SyntaxKind == TableFieldValue) key = next++;
            else if (KeyToken(entry) is { } token)
            {
                key = token.TokenKind == LuaTokenKind.TkName ? token.Text : LiteralKey(parts[0]);
                RecordFieldSite(Allocation(expr.Start), token, entry, true);
            }
            else key = parts.Length == 2 ? LiteralKey(parts[0]) : null;
            if (key is not (string or long or bool))
            {
                if(parts.Length==2 && parts[0].SyntaxKind==NameExpr)
                {
                    var domain=BranchValue(parts[0],input);
                    if(domain.Equals(LuaType.String) || domain.Equals(LuaType.Integer) || domain.Equals(LuaType.Boolean))
                        fields[entry.Range]=new ObjectField(null,BranchValue(value,input),keyType:domain);
                }
                continue;
            }
            var fieldType = TableValue(value, state, input, Allocation(expr.Start), key);
            fields[key] = new ObjectField(key as string, fieldType, keyType: key is long or bool ? new LiteralType(key) : null)
                { Constant = LiteralKey(value) };
            // Only an unparenthesized call in the final list field expands.
            if (entry != entries[^1] || entry.SyntaxKind != TableFieldValue || value.SyntaxKind != CallExpr ||
                Operands(value).FirstOrDefault() is not { } callee) continue;
            var scope = _root.InnermostAt(value.Start);
            if (UnwrapModule(InferExpr(callee, scope)) is not FunctionType fn) continue;
            foreach (var type in Instantiate(fn, value, scope).Returns.Skip(1))
            {
                if (type is VariadicType) break;
                state.Children.Remove((Allocation(expr.Start), next));
                fields[next] = ExactField(next, type);
                next++;
            }
        }
        return fields.Count == 0 ? LuaType.Table : new ObjectType(fields.Values.ToArray());
    }

    private static LuaType Shape(State state, int id)
    {
        foreach (var (symbol, table) in state.Tables)
            if (table == id) return state.GetValueOrDefault(symbol, symbol.Type);
        foreach (var (edge, child) in state.Children)
            if (child == id && Shape(state, edge.Parent) is ObjectType obj &&
                obj.Fields.FirstOrDefault(f => Equals(FieldKey(f), edge.Key)) is { } field) return field.ValueType;
        return LuaType.Table;
    }

    private static void SetShape(State state, int id, LuaType value)
    {
        foreach (var (symbol, table) in state.Tables)
            if (table == id) state[symbol] = value;
        foreach (var (edge, child) in state.Children)
            if (child == id && Shape(state, edge.Parent) is ObjectType parent)
                SetShape(state, edge.Parent, WriteField(parent, edge.Key, value));
    }
}
