using LuaAnalyzer.Analysis;
using LuaAnalyzer.Lsp;
using LuaAnalyzer.Parser;

if (args.Length == 0)
{
    await new LspServer().RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput());
    return 0;
}

var dumpTokens = false;
var dumpTree = false;
var dumpSemantic = false;
string path = null;
string workspaceRoot = null;
var level = LuaLanguageLevel.Lua53;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--lsp":
            await new LspServer().RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput());
            return 0;
        case "--help" or "-h":
            PrintHelp();
            return 0;
        case "--dump-tokens":
            dumpTokens = true;
            break;
        case "--dump-tree":
            dumpTree = true;
            break;
        case "--dump-semantic":
            dumpSemantic = true;
            break;
        case "--workspace":
            if (i + 1 < args.Length)
            {
                workspaceRoot = args[++i];
            }

            break;
        case "--lua51":
            level = LuaLanguageLevel.Lua51;
            break;
        case "--lua52":
            level = LuaLanguageLevel.Lua52;
            break;
        case "--lua53":
            level = LuaLanguageLevel.Lua53;
            break;
        case "--lua54":
            level = LuaLanguageLevel.Lua54;
            break;
        case "--luajit":
            level = LuaLanguageLevel.LuaJit;
            break;
        default:
            if (args[i].StartsWith('-'))
            {
                Console.Error.WriteLine($"unknown option: {args[i]}");
                return 1;
            }
            path = args[i];
            break;
    }
}

if (path is null && workspaceRoot is null)
{
    PrintHelp();
    return 1;
}

var config = new ParserConfig(level);
var text = path is not null && File.Exists(path) ? File.ReadAllText(path) : "";
if (path is not null && !File.Exists(path) && workspaceRoot is null)
{
    Console.Error.WriteLine($"file not found: {path}");
    return 1;
}

if (path is not null && (dumpTokens || (!dumpTree && !dumpSemantic)))
{
    var errors = new List<LuaParseError>();
    var lexer = new LuaLexer(text, config.LexerConfig, errors);
    foreach (var token in lexer.Tokenize())
    {
        Console.WriteLine($"{token.Kind,-18} {token.Range}  {Quote(text.Substring(token.Range.Start, token.Range.Length))}");
    }

    foreach (var error in errors)
    {
        Console.Error.WriteLine(error);
    }
}

if (dumpTree && path is not null)
{
    var tree = LuaParser.Parse(text, config);
    Console.WriteLine(tree.Root.Dump(0));
    foreach (var error in tree.Errors)
    {
        Console.Error.WriteLine(error);
    }
}

if (dumpSemantic)
{
    if (workspaceRoot is not null)
    {
        var ws = Workspace.OpenProject(workspaceRoot);
        ws.Analyze();
        foreach (var file in ws.Files)
        {
            Console.WriteLine($"{file.ModuleName}  {file.Path}  export={file.ExportType.DisplayName}");
        }

        foreach (var diag in ws.Diagnostics)
        {
            Console.Error.WriteLine($"{diag.Code} {diag.Range}: {diag.Message}");
        }

        var ls = new LanguageService(ws);
        Console.WriteLine($"classes: {ls.Symbols.Classes.Count()}");
    }
    else
    {
        var model = SemanticModel.Analyze(text, config);
        foreach (var symbol in model.RootScope.Symbols)
        {
            Console.WriteLine(symbol);
        }

        foreach (var cls in model.Classes)
        {
            Console.WriteLine($"class {cls.Name}");
            foreach (var field in cls.Fields)
            {
                Console.WriteLine($"  field {field.Name}: {field.Type.DisplayName}");
            }
        }
        foreach (var diag in model.Diagnostics)
        {
            Console.Error.WriteLine(diag);
        }
    }
}

return 0;

static string Quote(string text) =>
    "\"" + text.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";

static void PrintHelp()
{
    Console.WriteLine("""
        LuaAnalyzer.Cli
          (no args)       run language server over stdio
          --lsp           same as no args
          --dump-tokens   print lexer tokens (default if --dump-tree is omitted)
          --dump-tree     parse and print the syntax tree
          --dump-semantic analyze symbols, types, diagnostics
          --workspace <dir>  LuaScripts root; uses built-in .emmyrc defaults
          --lua51|--lua52|--lua53|--lua54|--luajit
          <file.lua>
        """);
}
