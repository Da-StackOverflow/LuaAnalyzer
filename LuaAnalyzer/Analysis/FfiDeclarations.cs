using LuaAnalyzer.Parser;
using System.Text.RegularExpressions;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
namespace LuaAnalyzer.Analysis;

internal sealed class CRecord(string name, IReadOnlyDictionary<string,LuaType> fields) : LuaType
{
    public override string DisplayName => "ffi.cdata<" + name + ">";
    internal IReadOnlyDictionary<string,LuaType> Fields => fields;
    internal ObjectType Prototype { get; init; }
    internal Dictionary<string,SourceRange> Definitions { get; init; } = new();
    internal CRecord WithPrototype(ObjectType prototype) => new(name, fields) { Prototype = prototype, Definitions = Definitions };
    internal IEnumerable<ObjectField> Members => fields.Select(x => new ObjectField(x.Key, x.Value))
        .Concat(Prototype?.Fields.Where(f => f.Name != null && !fields.ContainsKey(f.Name)) ?? []);
}

internal sealed class CSequence(LuaType element, bool pointer) : LuaType
{
    internal LuaType Element => element;
    internal bool Pointer => pointer;
    public override string DisplayName => element.DisplayName + (pointer ? "*" : "[]");
}

internal sealed class CConstructor(LuaType instance) : LuaType
{
    internal LuaType Instance => instance;
    public override string DisplayName => $"ffi.ctype<{instance.DisplayName}>";
    internal FunctionType Signature { get; } = new([new FunctionParam("...", LuaType.Any, false, true)], [instance]);
}

