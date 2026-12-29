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
    internal readonly HashSet<string> ExternalData = [];
    private const RegexOptions Options = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;
    private const string Qualifiers = @"\b(?:const|volatile|restrict|__restrict|__restrict__|__cdecl|__stdcall|__fastcall|__thiscall|__vectorcall)\b";
    private static string Normalize(string text) => Regex.Replace(Regex.Replace(text, Qualifiers, " ", Options), @"\s+", " ", Options).Trim();
    internal LuaType Resolve(string text)
    {
        var name = Normalize(text);
        var callback = Callback(name);
        if (callback.Success) return CallbackType(callback);
        var arrayPointer=ArrayPointer(name);
        if (arrayPointer.Success) return ArrayPointerType(arrayPointer);
        var suffix = Regex.Match(name, @"^([\w ]+?)\s*((?:\*\s*)*(?:\[\s*(?:\w*|\?)\s*\]\s*)+|(?:\*\s*)+)$", Options);
        if (suffix.Success)
        {
            var baseType = Resolve(suffix.Groups[1].Value);
            if (baseType == LuaType.Unknown && suffix.Groups[1].Value.Trim() == "void" && suffix.Groups[2].Value.Contains('*'))
                baseType = LuaType.Named("void");
            if (baseType == LuaType.Unknown) return baseType;
            foreach (char ch in suffix.Groups[2].Value)
                if (ch is '*' or '[') baseType = new CSequence(baseType, ch == '*');
            return baseType;
        }
        if (types.TryGetValue(name, out var known)) return known;
        if (name is "float" or "double" or "long double") return LuaType.Number;
        if (name is "bool" or "_Bool") return LuaType.Boolean;
        if (Regex.IsMatch(name, @"^(?:(?:unsigned |signed )?(?:char|short|int|long|long long|short int|long int|long long int|__int(?:8|16|32|64))|unsigned|signed|s?size_t|ptrdiff_t|wchar_t|u?int(?:ptr|max|(?:_fast|_least)?(?:8|16|32|64))_t)$", Options)) return LuaType.Integer;
        return LuaType.Unknown;
    }
    internal readonly Dictionary<string,SourceRange> TypeSites = new(), SymbolSites = new();
    internal readonly List<CRecord> Records = [];
    private readonly Dictionary<string,Dictionary<string,LuaType>> recordFields = new();

    private CRecord Record(string name)
    {
        if (types.GetValueOrDefault(name) is CRecord known) return known;
        var fields = recordFields[name] = new();
        var record = new CRecord(name,fields);
        types[name] = record;
        Records.Add(record);
        return record;
    }

    // Split only outside nested records and callback parameter lists. Keep offsets in UTF-16.
    private static IEnumerable<(string Value,int Index)> Parts(string text,char separator)
    {
        int start=0,depth=0;
        char quote='\0';
        for (int i=0;i<text.Length;i++)
        {
            char c=text[i];
            if (quote!='\0')
            {
                if (c=='\\') i++;
                else if (c==quote) quote='\0';
                continue;
            }
            if (c is '\'' or '"') quote=c;
            else if (c is '{' or '(' or '[') depth++;
            else if (c is '}' or ')' or ']') depth=Math.Max(0,depth-1);
            else if (c==separator && depth==0)
            {
                if (i>start) yield return (text[start..i],start);
                start=i+1;
            }
        }
        if (separator==',' && start<text.Length) yield return (text[start..],start);
    }

    private bool ParseRecord(string line,int start,Dictionary<string,LuaType> output,Dictionary<string,SourceRange> sites,int depth)
    {
        var head=Regex.Match(line,@"^(struct|union)\b\s*([A-Za-z_]\w*)?\s*\{",Options);
        if (!head.Success) return false;
        int end=line.LastIndexOf('}');
        if (end<head.Length || depth>=48) return true;
        var tag=head.Groups[2];
        var tail=line[(end+1)..];
        var first=Regex.Match(tail,@"[A-Za-z_]\w*",Options);
        var name=tag.Success ? head.Groups[1].Value+" "+tag.Value :
            output==types && first.Success ? first.Value : "$anonymous"+start;
        var data=Record(name);
        if (tag.Success) TypeSites[name]=new(start+tag.Index,tag.Length);
        var fields=recordFields[name];
        foreach (var (raw,index) in Parts(line[head.Length..end],';'))
        {
            var field=raw.TrimStart();
            int offset=start+head.Length+index+raw.Length-field.Length;
            if (!ParseRecord(field,offset,fields,data.Definitions,depth+1)) Declare(field,fields,data.Definitions,offset);
        }
        if (output==null) return true;
        if (string.IsNullOrWhiteSpace(tail) && !tag.Success && output!=types)
        {
            foreach (var (key,value) in fields)
            {
                output[key]=value;
                sites[key]=data.Definitions[key];
            }
        }
        foreach (var (part,index) in Parts(tail,','))
        {
            var decl=Regex.Match(part,@"^([\s*]*)([A-Za-z_]\w*)((?:\s*\[[\s\d?]*\])*)\s*$",Options);
            if (!decl.Success) continue;
            var key=decl.Groups[2];
            LuaType value=data;
            foreach (var c in part) if (c is '*' or '[') value=new CSequence(value,c=='*');
            output[key.Value]=value;
            sites[key.Value]=new(start+end+1+index+key.Index,key.Length);
        }
        return true;
    }

    internal void Add(string text, int origin)
    {
        // Ignore preprocessor lines and ABI attributes without moving definition spans.
        text = Regex.Replace(text, @"(?m)/\*[\s\S]*?\*/|//[^\r\n]*|^[ \t]*#[^\r\n]*|\b__declspec\s*\([^()]*\)|\b__attribute__\s*\(\s*\((?:[^()]|\([^()]*\))*\)\s*\)",
            m => new string(' ',m.Length), Options);
        foreach (var m in Parts(text,';'))
        {
            var line = m.Value.Trim();
            int start = origin + m.Index + m.Value.Length - m.Value.TrimStart().Length;
            var constant = Regex.Match(line,@"^static\s+const\s+([\w\s]+?)\s+([A-Za-z_]\w*)\s*=\s*[^;]+$",Options);
            if (constant.Success)
            {
                var constantName=constant.Groups[2];
                Symbols[constantName.Value]=Resolve(constant.Groups[1].Value);
                SymbolSites[constantName.Value]=new(start+constantName.Index,constantName.Length);
                continue;
            }
            var prefix = Regex.Match(line,@"^typedef\s+",Options);
            bool alias = prefix.Success;
            line = line[prefix.Length..];
            start += prefix.Length;
            SourceRange Site(Group g) => new(start + g.Index,g.Length);
            if (ParseRecord(line,start,alias ? types : Symbols,alias ? TypeSites : SymbolSites,0)) continue;
            var forward=Regex.Match(line,@"^(struct|union)\s+([A-Za-z_]\w*)\b",Options);
            if (forward.Success)
            {
                var name=forward.Groups[1].Value+" "+forward.Groups[2].Value;
                Record(name);
                TypeSites.TryAdd(name,Site(forward.Groups[2]));
                if (forward.Length==line.Length) continue;
            }
            var record = Regex.Match(line, @"^(enum)\s*([A-Za-z_]\w*)?\s*\{([^{}]*)\}\s*([A-Za-z_]\w*)?$", Options);
            if (record.Success)
            {
                var kind = record.Groups[1].Value;
                var tag = record.Groups[2].Value;
                var id = record.Groups[4].Value;
                var body = record.Groups[3].Value;
                var type = LuaType.Integer;
                if (tag.Length > 0)
                {
                    types[kind + " " + tag] = type;
                    TypeSites[kind + " " + tag] = Site(record.Groups[2]);
                }
                if (alias && id.Length > 0) { types[id] = type; TypeSites[id] = Site(record.Groups[4]); }
                int bodyStart = start + record.Groups[3].Index;
                foreach (Match item in Regex.Matches(body,@"(?:^|,)\s*([A-Za-z_]\w*)",Options))
                {
                    var key = item.Groups[1];
                    Symbols[key.Value] = type;
                    SymbolSites[key.Value] = new(bodyStart + key.Index,key.Length);
                }
            }
            else if (alias) Declare(line, types, TypeSites, start);
            else
            {
                var external=Regex.Match(line,@"^extern\s+",Options);
                if (external.Success)
                {
                    line=line[external.Length..];
                    start+=external.Length;
                    if (!line.Contains('(') || Callback(line).Success || ArrayPointer(line).Success)
                    {
                        var variables=new Dictionary<string,LuaType>();
                        Declare(line,variables,SymbolSites,start);
                        foreach (var (name,type) in variables)
                        {
                            Symbols[name]=type;
                            ExternalData.Add(name);
                        }
                        continue;
                    }
                }
                var fn = Regex.Match(line, @"^(?:extern\s+)?([\w\s]+?(?:\s+|\s*\*+[\s*]*))([A-Za-z_]\w*)\s*\(([\s\S]*)\)$", Options);
                if (!fn.Success) continue;
                SymbolSites[fn.Groups[2].Value] = Site(fn.Groups[2]);
                Symbols[fn.Groups[2].Value] = Prototype(fn.Groups[1].Value, fn.Groups[3].Value);
            }
        }
    }
    private FunctionType Prototype(string result, string arguments, bool pointerType = false)
    {
                var parameters = new List<FunctionParam>();
                var args = arguments.Trim();
                if (args is not ("" or "void"))
                foreach (var (item,_) in Parts(args,','))
                {
                    var arg = item.Trim();
                    if (arg == "...") { parameters.Add(new("...", LuaType.Any, false, true)); break; }
                    var type = Resolve(arg);
                    var name = $"arg{parameters.Count + 1}";
                    var callback=Callback(arg);
                    var pointer=ArrayPointer(arg);
                    if (callback.Success && callback.Groups[2].Success) name=callback.Groups[2].Value;
                    else if (pointer.Success && pointer.Groups[3].Success) name=pointer.Groups[3].Value;
                    else if (type == LuaType.Unknown)
                    {
                        var parameter=Regex.Match(arg,@"^(.+[\s*])([A-Za-z_]\w*)((?:\s*\[[\d? ]*\])*)$",Options);
                        if (parameter.Success)
                        {
                            name=parameter.Groups[2].Value;
                            type=Resolve(parameter.Groups[1].Value+parameter.Groups[3].Value);
                        }
                    }
                    parameters.Add(new(name, type, false, false));
                }
        return new FunctionType(parameters, Normalize(result) == "void" ? [] : [Resolve(result)]) { IsCFunctionPointer = pointerType };
    }
    private static Match Callback(string text) => Regex.Match(text,
        @"^([\w\s*]+?)\s*\(\s*(?:__(?:cdecl|stdcall|fastcall|thiscall)\s*)?\*\s*([A-Za-z_]\w*)?\s*((?:\[\s*\d*\s*\]\s*)*)\)\s*\(([\s\S]*)\)$", Options);

    private int callbackDepth;
    private LuaType CallbackType(Match match)
    {
        if (callbackDepth>=48) return LuaType.Unknown;
        LuaType type;
        callbackDepth++;
        try { type=Prototype(match.Groups[1].Value,match.Groups[4].Value,pointerType:true); }
        finally { callbackDepth--; }
        foreach (char c in match.Groups[3].Value) if (c=='[') type=new CSequence(type,false);
        return type;
    }

    private static Match ArrayPointer(string text) => Regex.Match(text,
        @"^([\w\s*]+?)\s*\(\s*(\*+)\s*([A-Za-z_]\w*)?\s*\)\s*((?:\[\s*[\d?]*\s*\]\s*)+)$", Options);

    private LuaType ArrayPointerType(Match match)
    {
        var type=Resolve(match.Groups[1].Value);
        foreach (char c in match.Groups[4].Value) if (c=='[') type=new CSequence(type,false);
        foreach (char c in match.Groups[2].Value) type=new CSequence(type,true);
        return type;
    }
    private void Declare(string declaration, Dictionary<string,LuaType> output, Dictionary<string,SourceRange> sites, int origin)
    {
        origin += declaration.Length - declaration.TrimStart().Length;
        // Blank qualifiers without changing field offsets used for navigation.
        declaration = Regex.Replace(declaration.Trim(),Qualifiers,m=>new string(' ',m.Length),Options).TrimEnd();
        var callback = Callback(Regex.Replace(declaration,@"\s"," ",Options));
        if (callback.Success && callback.Groups[2].Success)
        {
            var key = callback.Groups[2];
            sites[key.Value] = new(origin + key.Index,key.Length);
            output[key.Value] = CallbackType(callback);
            return;
        }
        var pointer=ArrayPointer(declaration);
        if (pointer.Success && pointer.Groups[3].Success)
        {
            var key=pointer.Groups[3];
            sites[key.Value]=new(origin+key.Index,key.Length);
            output[key.Value]=ArrayPointerType(pointer);
            return;
        }
        string shared = null;
        foreach (var part in Parts(declaration,','))
        {
            var spec=part.Value;
            if (output!=types && output!=Symbols && spec.Contains(':'))
            {
                var width=Regex.Match(spec,@":\s*\d+\s*$",Options);
                if (!width.Success) continue;
                spec=spec[..width.Index];
                if (shared==null && Resolve(spec)!=LuaType.Unknown)
                {
                    shared=spec.Trim(); // unnamed padding field
                    continue;
                }
            }
            var field = Regex.Match(spec,@"^([\w\s]*?)([\s*]*)([A-Za-z_]\w*)((?:\s*\[\s*(?:\w*|\?)\s*\])*)\s*$",Options);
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
    // C declarations use decoded offsets internally. Preserve both boundaries of
    // each UTF-16 unit so a zero-width Lua escape between tokens belongs to neither.
    private sealed record FfiLiteral(string Text,int Origin,List<SourceRange> Units)
    {
        internal SourceRange Map(int index,int length) => Units==null || length==0
            ? new SourceRange(Origin+index,length)
            : SourceRange.FromStartEnd(Units[index].Start,Units[index+length-1].End);

        internal static FfiLiteral Decode(SyntaxToken token)
        {
            var raw=token.Text;
            // Decode directly from the spelling so each decoded unit retains its source span.
            if(raw.StartsWith('['))
            {
                var value=LuaTokenValues.String(raw);
                int closingWidth=raw.IndexOf('[',1)+1;
                return new(value,token.Start+(value==raw?0:raw.Length-closingWidth-value.Length),null);
            }
            if(raw.Length<2 || raw[0] is not ('\'' or '"') || raw[^1]!=raw[0])return new(raw,token.Start,null);
            var body=raw[1..^1];
            int origin=token.Start+1;
            if (!body.Contains('\\')) return new(body,origin,null);
            var units=new List<SourceRange>();
            var text=new System.Text.StringBuilder();
            for (int i=0;i<body.Length;)
            {
                int first=i;
                char c=body[i++];
                if (c=='\\' && i<body.Length)
                {
                    char e=body[i++];
                    if (e=='z')
                    {
                        while (i<body.Length && body[i] is ' ' or '\t' or '\n' or '\r' or '\v' or '\f') i++;
                        continue;
                    }
                    if (e=='x' && i+2<=body.Length && byte.TryParse(body.AsSpan(i,2),System.Globalization.NumberStyles.AllowHexSpecifier,null,out var hex))
                    { c=(char)hex; i+=2; }
                    else if(e=='u' && i<body.Length && body[i]=='{' && body.IndexOf('}',i+1) is var close && close>i+1 &&
                        int.TryParse(body.AsSpan(i+1,close-i-1),System.Globalization.NumberStyles.AllowHexSpecifier,null,out var scalar) && System.Text.Rune.IsValid(scalar))
                    {
                        i=close+1;
                        foreach(char unit in char.ConvertFromUtf32(scalar)){text.Append(unit);units.Add(new(origin+first,i-first));}
                        continue;
                    }
                    else if (char.IsAsciiDigit(e))
                    {
                        int n=e-'0';
                        while (i<body.Length && i-first<4 && char.IsAsciiDigit(body[i])) n=n*10+body[i++]-'0';
                        c=n<=255 ? (char)n : '\uFFFD';
                    }
                    else if (e is '\r' or '\n')
                    {
                        if (i<body.Length && body[i]!=e && body[i] is '\r' or '\n') i++;
                        c='\n';
                    }
                    else c=e switch { 'a'=>'\a','b'=>'\b','f'=>'\f','n'=>'\n','r'=>'\r','t'=>'\t','v'=>'\v',_=>e };
                }
                text.Append(c);
                units.Add(new(origin+first,i-first));
            }
            return new(text.ToString(),origin,units);
        }
    }

    private object FfiIndexKey(SyntaxNode expr) => ExportKey(expr) is { TokenKind: LuaTokenKind.TkString } key
        ? FfiLiteral.Decode(key).Text : IndexKey(expr);

    private string FfiSpec(SyntaxNode expr)
    {
        while (expr?.SyntaxKind == ParenExpr) expr=Operands(expr).FirstOrDefault();
        if (expr == null) return null;
        return expr.FirstToken(LuaTokenKind.TkString) is { } token ? FfiLiteral.Decode(token).Text : LiteralKey(expr) as string;
    }

    private readonly SortedDictionary<int,FfiLiteral> _cdefs = new();
    // A snapshot owns all its record dictionaries: later forward definitions cannot
    // mutate the view already returned for an earlier position. Bound retained prefixes.
    private readonly Dictionary<int,CDeclarations> _declarationViews = [];
    private CDeclarations DeclarationsAt(int position)
    {
        int last = -1;
        foreach (var start in _cdefs.Keys)
        {
            if (start >= position) break;
            last = start;
        }
        if (_declarationViews.TryGetValue(last,out var cached)) return cached;
        var declarations = new CDeclarations();
        foreach (var (start, text) in _cdefs)
        {
            if (start > last) break;
            declarations.Add(text.Text,text.Origin);
        }
        if (_declarationViews.Count >= 8) _declarationViews.Clear();
        return _declarationViews[last] = declarations;
    }
    private void RecordCdef(SyntaxNode call)
    {
        if (!StdLib.IsLibrary("jit", _emmyrc.RuntimeVersion) || call.FirstChild(CallArgList) is not { } args ||
            Operands(call).FirstOrDefault() is not { } callee) return;
        var arg = Operands(args).FirstOrDefault() ?? args;
        while (arg?.SyntaxKind == ParenExpr) arg = Operands(arg).FirstOrDefault();
        if (arg == null || _cdefs.ContainsKey(call.Start)) return;
        var token = arg.FirstToken(LuaTokenKind.TkLongString) ?? arg.FirstToken(LuaTokenKind.TkString);
        if (token == null) return;
        var resolved = InferExpr(callee, _root.InnermostAt(call.Start));
        if (!ReferenceEquals(resolved, StdLib.FfiMember("cdef"))) return;
        _cdefs[call.Start] = FfiLiteral.Decode(token);
        _declarationViews.Clear();
    }
}
