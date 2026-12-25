using LuaAnalyzer.Analysis;
using LuaAnalyzer.Lsp;
using LuaAnalyzer.Parser;

if (args.Length == 0)
{
    await new LspServer().RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput());
    return 0;
}

if (args[0] is "--schema" or "--docs")
{
    bool html=args[0]=="--docs" && args.Length>=3 && args[1]=="--html";
    if (html ? args.Length!=3 && !(args.Length==5 && args[3]=="-o") : args.Length!=2) { PrintHelp(); return 2; }
    try
    {
        var source=args[html?2:1];
        if (args[0] == "--schema") Console.Write(SchemaAnnotations.ConvertFile(source));
        else
        {
            IEnumerable<(string Module,SemanticModel Model)> modules;
            if(Directory.Exists(source))
            {
                var project=Workspace.OpenProject(Path.GetFullPath(source));
                project.Analyze();
                modules=project.Files.Select(f=>(string.IsNullOrEmpty(f.ModuleName)?Path.GetRelativePath(source,f.Path):f.ModuleName,f.Model));
            }
            else modules=[(Path.GetFileName(source),SemanticModel.Analyze(File.ReadAllText(source)))];
            var content=html ? HtmlDocumentation.Render(modules) : ApiDocumentation.Markdown(modules);
            if(html && args.Length==5)
            {
                using var stream=new FileStream(args[4],FileMode.CreateNew,FileAccess.Write);
                using var writer=new StreamWriter(stream);
                writer.Write(content);
            }
            else Console.Write(content);
        }
        return 0;
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
    {
        Console.Error.WriteLine(e.Message);
        return 2;
    }
}

if (args.Contains("--format") && !args.Contains("--help") && !args.Contains("-h"))
    return FormatterCommand.Run(args,Console.In,Console.Out,Console.Error);
var check = false;
var json = false;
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
        case "--check": check = true; break;
        case "--json": json = true; break;
        case "--lua55": level = LuaLanguageLevel.Lua55; break;
        case "--format": PrintHelp(); return 0;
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
if (check || json)
{
    if (!check || (path != null && workspaceRoot != null)) { PrintHelp(); return 2; }
    try
    {
        if (workspaceRoot != null)
        {
            if (!Directory.Exists(workspaceRoot)) { Console.Error.WriteLine("Workspace not found: " + workspaceRoot); return 2; }
            var project = Workspace.OpenProject(Path.GetFullPath(workspaceRoot));
            project.Analyze();
            return DiagnosticReport.Write(project.Files.Select(f => (f.Path,f.Model)),Console.Out,json);
        }
        var model = SemanticModel.Analyze(File.ReadAllText(path),config,new Emmyrc { RuntimeVersion=level });
        return DiagnosticReport.Write([(Path.GetFullPath(path),model)],Console.Out,json);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
    {
        Console.Error.WriteLine(e.Message);
        return 2;
    }
}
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
          --schema <schema.json>  emit EmmyLua annotations to stdout
          --docs <file.lua|dir>  emit Markdown API documentation to stdout
          --docs --html <file.lua|dir> [-o api.html]  offline API index; output file must be new
          --format [files...]  print formatted Lua; defaults to stdin
          --stdin [--stdin-filename PATH]  read Lua from standard input
          --format --check | --list-different [--json]  report formatting differences
          --verify             check formatting idempotence
          --write | -o FILE    update inputs explicitly or write one output
          --config FILE        read formatter TOML/JSON scalar options
          --dump-default-config | --init [PATH] | --explain-config PATH
          --include GLOB | --exclude GLOB   filter Lua and Luau paths
          --include-hidden --no-ignore --follow-symlinks --no-recursive
          --level VERSION      formatter syntax level, e.g. lua55 or lua-jit3
          --tab | --spaces N   override indentation
          --max-line-width N   wrap long Lua lines (default 120, 0 disables wrapping)
          --check [--json] <file.lua> | --check [--json] --workspace <dir>
          --lua51|--lua52|--lua53|--lua54|--lua55|--luajit
          <file.lua>
        """);
}