internal sealed class CDeclarations
{
    private readonly Dictionary<string,LuaType> types = new();
    internal readonly Dictionary<string,LuaType> Symbols = new();
    private const RegexOptions Options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
    private static string Normalize(string text) => Regex.Replace(Regex.Replace(text, @"\b(const|volatile|restrict)\b", "", Options), @"\s+", " ", Options).Trim();
    internal LuaType Resolve(string text)
    {
        var name = Normalize(text);
        var callback = Callback(name);
        if (callback.Success) return Prototype(callback.Groups[1].Value, callback.Groups[3].Value);
        var suffix = Regex.Match(name, @"^([\w ]+?)\s*((?:\*\s*)*(?:\[(?:\d*|\?)\]\s*)+|(?:\*\s*)+)$", Options);
        if (suffix.Success)
        {
            var baseType = Resolve(suffix.Groups[1].Value);
            if (baseType == LuaType.Unknown) return baseType;
            foreach (char ch in suffix.Groups[2].Value)
                if (ch is '*' or '[') baseType = new CSequence(baseType, ch == '*');
            return baseType;
        }
        if (types.TryGetValue(name, out var known)) return known;
        if (name is "float" or "double" or "long double") return LuaType.Number;
        if (name is "bool" or "_Bool") return LuaType.Boolean;
        if (Regex.IsMatch(name, @"^(?:(?:unsigned |signed )?(?:char|short|int|long|long long|short int|long int|long long int)|unsigned|signed|size_t|ptrdiff_t|u?int(?:8|16|32|64)_t)$", Options)) return LuaType.Integer;
        return LuaType.Unknown;
    }
    internal readonly Dictionary<string,SourceRange> TypeSites = new(), SymbolSites = new();
    internal readonly List<CRecord> Records = [];
    internal void Add(string text, int origin)
    {
        text = Regex.Replace(text, @"/\*[\s\S]*?\*/|//[^\r\n]*", m => new string(' ',m.Length), Options);
        foreach (Match m in Regex.Matches(text, @"(?:[^;{}]|\{[^{}]*\})+;", Options))
        {
            var line = m.Value[..^1].Trim();
            int start = origin + m.Index + m.Value.Length - m.Value.TrimStart().Length;
            var prefix = Regex.Match(line,@"^typedef\s+",Options);
            bool alias = prefix.Success;
            line = line[prefix.Length..];
            start += prefix.Length;
            SourceRange Site(Group g) => new(start + g.Index,g.Length);
            var record = Regex.Match(line, @"^(struct|union|enum)\s*([A-Za-z_]\w*)?\s*\{([^{}]*)\}\s*([A-Za-z_]\w*)?$", Options);
            if (record.Success)
            {
                var kind = record.Groups[1].Value;
                var tag = record.Groups[2].Value;
                var id = record.Groups[4].Value;
                var body = record.Groups[3].Value;
                var fields = new Dictionary<string,LuaType>();
                LuaType type = kind == "enum" ? LuaType.Integer : new CRecord(tag.Length == 0 ? id : kind + " " + tag, fields);
                if (tag.Length > 0)
                {
                    types[kind + " " + tag] = type;
                    TypeSites[kind + " " + tag] = Site(record.Groups[2]);
                }
                if (alias && id.Length > 0) { types[id] = type; TypeSites[id] = Site(record.Groups[4]); }
                int bodyStart = start + record.Groups[3].Index;
                if (kind == "enum")
                {
                    foreach (Match item in Regex.Matches(body,@"(?:^|,)\s*([A-Za-z_]\w*)",Options))
                    {
                        var key = item.Groups[1];
                        Symbols[key.Value] = type;
                        SymbolSites[key.Value] = new(bodyStart + key.Index,key.Length);
                    }
                }
                else if (type is CRecord data)
                {
                    Records.Add(data);
                    foreach (Match field in Regex.Matches(body,@"[^;]+",Options))
                        Declare(field.Value, fields, data.Definitions, bodyStart + field.Index);
                }
            }
            else if (alias) Declare(line, types, TypeSites, start);
            else
            {
                var fn = Regex.Match(line, @"^(?:extern\s+)?([\w\s]+?(?:\s+|\s*\*+[\s*]*))([A-Za-z_]\w*)\s*\(([^()]*)\)$", Options);
                if (!fn.Success) continue;
                SymbolSites[fn.Groups[2].Value] = Site(fn.Groups[2]);
                Symbols[fn.Groups[2].Value] = Prototype(fn.Groups[1].Value, fn.Groups[3].Value);
            }
        }
    }
    private FunctionType Prototype(string result, string arguments)
    {
                var parameters = new List<FunctionParam>();
                var args = arguments.Trim();
                if (args is not ("" or "void"))
                foreach (var item in args.Split(','))
                {
                    var arg = item.Trim();
                    if (arg == "...") { parameters.Add(new("...", LuaType.Any, false, true)); break; }
                    var type = Resolve(arg);
                    var name = $"arg{parameters.Count + 1}";
                    int space = arg.LastIndexOf(' ');
                    if (type == LuaType.Unknown && space > 0)
                    {
                        name = arg[(space + 1)..];
                        type = Resolve(arg[..space]);
                    }
                    parameters.Add(new(name, type, false, false));
                }
        return new FunctionType(parameters, result.Trim() == "void" ? [] : [Resolve(result)]);
    }
    private static Match Callback(string text) => Regex.Match(text,
        @"^([\w *]+?)\s*\(\s*\*\s*([A-Za-z_]\w*)?\s*\)\s*\(([^()]*)\)$", Options);
    private void Declare(string declaration, Dictionary<string,LuaType> output, Dictionary<string,SourceRange> sites, int origin)
    {
        origin += declaration.Length - declaration.TrimStart().Length;
        declaration = declaration.Trim();
        var callback = Callback(Regex.Replace(declaration,@"\s"," ",Options));
        if (callback.Success && callback.Groups[2].Success)
        {
            var key = callback.Groups[2];
            sites[key.Value] = new(origin + key.Index,key.Length);
            output[key.Value] = Prototype(callback.Groups[1].Value, callback.Groups[3].Value);
            return;
        }
        string shared = null;
        foreach (Match part in Regex.Matches(declaration,@"[^,]+",Options))
        {
            var field = Regex.Match(part.Value,@"^([\w\s]*?)([\s*]*)([A-Za-z_]\w*)((?:\s*\[\s*(?:\d*|\?)\s*\])*)\s*$",Options);
            if (!field.Success) continue;
            shared ??= field.Groups[1].Value.Trim();
            if (shared.Length == 0) return;
            var key = field.Groups[3];
            sites[key.Value] = new(origin + part.Index + key.Index,key.Length);
            output[key.Value] = Resolve(shared + field.Groups[2].Value + Regex.Replace(field.Groups[4].Value,@"\s+","",Options));
        }
    }
}

public sealed partial class SemanticBuilder
{
    private readonly SortedDictionary<int,(string Text,int Origin)> _cdefs = new();
    private CDeclarations DeclarationsAt(int position)
    {
        var declarations = new CDeclarations();
        foreach (var (start, text) in _cdefs)
            if (start < position) declarations.Add(text.Text,text.Origin);
        return declarations;
    }
    private void RecordCdef(SyntaxNode call)
    {
        if (!StdLib.IsLibrary("jit", _emmyrc.RuntimeVersion) || call.FirstChild(CallArgList) is not { } args ||
            Operands(call).FirstOrDefault() is not { } callee) return;
        var arg = Operands(args).FirstOrDefault() ?? args;
        var token = arg.FirstToken(LuaTokenKind.TkLongString) ?? arg.FirstToken(LuaTokenKind.TkString);
        if (token == null) return;
        var text = SemanticModel.UnquoteLuaString(token.Text);
        var resolved = InferExpr(callee, _root.InnermostAt(call.Start));
        if (ReferenceEquals(resolved, StdLib.FfiMember("cdef"))) _cdefs[call.Start] = (text,token.Start + (token.Text.Length - text.Length)/2);
    }
}
