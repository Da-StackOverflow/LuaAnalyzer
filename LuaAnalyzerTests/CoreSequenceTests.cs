using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using System.Text.Json;
namespace LuaAnalyzer.Tests;

public class CoreSequenceTests
{
    public static IEnumerable<object[]> Cases()
    {
        using var data=JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"CoreSequences.json")));
        foreach(var row in data.RootElement.EnumerateArray()) yield return [row.GetProperty("id").GetString(),row.GetRawText()];
    }
    static IEnumerable<LuaType> Members(LuaType type)
    {
        if(type is UnionType u) return u.Types.SelectMany(Members);
        if(type is NullableType n) return Members(n.Inner).Append(LuaType.Nil);
        return [type];
    }
    [Theory,MemberData(nameof(Cases))]
    public void Sequence(string id,string json)
    {
        using var data=JsonDocument.Parse(json);
        var row=data.RootElement;
        var actions=row.GetProperty("actions").EnumerateArray().ToArray();
        var config=ProjectConfig.Parse(JsonSerializer.Serialize(new {runtime=row.TryGetProperty("runtime",out var version)?new {version=version.GetString()}:null,strict=row.TryGetProperty("strictIndex",out var strict)?new {arrayIndex=strict.GetBoolean()}:null,diagnostics=new {enables=actions.Where(a=>a[0].GetString()=="diagnostic").Select(a=>a[2].GetString()).Distinct().ToArray()}})).WithStandardLibrary(row.GetProperty("std").GetBoolean());
        var ws=new Workspace(["/sequence"],analyzerConfig:config);
        int counter=0;
        LuaFile Add(string text)=>ws.AddFile($"/sequence/virtual_{counter++}.lua",text);
        foreach(var action in actions)
        {
            var kind=action[0].GetString();var input=action[1].GetString();
            if(kind=="reset") { ws=new Workspace(["/sequence"],analyzerConfig:config);counter=0;continue; }
            if(kind=="smoke") { var unit=Add(input);ws.Analyze();Assert.NotNull(unit.Model);continue; }
            if(kind=="def") { Add(input);continue; }
            var expected=action[2].GetString();
            if(kind=="file") { ws.AddFile("/sequence/"+expected,input);continue; }
            if(kind=="diagnostic")
            {
                var file=Add(input);ws.Analyze();
                Assert.True(action[3].GetBoolean()==file.Model.Diagnostics.Any(d=>d.Code==expected),$"{id}: {expected} expected={action[3]}\n{input}");
                continue;
            }
            if(kind is "last" or "localType")
            {
                var file=Add(input);ws.Analyze();var wantText=action[3].GetString();
                var type=kind=="localType" && file.Model.FindSymbol(expected)?.DeclarationType is {} declared ? declared : kind=="last"?file.Model.TypeAtReference(file.Model.SyntaxTree.Root.Descendants().Last(n=>n.SyntaxKind==LuaSyntaxKind.NameExpr && n.NameText()==expected)):
                    file.Model.RootScope.InnermostAt(input.IndexOf(expected+" =",StringComparison.Ordinal)).Lookup(expected)?.Type;
                Assert.NotNull(type);
                if(wantText=="MyClass") Assert.Contains(wantText,type.HumanizeType()); else Assert.Equal(wantText,type.HumanizeType());
                continue;
            }
            if(kind=="signature")
            {
                var file=Add(input);var use=Add("local t = "+expected);ws.Analyze();
                Assert.IsType<FunctionType>(use.Model.FindSymbol("t").Type);
                var origin=ws.FindMethodOrigin(expected);Assert.NotNull(origin);Assert.Equal(file.Path,origin.FilePath);
                Assert.Equal(int.Parse(action[3].GetString()),origin.Range.Start);continue;
            }
            if(kind=="origin")
            {
                var defs=ws.AddFile("/sequence/defs.lua",input);var main=ws.AddFile("/sequence/main.lua","local main = 1");ws.Analyze();
                var origin=ws.FindFieldOrigin(main,defs.FileId,input.LastIndexOf("fn =",StringComparison.Ordinal));
                Assert.NotNull(origin);Assert.Equal(expected,origin.Name);Assert.Equal(defs.Path,origin.FilePath);Assert.Contains("@field",input[..origin.Range.End]);Assert.True(origin.Range.Start<input.IndexOf("local function",StringComparison.Ordinal));continue;
            }
            var query=Add("local t = "+input);
            var target=kind is "expr_ty" or "bound" or "assignable" or "notType"?Add("---@type "+expected+"\nlocal t"):null;
            if(kind=="same") target=Add("local t = "+expected);
            ws.Analyze();var actual=query.Model.FindSymbol("t").Type;
            if(kind=="parameter")
            {
                var union=Assert.IsType<UnionType>(actual);var method=Assert.IsType<FunctionType>(union.Types.Last());
                var param=Assert.Single(method.Params,p=>p.Name==expected);
                Assert.True(Members(param.Type).ToHashSet().SetEquals([LuaType.String,LuaType.Number]));continue;
            }
            if(kind=="function") { Assert.True(actual is FunctionType || actual.Equals(LuaType.Function));continue; }
            if(kind=="integer") { Assert.True(actual.Equals(LuaType.Integer) || actual is LiteralType {Value:int or long});continue; }
            if(kind=="excludesDetailed") { Assert.DoesNotContain(expected,query.Model.HumanizeTypeDetailed(query.Model.FindSymbol("t")));continue; }
            if(kind=="same") { Assert.Equal(target.Model.FindSymbol("t").Type,actual);continue; }
            if(kind=="contains") { Assert.Equal(action[3].GetBoolean(),actual.HumanizeType().Contains(expected,StringComparison.Ordinal));continue; }
            if(kind=="notType") { Assert.False(Members(target.Model.FindSymbol("t").Type).ToHashSet().SetEquals(Members(actual)));continue; }
            if(kind=="assignable") Assert.Equal(action[3].GetBoolean(),query.Model.IsAssignable(actual,target.Model.FindSymbol("t").Type));
            else if(kind=="detailed") Assert.Equal(expected,query.Model.HumanizeTypeDetailed(query.Model.FindSymbol("t")));
            else if(kind=="display") Assert.Equal(expected,actual.HumanizeType());
            else if(kind=="bound") Assert.Equal(target.Model.FindSymbol("t").Type.HumanizeType(),actual.HumanizeType());
            else
            {
                Assert.Equal("expr_ty",kind);
                var want=target.Model.FindSymbol("t").Type;
                Assert.True(Members(want).ToHashSet().SetEquals(Members(actual)),$"{id}: {input} expected={expected} bound={want} actual={actual}");
            }
        }
    }
}
