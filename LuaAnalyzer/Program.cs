using LuaAnalyzer.Analysis;
using LuaAnalyzer.Lsp;
using LuaAnalyzer.Parser;

if (Console.IsInputRedirected) Console.InputEncoding=new System.Text.UTF8Encoding(false);
if (Console.IsOutputRedirected) Console.OutputEncoding=new System.Text.UTF8Encoding(false);
if (args.Length == 0) return await ServerCommand.RunAsync(args,Console.Error);

if(args[0] is "emmylua_doc_cli" or "emmylua_check" or "schema_to_emmylua" or "schema_json_gen" or "std_i18n" or "edit_version")
{
    var command=args[0];
    if(args is [_,"-V" or "--version"]){Console.WriteLine(command+" "+MaintenanceCommand.ToolVersion(command));return 0;}
    if(command=="edit_version" && args.Length is 2 or 3 && !args.Skip(1).Any(x=>x.StartsWith('-')))args=[..args,"--apply"];
    args=["--"+(command switch {"emmylua_doc_cli"=>"docs","emmylua_check"=>"check","schema_to_emmylua"=>"schema",_=>command.Replace('_','-')}),..(command=="edit_version"?Array.Empty<string>():new[]{"--upstream"}),..args.Skip(1)];
}
if (args.Any(arg => arg is "--help" or "-h"))
{
    PrintHelp();
    return 0;
}

if (args[0] is "--schema-json-gen" or "--edit-version" or "--std-i18n")
    return MaintenanceCommand.Run(args,Console.Out,Console.Error);

