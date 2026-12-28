using LuaAnalyzer.Analysis;
using LuaAnalyzer.Lsp;
using LuaAnalyzer.Parser;

static async Task<int> RunLanguageServer()
{
    var server = new LspServer();
    await server.RunAsync(Console.OpenStandardInput(), Console.OpenStandardOutput());
    return server.ExitCode;
}

if (args.Length == 0)
{
    return await RunLanguageServer();
}

if (args[0] is not ("--schema-json-gen" or "--edit-version" or "--std-i18n") &&
    args.Any(arg => arg is "--help" or "-h"))
{
    PrintHelp();
    return 0;
}

if (args[0] is "--schema-json-gen" or "--edit-version" or "--std-i18n")
    return MaintenanceCommand.Run(args,Console.Out,Console.Error);

if (args[0] is "--schema" or "--docs")
{
    bool html=args[0]=="--docs" && args.Length>=2 && args[1]=="--html";
    int first=html ? 2 : 1;
    if (args.Length <= first || args[first].StartsWith('-') || args[^1].StartsWith('-'))
    {
        Console.Error.WriteLine($"{args[0]} requires an input path and a valid output path after -o");
        return 2;
    }
    bool positional=args[0]=="--schema" && args.Length==3;
    bool toFile=positional || args.Length==first+3 && args[first+1]=="-o";
    if (!toFile && args.Length!=first+1) { PrintHelp(); return 2; }
    try
    {
        var source=args[first];
        string content;
        if (args[0] == "--schema") content=SchemaAnnotations.ConvertFile(source);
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
            content=html ? HtmlDocumentation.Render(modules) : ApiDocumentation.Markdown(modules);
        }
        if(toFile)
        {
            using var stream=new FileStream(args[^1],FileMode.CreateNew,FileAccess.Write);
            using var writer=new StreamWriter(stream);
            writer.Write(content);
        }
        else Console.Write(content);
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
if (args.Contains("--check") && !args.Contains("--help") && !args.Contains("-h"))
    return CheckCommand.Run(args,Console.Out,Console.Error);
if (args is ["--version" or "-V"])
{
    Console.WriteLine("LuaAnalyzer "+typeof(CheckCommand).Assembly.GetName().Version);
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
            return await RunLanguageServer();
        case "--help" or "-h":
            PrintHelp();
            return 0;
        case "--check": PrintHelp(); return 0;
        case "--json": PrintHelp(); return 2;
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
            if (i + 1 >= args.Length || args[i + 1].StartsWith('-'))
            {
                Console.Error.WriteLine("--workspace requires a directory");
                return 2;
            }
            workspaceRoot = args[++i];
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
            if (path != null)
            {
                Console.Error.WriteLine("dump commands accept only one input file");
                return 2;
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

if (workspaceRoot != null && !Directory.Exists(workspaceRoot))
{
    Console.Error.WriteLine($"workspace directory not found: {workspaceRoot}");
    return 1;
}
if (path == null && (dumpTokens || dumpTree))
{
    Console.Error.WriteLine("--dump-tokens and --dump-tree require a source file");
    return 2;
}
if (path == null) dumpSemantic = true;
var config = new ParserConfig(level);
string text = "";
if (path is not null)
{
    try
    {
        text = File.ReadAllText(path);
    }
    catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
    {
        Console.Error.WriteLine($"cannot read file '{path}': {error.Message}");
        return 1;
    }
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
          --schema-json-gen [-o NEW_FILE]  generate C# Emmyrc configuration schema
          --edit-version VERSION [ROOT] [--apply]  preview or apply workspace version changes
          --std-i18n STD_DIR NEW_DIR [LOCALE_DIR]  extract docs and merge zh_CN translations
          --dump-tree     parse and print the syntax tree
          --dump-semantic analyze symbols, types, diagnostics
          --workspace <dir>  LuaScripts root; uses built-in .emmyrc defaults
          --schema <schema.json> [output.lua]  emit annotations to stdout or a new file (-o also accepted)
          --docs <file.lua|dir> [-o api.md]  emit Markdown to stdout or a new file
          --docs --html <file.lua|dir> [-o api.html]  offline API index; output file must be new
          --format [files...]  print formatted Lua; defaults to stdin
          --stdin [--stdin-filename PATH]  read Lua from standard input
          --format --check | --list-different [--json]  report formatting differences
          --verify             check formatting idempotence
          --write | -o FILE    update inputs explicitly or write one output
          --config FILE        read formatter TOML/JSON/YAML settings
          --dump-default-config | --init [PATH] | --explain-config PATH
          --rust-defaults  use upstream formatter defaults before file and CLI overrides
          --include GLOB | --exclude GLOB   filter Lua and Luau paths
          --include-hidden --no-ignore --follow-symlinks --no-recursive
          --level VERSION      formatter syntax level, e.g. lua55 or lua-jit3
          --tab | --spaces N   override indentation
          --max-line-width N   wrap long Lua lines (default 120, 0 disables wrapping)
          --check <file.lua|directory>... | --check --workspace <dir>
          -f, --output-format text|json|sarif|github    --json for legacy flat JSON
          --severity error|warn|info|hint    --warnings-as-errors
          -c, --config FILE[,FILE]    -i, --ignore GLOB[,GLOB]
          --output stdout|NEW_FILE (JSON or SARIF)    --verbose    --locale en|zh-CN
          -V, --version    print the C# assembly version
          --lua51|--lua52|--lua53|--lua54|--lua55|--luajit
          <file.lua>
        """);
}
