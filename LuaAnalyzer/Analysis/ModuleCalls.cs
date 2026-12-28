using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

public sealed partial class SemanticBuilder
{
    private readonly Dictionary<int,int> _literalExports = [];
    private bool _collectExportMethods;
    private State _moduleExit;
    private readonly Dictionary<int,State> _moduleExits = [];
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
        Transfer(source.Rows, dest.Rows);
        Transfer(source.Protected, dest.Protected);
    }
    private readonly Dictionary<Symbol,int> _receivers = [];
    private Func<int,int,int> _foreignAllocation;
    private readonly Dictionary<(SemanticBuilder Owner,int Context,int Site,int Inner,int Offset),int> _foreignIds = [];
    private int _nextForeign = int.MinValue;

    private void ApplyImported(SyntaxNode call, State caller)
    {
        // Export snapshots resolve workspace types, but must not recursively build
        // another snapshot when two modules call into each other.
        if (_collectExportMethods || _workspace == null || _remainingCalls <= 0 ||
            Operands(call).FirstOrDefault() is not { } callee) return;
        var member = callee.SyntaxKind == IndexExpr;
        var name = member ? Operands(callee).FirstOrDefault() : callee;
        if (name?.SyntaxKind != NameExpr ||
            VisibleDeclaration(name) is not { Type: ModuleType module } symbol || (caller.ContainsKey(symbol) && !_receivers.ContainsKey(symbol)) ||
            _workspace.FindModule(module.ModuleName) is not { } entry ||
            RequireIndex.ForwardedOwner(_workspace, entry)?.Model is not { } model || model.SyntaxTree == _tree ||
            call.FirstChild(CallArgList) is not { } list) return;
        var visited = new HashSet<LuaSyntaxTree> { _tree };
        var pending = new Queue<SemanticModel>();
        pending.Enqueue(model);
        var returns = new List<(LuaSyntaxTree Tree,SyntaxNode Return)>();
        while (pending.TryDequeue(out var current))
        {
            if (!visited.Add(current.SyntaxTree) || current.SyntaxTree.Root.FirstChild(Block) is not { } chunk) continue;
            foreach (var ret in OwnReturns(chunk))
            {
                if (current.Builder.ReachableModuleReturns?.Contains(ret.Start) == false) continue;
                var expr = Operands(ret).FirstOrDefault();
                if (expr?.SyntaxKind == RequireCallExpr && !current.Builder.ShadowsRequire(expr) && SemanticModel.ReadRequireModule(expr) is { } next &&
                    _workspace.FindModule(next)?.Model is { } forwarded) pending.Enqueue(forwarded);
                else returns.Add((current.SyntaxTree,ret));
            }
        }
        if (returns.Count == 0) return;
        SemanticBuilder Import(LuaSyntaxTree tree)
        {
            if (_imports.TryGetValue(tree,out var foreign)) return foreign;
            var ids = new Dictionary<(int,int),int>();
            foreign = new SemanticBuilder(tree, _emmyrc) { _collectExportMethods = true };
            foreign._foreignAllocation = (context, site) =>
            {
                if (!ids.TryGetValue((context, site), out var id)) ids[(context, site)] = id = _nextForeign++;
                return id;
            };
            var path = _workspace.Files.FirstOrDefault(file => file.Model.SyntaxTree == tree)?.Path;
            foreign.Build(_workspace, _globals, path);
            return _imports[tree] = foreign;
        }
        var exits = new Dictionary<Point,(LuaType Type,int? Child)[]>();
        var decisions = new Dictionary<Point,Dictionary<int,ReturnedChoice>>();
        var paths = new List<State>();
        var complete = true;
        _returnedChoices.Remove((_context,call.Range));
        foreach (var (tree,ret) in returns)
        {
            var foreign = Import(tree);
            var branch = returns.Count == 1 ? caller : new State(caller);
            paths.Add(branch);
            if (Operands(ret).FirstOrDefault() is not { } expression ||
                !foreign._moduleExits.TryGetValue(ret.Start,out var initialState) ||
                !InvokeExport(foreign,expression,initialState,branch)) complete = false;
        }
        if (paths.Count > 1)
        {
            var merged = JoinPaths(paths);
            foreach (var s in merged.Keys) ImportBinding(merged,caller,s);
            caller.Children.Clear();
            foreach (var edge in merged.Children) caller.Children[edge.Key] = edge.Value;
        }
        if (!complete || !exits.Values.Any(v => v.Length > 0)) return;
        var results = MergeReturns(exits.Values.ToArray());
        MergeChoiceReturns(_context,call,results,exits,decisions);
        SaveEvaluatedReturns(_context, call, results, exits.Values);

        bool InvokeExport(SemanticBuilder foreign, SyntaxNode export, State initial, State caller)
        {
        if (_remainingCalls <= 0) return false;
        int? exportedTable = null;
        if (member)
        {
            if (IndexKey(callee) is not { } key) return false;
            var table = initial;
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
            if (id == null || !table.Methods.TryGetValue((id.Value, key), out var method)) return false;
            if (method.Signature?.ReceiverResult is (_, not null)) return false;
            exportedTable = id;
            export = method.Node;
        }
        var target = foreign.FunctionValue(export, initial);
        if (target?.Node.FirstChild(Block) is not { } body) return false;
        _remainingCalls--;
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
            if (arg == null && BindExpandedArgument(frame, p, args, i - 1)) continue;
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
            var key = (foreign, _context, call.Start, inner, offset);
            if (!_foreignIds.TryGetValue(key, out var id)) _foreignIds[key] = id = _nextForeign++;
            return id;
        };
        foreign._flowReads = [];
        foreign._keyReads = [];
        var output = foreign.AnalyzeBlock(body, frame, true, (point, edge) =>
            exits[point] = foreign.CaptureReturns(point.Statement, edge, target.Node, [],decisions[point] = []));
        if (output == null) return false;
        foreach (var s in caller.Tables.Keys.Union(caller.TableChoices.Keys).ToArray())
        {
            if (output.TryGetValue(s, out var shape)) caller[s] = shape;
            caller.CopyChoices(output,s);
        }
        foreach (var local in locals) ImportBinding(output, caller, local);
        caller.Children.Clear();
        foreach (var (slot,child) in output.Children) caller.Children[slot] = child;
        if (target.Signature is not { Returns.Count: 0, Overloads.Count: 0 } signature) return false;
        if (returns.Count == 1 && exits.Values.Any(v => v.Length > 0))
        {
            var scope = _root.InnermostAt(call.Start);
            CheckCallArgs(call, Instantiate(signature,call,scope),scope);
        }
        return true;
        }
    }
}