if(args[0]=="--dump-description")
{
    var syntax=args.Contains("--rst")?DescriptionSyntax.Rst:args.Contains("--myst")?DescriptionSyntax.Myst:DescriptionSyntax.Markdown;
    int index=Array.IndexOf(args,"--cursor");
    if(index>=0 && (index+1>=args.Length || !int.TryParse(args[index+1],out _)))return 2;
    var parser=new DescriptionParser(Console.In.ReadToEnd(),syntax,args.Contains("--default-lua-role"),args.Contains("--primary-lua"),index<0?null:int.Parse(args[index+1]));
    Console.Write(parser.Render());return 0;
}
if(args[0]=="--docs") return DocumentationCommand.Run(args,Console.Out,Console.Error);
if(args[0]=="--lsp") return await ServerCommand.RunAsync(args,Console.Error);
if(args[0]=="--schema")
{
    try { args=CommandInputs.Expand(args); }
    catch(ArgumentException e) { Console.Error.WriteLine(e.Message); return 2; }
    bool upstream=args.ElementAtOrDefault(1)=="--upstream";
    int first=upstream ? 2 : 1;
    if (args.Length <= first || args[first].StartsWith('-') || args[^1].StartsWith('-'))
    {
        Console.Error.WriteLine($"{args[0]} requires an input path and a valid output path after -o");
        return 2;
    }
    bool positional=args[0]=="--schema" && args.Length==first+2;
    bool toFile=positional || args.Length==first+3 && args[first+1] is "-o" or "--output";
    if (!toFile && args.Length!=first+1) { PrintHelp(); return 2; }
    try
    {
        CommandInputs.Save(toFile ? args[^1] : null,SchemaAnnotations.ConvertFile(args[first],upstream),Console.Out);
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
bool? loadStd = null;
bool workspaceJson = false;
var level = LuaLanguageLevel.Lua53;
var extraSyntax=LuaFeaturesSet.Empty;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--luajit2": level=LuaLanguageLevel.LuaJit2; break;
        case "--luajit3": level=LuaLanguageLevel.LuaJit3; break;
        case "--help" or "-h":
            PrintHelp();
            return 0;
        case "--check": PrintHelp(); return 0;
        case "--json": PrintHelp(); return 2;
        case "--lua55": level = LuaLanguageLevel.Lua55; break;
        case "--format": PrintHelp(); return 0;
        case "--features":
            if(++i>=args.Length){PrintHelp();return 2;}
            foreach(var key in args[i].Split(',',StringSplitOptions.TrimEntries))
            {
                if(!Enum.GetNames<LuaFeatures>().Contains(key,StringComparer.OrdinalIgnoreCase)){Console.Error.WriteLine("Unknown Lua feature: "+key);return 2;}
                extraSyntax=extraSyntax.With(Enum.Parse<LuaFeatures>(key,true));
            }
            break;
        case "--dump-tokens":
            dumpTokens = true;
            break;
        case "--dump-tree":
            dumpTree = true;
            break;
        case "--dump-types":
        case "--dump-semantic":
            dumpSemantic = true;
            break;
        case "--workspace-json": workspaceJson = dumpSemantic = true; break;
        case "--load-stdlib":
            if (++i >= args.Length || !bool.TryParse(args[i], out var enabled))
            {
                Console.Error.WriteLine("--load-stdlib requires true or false");
                return 2;
            }
            loadStd = enabled;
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

if ((workspaceJson || loadStd.HasValue) && workspaceRoot is null)
{
    Console.Error.WriteLine("Workspace options require --workspace DIR");
    return 2;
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
var config = new ParserConfig(level,extraSyntax);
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
        var settings = ProjectConfig.Load(workspaceRoot) ?? Emmyrc.Default;
        var ws = Workspace.OpenProject(workspaceRoot, loadStd is bool enabledStd ? settings.WithStandardLibrary(enabledStd) : settings);
        ws.Analyze();
        if (workspaceJson)
        {
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(ws.Files.Select(file => new {
                path = file.Path,
                references = file.Model.SyntaxTree.Root.Descendants().Where(n=>n.SyntaxKind is LuaSyntaxKind.NameExpr or LuaSyntaxKind.LocalName).Select(n=>new {name=n.NameText(),start=n.Start,type=(n.SyntaxKind==LuaSyntaxKind.NameExpr ? file.Model.TypeAtReference(n) : file.Model.RootScope.InnermostAt(n.Start).Lookup(n.NameText()??"")?.Type)?.HumanizeType()}),
                symbols = file.Model.RootScope.Symbols.Select(s => new { name = s.Name, module=(s.Type as ModuleType)?.ModuleName, declarationType=s.DeclarationType?.HumanizeType(), type = s.Type.HumanizeType(), detailed = file.Model.HumanizeTypeDetailed(s) }),
                typeProperties = file.Model.Classes.Select(c=>c.Name).Concat(file.Model.Aliases.Select(a=>a.Name)).Select(name=>new {name,description=file.Model.Builder.TypeDescription(name),deprecated=file.Model.Builder.DeprecatedType(name)}),
                deprecatedFields = file.Model.Classes.SelectMany(c=>c.Fields.Select(f=>new {owner=c.Name,name=f.Name,message=file.Model.Builder.DeprecatedField(c.Name,f.Name)})).Where(f=>f.message!=null),
                deprecatedDeclarations = file.Model.RootScope.Symbols.Where(s=>s.Kind==SymbolKind.Local && file.Model.Builder.DeprecatedDeclaration(s)!=null).Select(s=>s.Name),
                diagnostics = (ws.DiagnoseFile(file.FileId) ?? []).Select(d => new { code = d.Code, start = d.Range.Start, length = d.Range.Length, severity = (int)d.Severity, message = d.Message })
            })));
            return 0;
        }
        foreach (var file in ws.Files)
        {
            Console.WriteLine($"{file.ModuleName}  {file.Path}  export={file.ExportType.DisplayName}");
            if (args.Contains("--dump-types"))
                foreach (var item in file.Model.RootScope.Symbols)
                    Console.WriteLine($"{item.Name}: {item.Type.HumanizeType()}");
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
            if (args.Contains("--dump-types")) Console.WriteLine($"{symbol.Name}: {symbol.Type.HumanizeType()}");
            else Console.WriteLine(symbol);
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
          --lsp [-c stdio|tcp] [--ip 127.0.0.1] [--port 5007]  loopback only for TCP
                [--log-path FILE] [--log-level error|warn|info|debug]
          --docs INPUT... [-f markdown|html|json] [-c CONFIG] [--include GLOB] [--exclude GLOB]
                [--site-name TITLE] [--verbose] [--output FILE]
          --docs --html --site INPUT -o NEW_DIR [--mixin DIR] [--override-template DIR]  HTML site
          --docs --site INPUT -o NEW_DIR [--mixin DIR] [--override-template DIR]  MkDocs project
          --lsp [--editor vscode|intellij|neovim]  override client detection
          --lsp [--load-stdlib true|false] [--resources-path DIR]  override std_i18n translations
          --format --check [--color auto|always|never] [--inline] [--unified]
          --luajit2 | --luajit3   select LuaJIT syntax for dump, check or format
          --features NAME,...  enable additional syntax features for source dumps
          --dump-tokens   print lexer tokens (default if --dump-tree is omitted)
          --schema-json-gen [--upstream] [-o NEW_FILE]  extended schema or bundled upstream schema
          --std-i18n --upstream STD NEW_DIR [OLD_LOCALES]  regenerate meta and zh_CN files
          --docs --upstream INPUT... [-f html|markdown|json] [-o DIR|FILE|stdout]  default HTML site
          --check --upstream INPUT...  source context and summary, or structured reports
          Commands: emmylua_doc_cli, emmylua_check, schema_to_emmylua, schema_json_gen, std_i18n, edit_version
          edit_version VERSION [ROOT]            apply workspace version changes immediately
          --edit-version VERSION [ROOT] [--apply]  preview or apply workspace version changes
          --std-i18n STD_DIR NEW_DIR [LOCALE_DIR]  extract docs and merge zh_CN translations
          --dump-tree     parse and print the syntax tree
          --dump-semantic analyze symbols, types, diagnostics
          --dump-types    print compact symbol types (supports --workspace)
          --workspace-json --workspace DIR [--load-stdlib true|false]  JSON symbols and diagnostics by file
          --workspace <dir>  LuaScripts root; uses built-in .emmyrc defaults
          --schema <schema.json> [output.lua]  emit annotations to stdout or a new file (-o also accepted)
          --schema --upstream <schema.json> [output.lua]  use schema.* names and multiline aliases
          --docs --json <file.lua|dir> [-o api.json]  export modules, types, globals and configuration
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
          --output stdout|NEW_FILE (JSON or SARIF)    --verbose    --locale en|zh-CN|zh-HK
          -V, --version    print the C# assembly version
          --lua51|--lua52|--lua53|--lua54|--lua55|--luajit
          <file.lua>
        """);
}
