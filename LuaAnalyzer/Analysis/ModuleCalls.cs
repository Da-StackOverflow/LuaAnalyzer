using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private readonly Dictionary<int,int> _literalExports = [];
    private bool _collectExportMethods;
    private State _moduleExit;
    private readonly Dictionary<LuaSyntaxTree, SemanticBuilder> _imports = [];

    private static void ImportBinding(State source, State dest, Symbol symbol)
    {
        dest[symbol] = source.GetValueOrDefault(symbol, symbol.Type);
        void Transfer<T>(Dictionary<Symbol,T> from, Dictionary<Symbol,T> to)
        {
            if (from.TryGetValue(symbol, out var value)) to[symbol] = value;
            else to.Remove(symbol);
        }
        Transfer(source.Functions, dest.Functions);
        Transfer(source.Tables, dest.Tables);
        dest.CopyChoices(source,symbol);
        Transfer(source.KnownConstants, dest.KnownConstants);
    }
    private readonly Dictionary<Symbol,int> _receivers = [];
    private Func<int,int,int> _foreignAllocation;
    private readonly Dictionary<(int Context,int Site,int Inner,int Offset),int> _foreignIds = [];
    private int _nextForeign = int.MinValue;

    private void ApplyImported(SyntaxNode call, State caller)
    {
        if (_workspace == null || _remainingCalls <= 0 || Operands(call).FirstOrDefault() is not { } callee) return;
        var member = callee.SyntaxKind == IndexExpr;
        var name = member ? Operands(callee).FirstOrDefault() : callee;
        if (name?.SyntaxKind != NameExpr ||
            VisibleDeclaration(name) is not { Type: ModuleType module } symbol || (caller.ContainsKey(symbol) && !_receivers.ContainsKey(symbol)) ||
            _workspace.FindModule(module.ModuleName)?.Model is not { } model || model.SyntaxTree == _tree ||
            call.FirstChild(CallArgList) is not { } list) return;
        var visited = new HashSet<LuaSyntaxTree> { _tree };
        SyntaxNode export;
        while (true)
        {
            if (!visited.Add(model.SyntaxTree)) return;
            var returns = model.SyntaxTree.Root.FirstChild(Block)?.ChildrenOfKind(ReturnStat).ToArray();
            if (returns?.Length != 1) return;
            export = Operands(returns[0]).FirstOrDefault();
            if (export == null) return;
            if (export.SyntaxKind != RequireCallExpr) break;
            if (SemanticModel.ReadRequireModule(export) is not { } next || _workspace.FindModule(next)?.Model is not { } forwarded) return;
            model = forwarded;
        }
        // Isolate flow caches, diagnostics and source offsets from both workspace models.
        if (!_imports.TryGetValue(model.SyntaxTree, out var foreign))
        {
            var ids = new Dictionary<(int,int),int>();
            foreign = new SemanticBuilder(model.SyntaxTree, _emmyrc) { _collectExportMethods = true };
            foreign._foreignAllocation = (context, site) =>
            {
                if (!ids.TryGetValue((context, site), out var id)) ids[(context, site)] = id = _nextForeign++;
                return id;
            };
            foreign.Build();
            _imports[model.SyntaxTree] = foreign;
        }
        int? exportedTable = null;
        if (member)
        {
            if (IndexKey(callee) is not { } key) return;
            var table = foreign._moduleExit;
            if (table == null) return;
            var id = foreign.TableIdentity(export, table);
            if (export.SyntaxKind == TableObjectExpr)
            {
                if (!foreign._literalExports.TryGetValue(export.Start, out var literal))
                {
                    foreign.InitializeTable(export, table, table);
                    foreign._literalExports[export.Start] = literal = foreign.Allocation(export.Start);
                }
                id = literal;
            }
            if (id == null || !table.Methods.TryGetValue((id.Value, key), out var method)) return;
            if (method.Signature?.ReceiverResult is (_, not null)) return;
            exportedTable = id;
            export = method.Node;
        }
        var target = foreign.FunctionValue(export, new State());
        if (target?.Node.FirstChild(Block) is not { } body) return;
        _remainingCalls--;
        var initial = foreign._moduleExit;
        if (initial == null) return;
        var locals = foreign._root.Symbols.Where(s => s.Kind == SymbolKind.Local && s.Syntax?.Parent?.SyntaxKind != LocalFuncStat).ToArray();
        if (!locals.Any(caller.ContainsKey))
            foreach (var (edge, child) in initial.Children) caller.Children[edge] = child;
        foreach (var local in locals)
            if (!caller.ContainsKey(local)) ImportBinding(initial, caller, local);
        var frame = new State(caller);
        var parameters = foreign._root.InnermostAt(target.Node.Start).Symbols.Where(s => s.Kind == SymbolKind.Param).OrderBy(s => s.Range.Start);
        var args = Operands(list).ToArray();
        if (member && callee.FirstToken(LuaTokenKind.TkColon) != null)
        {
            var receiver = exportedTable.Value;
            var previous = caller.Tables.FirstOrDefault(pair => pair.Value == receiver).Key;
            var shape = previous != null && caller[previous] is ObjectType current ? current : module.ExportType;
            _receivers[symbol] = receiver;
            caller.Tables[symbol] = frame.Tables[symbol] = receiver;
            caller[symbol] = frame[symbol] = shape;
            args = [name, ..args];
        }
        int i = 0;
        foreach (var p in parameters)
        {
            var arg = args.ElementAtOrDefault(i++);
            frame[p] = arg == null ? LuaType.Nil : InferExpr(arg, _root.InnermostAt(arg.Start));
            if (arg?.SyntaxKind is TableObjectExpr or TableArrayExpr or TableEmptyExpr)
            {
                frame.Tables[p] = Allocation(arg.Start);
                frame[p] = InitializeTable(arg, frame, caller);
            }
            else if (TableIdentity(arg, caller) is int id)
            {
                frame.Tables[p] = id;
                frame[p] = Shape(caller, id);
            }
            else BindChoice(frame,p,caller,arg);
            if (KnownKey(arg) is { } key) frame.KnownConstants[p] = key;
        }
        foreign._foreignAllocation = (inner, offset) =>
        {
            var key = (_context, call.Start, inner, offset);
            if (!_foreignIds.TryGetValue(key, out var id)) _foreignIds[key] = id = _nextForeign++;
            return id;
        };
        foreign._flowReads = [];
        foreign._keyReads = [];
        var exits = new Dictionary<Point,(LuaType Type,int? Child)[]>();
        var decisions = new Dictionary<Point,Dictionary<int,ReturnedChoice>>();
        _returnedChoices.Remove((_context,call.Range));
        var output = foreign.AnalyzeBlock(body, frame, true, (point, edge) =>
            exits[point] = foreign.CaptureReturns(point.Statement, edge, target.Node, [],decisions[point] = []));
        if (output == null) return;
        foreach (var s in caller.Tables.Keys.Union(caller.TableChoices.Keys).ToArray())
        {
            if (output.TryGetValue(s, out var shape)) caller[s] = shape;
            caller.CopyChoices(output,s);
        }
        foreach (var local in locals) ImportBinding(output, caller, local);
        caller.Children.Clear();
        foreach (var (slot,child) in output.Children) caller.Children[slot] = child;
        if (target.Signature is not { Returns.Count: 0, Overloads.Count: 0 } signature || !exits.Values.Any(v => v.Length > 0)) return;
        var scope = _root.InnermostAt(call.Start);
        CheckCallArgs(call, Instantiate(signature,call,scope),scope);
        var results = MergeReturns(exits.Values.ToArray());
        MergeChoiceReturns(_context,call,results,exits,decisions);
        _unpacked[call.Range] = results;
        _sequenceResults[call.Range] = results[0];
    }
}
