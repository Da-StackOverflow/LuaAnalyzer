using System.Text.Json;
using System.Text.Json.Nodes;
using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class DiagnosticSequenceTests
{
    [Fact]
    public void EnumDiagnosticSettingsKeepWireNames()
    {
        var json = JsonSerializer.Serialize(new { diagnostics = new { disable = new[] { DiagnosticCode.UndefinedGlobal, DiagnosticCode.AwaitInSync } } });
        var config = ProjectConfig.Parse(json);
        Assert.False(config.IsDiagnosticEnabled(DiagnosticCode.UndefinedGlobal));
        Assert.False(config.IsDiagnosticEnabled(DiagnosticCode.AwaitInSync));
        Assert.True(config.IsDiagnosticEnabled(DiagnosticCode.SyntaxError));
        Assert.Equal(DiagnosticSeverity.Error, config.GetSeverity(DiagnosticCode.SyntaxError));
        Assert.Contains("undefined-global", config.DisabledDiagnostics);
    }

    [Fact]
    public void DiagnosticNamesRoundTrip()
    {
        Assert.Equal(58,DiagnosticCodes.All.Count);
        foreach(var code in DiagnosticCodes.All)
        {
            Assert.Equal(code,DiagnosticCodes.Parse(code.GetName()));
            Assert.Equal(code,JsonSerializer.Deserialize<DiagnosticCode>(JsonSerializer.Serialize(code)));
        }
        Assert.Equal(DiagnosticCode.None,DiagnosticCodes.Parse("UndefinedGlobal"));
        Assert.Equal("read-only",DiagnosticCode.ReadOnly.GetName());
    }
    public static IEnumerable<object[]> Registry()
    {
        using var doc=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"DiagnosticRegistry.json")));
        foreach(var a in doc.RootElement.EnumerateArray()) yield return [a[0].GetString(),a[1].GetString(),a[2].GetString(),a[3].GetBoolean(),a[4].GetBoolean()];
    }
    [Theory,MemberData(nameof(Registry))]
    public void UpstreamDefaults(string variant,string name,string severity,bool before55,bool at55)
    {
        Assert.Equal(variant,DiagnosticCodes.Parse(name).ToString());
        Assert.Equal(name,Enum.Parse<DiagnosticCode>(variant).GetName());
        var older=AnalyzerConfig.AnalyzerDefaults(LuaAnalyzer.Parser.LuaLanguageLevel.Lua54);
        Assert.Equal(severity,older.GetSeverity(name).ToString());
        Assert.Equal(before55,older.IsDiagnosticEnabled(name));
        Assert.Equal(at55,AnalyzerConfig.AnalyzerDefaults(LuaAnalyzer.Parser.LuaLanguageLevel.Lua55).IsDiagnosticEnabled(name));
    }
    [Theory]
    [InlineData("zh-CN","未定义的全局变量: 未声明")]
    [InlineData("zh_HK","未定義的全局變量: 未声明")]
    [InlineData("en","undefined global variable: 未声明")]
    public void OriginalLocaleTemplates(string locale,string expected)
    {
        Assert.Equal(expected,DiagnosticMessages.Format("undefined global variable: %{name}",locale,("name","未声明")));
        Assert.Equal("%{index}",DiagnosticMessages.Format("%{name}",locale,("name","%{index}")));
    }
    [Theory]
    [InlineData("duplicate-index","Duplicate index 'x'.","重复定义的索引 `x`.")]
    [InlineData("duplicate-set-field","Duplicate field `x`.","重复定义的字段 `x`.")]
    [InlineData("cast-type-mismatch","Cannot cast 'A' to 'B'.","不能将 `A` 转换为 `B`。")]
    [InlineData("generic-constraint-mismatch","Type 'A' does not satisfy constraint 'B' for T.","泛型约束要求为 `B` 的子类, 但找到了 `A`.")]
    [InlineData("inject-field","No field 'x' on 'A'.","不能在 `A` 的引用中注入字段 `x` 。")]
    [InlineData("incomplete-signature-doc","Missing @param annotation for parameter `x` in function `f`.","不完整的签名。参数 `x` 缺少 @param 注解。")]
    [InlineData("incomplete-signature-doc","Missing @return annotation at index `2` in function `f`.","不完整的签名。第 `2` 个返回值缺少 @return 注解。")]
    public void RenderDiagnostic(string code,string message,string expected)
    {
        var issue=new SemanticDiagnostic { Code=code,Message=message,Range=default };
        Assert.Equal(expected,DiagnosticMessages.Render(issue,"zh-CN"));
        Assert.Equal(message,DiagnosticMessages.Render(issue,null));
    }
    [Fact]
    public void CancelledAndLibraryDiagnosticsDoNotPublish()
    {
        var ws=new Workspace(["/diagnostics"],analyzerConfig:ProjectConfig.Parse("{}"),libraryRoots:["/diagnostics/lib"]);
        var lib=ws.AddFile("/diagnostics/lib/m.lua","unknown_library()\nreturn {}");
        var main=ws.AddFile("/diagnostics/main.lua","unknown_main()");ws.Analyze();
        Assert.Null(ws.DiagnoseFile(lib.FileId));
        Assert.Null(ws.DiagnoseFile(main.FileId,new CancellationToken(true)));
        Assert.Single(ws.Diagnostics,d=>d.Code=="undefined-global");
        Assert.Single(ws.DiagnoseFile(main.FileId),d=>d.Code=="undefined-global");
    }
    public static IEnumerable<object[]> Cases()
    {
        using var data=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"DiagnosticSequences.json")));
        foreach(var row in data.RootElement.EnumerateArray()) yield return [row.GetProperty("id").GetString(),row.GetRawText()];
    }
    [Theory,MemberData(nameof(Cases))]
    public void Sequence(string id,string json)
    {
        using var doc=JsonDocument.Parse(json);
        var row=doc.RootElement;
        var actions=row.GetProperty("actions").EnumerateArray().ToArray();
        var config=JsonNode.Parse(row.GetProperty("config").GetRawText());
        var codes=actions.Where(a=>a[0].GetString()=="diagnostic").Select(a=>a[2].GetString()).Distinct().ToArray();
        foreach(var code in codes) Assert.NotEqual(DiagnosticCode.None,DiagnosticCodes.Parse(code));
        config["diagnostics"]=JsonSerializer.SerializeToNode(new {enables=codes,disable=DiagnosticCodes.All.Select(c=>c.GetName()).Except(codes).ToArray()});
        var options=ProjectConfig.Parse(config.ToJsonString()).WithStandardLibrary(row.GetProperty("std").GetBoolean());
        string[] libs=row.TryGetProperty("library",out var lib)?["/diagnostics/"+lib.GetString()]:[];
        Workspace Create()=>new Workspace(["/diagnostics"],analyzerConfig:options,libraryRoots:libs);
        var ws=Create();int counter=0;
        LuaFile Add(string source,string path=null)=>ws.AddFile("/diagnostics/"+(path??$"virtual_{counter++}.lua"),source);
        foreach(var a in actions)
        {
            var kind=a[0].GetString();var src=a[1].GetString();
            if(kind=="reset"){ws=Create();counter=0;continue;}
            if(kind=="def"){Add(src);continue;}
            var expected=a[2].GetString();
            if(kind=="file"){Add(src,expected);continue;}
            if(kind is "initializer" or "property")
            {
                var unit=Add(src);ws.Analyze();var model=unit.Model;var builder=model.Builder;
                if(kind=="initializer")
                {
                    var target=model.SyntaxTree.Root.Descendants().Single(n=>n.SyntaxKind==LuaAnalyzer.Parser.LuaSyntaxKind.NameExpr);
                    Assert.Equal(expected,builder.CallabilityDiagnostic(target)?.Code);
                    continue;
                }
                var name=a[3].GetString();
                switch(expected)
                {
                    case "type_decl_deprecated": Assert.NotNull(builder.DeprecatedType(name));break;
                    case "type_decl_description": Assert.Equal(a[4].GetString(),builder.TypeDescription(name));break;
                    case "type_decl_deprecated_message": Assert.Equal(a[4].GetString(),builder.DeprecatedType(name));break;
                    case "lua_decl_deprecated": Assert.NotNull(builder.DeprecatedDeclaration(Assert.Single(model.RootScope.Symbols,s=>s.Kind==SymbolKind.Local && s.Name==name)));break;
                    case "field_deprecated": Assert.NotNull(builder.DeprecatedField(name,a[4].GetString()));break;
                    default:throw new InvalidDataException(expected);
                }
                continue;
            }
            if(kind is "display" or "expr_ty")
            {
                var use=Add("local t = "+src);var type=Add("---@type "+expected+"\nlocal t");ws.Analyze();
                var actual=use.Model.FindSymbol("t").Type;var want=type.Model.FindSymbol("t").Type;
                if(kind=="display") Assert.Equal(want.HumanizeType(),actual.HumanizeType());else Assert.Equal(want,actual);
                continue;
            }
            Assert.Equal("diagnostic",kind);
            var file=Add(src,a.GetArrayLength()>6?a[6].GetString():null);ws.Analyze();
            var modelForRule=codes.Length==1 ? file.Model : new SemanticBuilder(file.Model.SyntaxTree,options.WithOnlyDiagnostic(DiagnosticCodes.Parse(expected))).Build(ws,ws.Symbols,file.Path);
            var hits=modelForRule.Diagnostics.Where(d=>d.Code==expected).ToArray();
            Assert.True(a[3].GetBoolean()==(hits.Length>0),$"{id}: {expected} expected={a[3]}\n{src}\n{string.Join("; ",hits.Select(d=>d.Message))}");
            if(a.GetArrayLength()>4 && a[4].ValueKind==JsonValueKind.Number) Assert.Equal(a[4].GetInt32(),hits.Length);
            if(a.GetArrayLength()>5) foreach(var part in a[5].EnumerateArray()) Assert.Contains(part.GetString(),hits.First().Message);
        }
    }
}
