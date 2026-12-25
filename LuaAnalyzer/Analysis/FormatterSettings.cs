namespace LuaAnalyzer.Analysis;

// Scalar subset of luafmt.toml. Unimplemented sections do not override layout settings.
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
        return $"""
            [indent]
            kind = "{(Spaces ? "space" : "tab") }"
            width = {Width}

            [layout]
            max_line_width = {MaxLineWidth}
            max_blank_lines = {Layout.MaxBlankLines}
            table_expand = "{Layout.TableExpand.ToString().ToLowerInvariant()}"
            call_args_expand = "{Layout.CallArgsExpand.ToString().ToLowerInvariant()}"
            func_params_expand = "{Layout.FuncParamsExpand.ToString().ToLowerInvariant()}"
            prefer_binary_chain_operand_per_line = {Layout.PreferBinaryChainOperandPerLine.ToString().ToLowerInvariant()}

            [output]
            end_of_line = "{eol}"
            """ + Environment.NewLine;
    }

    public static FormatterSettings Load(string path)
    {
        var text=File.ReadAllText(path);
        if(Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase))
        {
            using var doc=System.Text.Json.JsonDocument.Parse(text);
            if(doc.RootElement.ValueKind!=System.Text.Json.JsonValueKind.Object) throw new FormatException("Expected a JSON configuration object");
            var lines=new List<string>();
            foreach(var section in doc.RootElement.EnumerateObject())
            {
                if(section.Name is not ("layout" or "indent" or "output")) continue;
                if(section.Value.ValueKind!=System.Text.Json.JsonValueKind.Object) throw new FormatException("Invalid section: "+section.Name);
                foreach(var item in section.Value.EnumerateObject())
                {
                    if(!item.Name.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_')) throw new FormatException("Invalid key: "+item.Name);
                    lines.Add(section.Name+"."+item.Name+" = "+item.Value.GetRawText());
                }
            }
            text=string.Join('\n',lines);
        }
        else if(Path.GetExtension(path).ToLowerInvariant() is ".yaml" or ".yml")
            throw new FormatException("Unsupported formatter config: "+path);
        return Parse(text) with {SourcePath=Path.GetFullPath(path)};
    }

    public static FormatterSettings ForFile(string file)
    {
        if (string.IsNullOrWhiteSpace(file)) return new();
        for (var dir=Directory.GetParent(Path.GetFullPath(file));dir!=null;dir=dir.Parent)
        foreach (var name in new[]{".luafmt.toml","luafmt.toml"})
        {
            var path=Path.Combine(dir.FullName,name);
            if (!File.Exists(path)) continue;
            try { return Parse(File.ReadAllText(path)) with {SourcePath=path}; }
            catch (FormatException ex) { throw new FormatException($"{path}: {ex.Message}",ex); }
        }
        return new();
    }

    public static FormatterSettings Parse(string text)
    {
        var current=new FormatterSettings();
        var seen=new HashSet<string>();
        var section="";
        int number=0;
        using var reader=new StringReader(text);
        while (reader.ReadLine() is string raw)
        {
            number++;
            var line=raw.Split('#',2)[0].Trim();
            if (line.Length==0) continue;
            if (line.StartsWith('[') && line.EndsWith(']')) { section=line[1..^1].Trim()+"."; continue; }
            int equals=line.IndexOf('=');
            if (equals<1) { if (section is "layout." or "indent." or "output.") throw new FormatException($"line {number}: expected key = value"); continue; }
            var key=section+line[..equals].Trim();
            var value=line[(equals+1)..].Trim();
            FormatException Invalid()=>new($"line {number}: invalid or repeated {key}");
            int Integer(int min=0,int max=int.MaxValue)=>int.TryParse(value,out var n) && n>=min && n<=max ? n : throw Invalid();
            string Word()=>value.Length>=2 && value[0] is '\'' or '"' && value[^1]==value[0] ? value[1..^1].ToLowerInvariant() : throw Invalid();
            LuaFormatter.Expansion Mode()=>Word() switch {"auto"=>LuaFormatter.Expansion.Auto,"never"=>LuaFormatter.Expansion.Never,"always"=>LuaFormatter.Expansion.Always,_=>throw Invalid()};
            var layout=current.Layout;
            switch(key)
            {
                case "indent.width": current=current with {Width=Integer(1,32)}; break;
                case "indent.kind": current=current with {Spaces=Word() switch {"space"=>true,"tab"=>false,_=>throw Invalid()}}; break;
                case "layout.max_line_width": current=current with {MaxLineWidth=Integer()}; break;
                case "layout.max_blank_lines": layout=layout with {MaxBlankLines=Integer()}; break;
                case "layout.table_expand": layout=layout with {TableExpand=Mode()}; break;
                case "layout.call_args_expand": layout=layout with {CallArgsExpand=Mode()}; break;
                case "layout.func_params_expand": layout=layout with {FuncParamsExpand=Mode()}; break;
                case "layout.prefer_binary_chain_operand_per_line": layout=layout with {PreferBinaryChainOperandPerLine=value switch {"true"=>true,"false"=>false,_=>throw Invalid()}}; break;
                case "output.end_of_line": layout=layout with {Newline=Word() switch {"lf"=>"\n","crlf"=>"\r\n","preserve"=>null,_=>throw Invalid()}}; break;
                default: continue;
            }
            if(!seen.Add(key)) throw Invalid();
            current=current with {Layout=layout};
        }
        return current;
    }
}
