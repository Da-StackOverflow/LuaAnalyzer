using System.Text.Json;
using Tomlyn;
using Tomlyn.Model;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Core;

namespace LuaAnalyzer.Analysis;

public sealed record FormatterSettings
{
    public int Width { get; init; } = 4;
    public bool Spaces { get; init; } = true;
    public int MaxLineWidth { get; init; } = 120;
    public LuaFormatter.Layout Layout { get; init; } = new();
    public string SourcePath { get; init; }

    public string ToToml()
    {
        string eol=Layout.Newline switch {"\n"=>"lf","\r\n"=>"crlf",_=>"preserve"};
        var s=Layout.Spacing;
        var result = $"""
            [indent]
            kind = "{(Spaces ? "space" : "tab")}"
            width = {Width}

            [layout]
            max_line_width = {MaxLineWidth}
            max_blank_lines = {Layout.MaxBlankLines}
            table_expand = "{Layout.TableExpand.ToString().ToLowerInvariant()}"
            call_args_expand = "{Layout.CallArgsExpand.ToString().ToLowerInvariant()}"
            func_params_expand = "{Layout.FuncParamsExpand.ToString().ToLowerInvariant()}"
            prefer_binary_chain_operand_per_line = {Layout.PreferBinaryChainOperandPerLine.ToString().ToLowerInvariant()}

            [spacing]
            space_before_call_paren = {s.Call.ToString().ToLowerInvariant()}
            space_before_func_paren = {s.Function.ToString().ToLowerInvariant()}
            space_before_lambda_func_paren = {s.Lambda.ToString().ToLowerInvariant()}
            space_inside_parens = {s.Parens.ToString().ToLowerInvariant()}
            space_inside_brackets = {s.Brackets.ToString().ToLowerInvariant()}
            space_inside_braces = {s.Braces.ToString().ToLowerInvariant()}
            space_around_assign_operator = {s.Assign.ToString().ToLowerInvariant()}
            space_around_math_operator = {s.Math.ToString().ToLowerInvariant()}
            space_around_concat_operator = {s.Concat.ToString().ToLowerInvariant()}

            [comments]
            line_comment_min_spaces_before = {Layout.CommentSpaces}

            [output]
            end_of_line = "{eol}"
            quote_style = "{Layout.QuoteStyle}"
            """ + Environment.NewLine;
        return Layout.FinalNewline is bool flag ? result+"insert_final_newline = "+flag.ToString().ToLowerInvariant()+Environment.NewLine : result;
    }

    public static FormatterSettings Load(string path)
    {
        var text=File.ReadAllText(path);
        try
        {
            var result=Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".yaml" or ".yml" => Bind(YamlValues(text)),
                ".json" => Bind(JsonValues(text)),
                _ => Parse(text)
            };
            return result with {SourcePath=Path.GetFullPath(path)};
        }
        catch(Exception ex) when(ex is FormatException or JsonException or YamlException)
        { throw new FormatException($"{path}: {ex.Message}",ex); }
    }

    public static FormatterSettings ForFile(string file)
    {
        if (string.IsNullOrWhiteSpace(file)) return new();
        for (var dir=Directory.GetParent(Path.GetFullPath(file));dir!=null;dir=dir.Parent)
        foreach(var ext in new[]{"toml","json","yaml","yml"})
        foreach(var prefix in new[]{".luafmt.","luafmt."})
        {
            var path=Path.Combine(dir.FullName,prefix+ext);
            if(File.Exists(path)) return Load(path);
        }
        return new();
    }

    private static bool Known(string name) => name is "layout" or "output" or "indent" or "spacing" or "comments";
    public static FormatterSettings Parse(string text)
    {
        var doc=Toml.Parse(text);
        if(doc.HasErrors) throw new FormatException(string.Join("; ",doc.Diagnostics));
        var values=new List<(string,object)>();
        foreach(var (key,value) in doc.ToModel())
        {
            if(!Known(key)) continue;
            if(value is not TomlTable table) throw new FormatException("Invalid section: "+key);
            foreach(var item in table) values.Add((key+"."+item.Key,item.Value));
        }
        return Bind(values);
    }

    private static IEnumerable<(string,object)> JsonValues(string text)
    {
        using var doc=JsonDocument.Parse(text);
        if(doc.RootElement.ValueKind!=JsonValueKind.Object) throw new FormatException("Expected an object");
        foreach(var section in doc.RootElement.EnumerateObject())
        {
            if(!Known(section.Name)) continue;
            if(section.Value.ValueKind!=JsonValueKind.Object) throw new FormatException("Invalid section: "+section.Name);
            foreach(var item in section.Value.EnumerateObject())
            {
                object value=item.Value.ValueKind switch {
                    JsonValueKind.True or JsonValueKind.False=>item.Value.GetBoolean(),
                    JsonValueKind.Number when item.Value.TryGetInt64(out var n)=>n,
                    JsonValueKind.String=>item.Value.GetString(), _=>null };
                yield return (section.Name+"."+item.Name,value);
            }
        }
    }

    private static IEnumerable<(string,object)> YamlValues(string text)
    {
        var stream=new YamlStream();
        stream.Load(new StringReader(text));
        if(stream.Documents.Count!=1 || stream.Documents[0].RootNode is not YamlMappingNode root)
            throw new FormatException("Expected one YAML mapping");
        foreach(var pair in root.Children)
        {
            if(pair.Key is not YamlScalarNode section || !Known(section.Value)) continue;
            if(pair.Value is not YamlMappingNode map) throw new FormatException("Invalid section: "+section.Value);
            foreach(var item in map.Children)
            {
                if(item.Key is not YamlScalarNode key || item.Value is not YamlScalarNode scalar)
                    throw new FormatException("Expected a scalar formatter option");
                object value=scalar.Value;
                if(scalar.Style==ScalarStyle.Plain)
                {
                    if(bool.TryParse(scalar.Value,out var flag)) value=flag;
                    else if(long.TryParse(scalar.Value,out var number)) value=number;
                }
                yield return (section.Value+"."+key.Value,value);
            }
        }
    }

    private static FormatterSettings Bind(IEnumerable<(string,object)> values)
    {
        var current=new FormatterSettings();
        var layout=current.Layout;
        var s=layout.Spacing;
        var seen=new HashSet<string>();
        foreach(var (key,value) in values)
        {
            FormatException Invalid()=>new("Invalid or repeated formatter setting: "+key);
            if(!seen.Add(key)) throw Invalid();
            int Integer(int min=0,int max=int.MaxValue)=>value is long n && n>=min && n<=max ? (int)n : throw Invalid();
            bool Flag()=>value is bool b ? b : throw Invalid();
            string Word()=>value is string word ? word.ToLowerInvariant() : throw Invalid();
            LuaFormatter.Expansion Mode()=>Word() switch {"auto"=>LuaFormatter.Expansion.Auto,"never"=>LuaFormatter.Expansion.Never,"always"=>LuaFormatter.Expansion.Always,_=>throw Invalid()};
            switch(key)
            {
                case "indent.width": current=current with {Width=Integer(1,32)}; break;
                case "indent.kind": current=current with {Spaces=Word() switch {"space"=>true,"tab"=>false,_=>throw Invalid()}}; break;
                case "layout.max_line_width": current=current with {MaxLineWidth=Integer()}; break;
                case "layout.max_blank_lines": layout=layout with {MaxBlankLines=Integer()}; break;
                case "layout.table_expand": layout=layout with {TableExpand=Mode()}; break;
                case "layout.call_args_expand": layout=layout with {CallArgsExpand=Mode()}; break;
                case "layout.func_params_expand": layout=layout with {FuncParamsExpand=Mode()}; break;
                case "layout.prefer_binary_chain_operand_per_line": layout=layout with {PreferBinaryChainOperandPerLine=Flag()}; break;
                case "output.end_of_line": layout=layout with {Newline=Word() switch {"lf"=>"\n","crlf"=>"\r\n","preserve"=>null,_=>throw Invalid()}}; break;
                case "output.insert_final_newline": layout=layout with {FinalNewline=Flag()}; break;
                case "output.quote_style": layout=layout with {QuoteStyle=Word() is "single" or "double" or "preserve" ? Word() : throw Invalid()}; break;
                case "comments.line_comment_min_spaces_before": layout=layout with {CommentSpaces=Integer(0,1024)}; break;
                case "spacing.space_before_call_paren": s=s with {Call=Flag()}; break;
                case "spacing.space_before_func_paren": s=s with {Function=Flag()}; break;
                case "spacing.space_before_lambda_func_paren": s=s with {Lambda=Flag()}; break;
                case "spacing.space_inside_parens": s=s with {Parens=Flag()}; break;
                case "spacing.space_inside_brackets": s=s with {Brackets=Flag()}; break;
                case "spacing.space_inside_braces": s=s with {Braces=Flag()}; break;
                case "spacing.space_around_assign_operator": s=s with {Assign=Flag()}; break;
                case "spacing.space_around_math_operator": s=s with {Math=Flag()}; break;
                case "spacing.space_around_concat_operator": s=s with {Concat=Flag()}; break;
            }
        }
        return current with {Layout=layout with {Spacing=s}};
    }
}
