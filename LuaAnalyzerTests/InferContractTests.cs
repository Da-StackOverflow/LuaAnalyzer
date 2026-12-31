using System.Text.RegularExpressions;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;

public sealed class InferContractTests
{
    static readonly string Rust=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"InferUpstream.rs"));
    static readonly Dictionary<string,string> Inputs=Regex.Matches(Rust,@"(?ms)^    #\[test\]\s*fn (\w+)\(\) \{(.*?)^    \}")
        .ToDictionary(m=>m.Groups[1].Value,m=>Regex.Match(m.Groups[2].Value,"(?s)r#\"(.*?)\"#").Groups[1].Value);
    static readonly AnalyzerConfig Config=ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\"?.\"],\"diagnostics.enables\":[\"undefined-field\",\"assign-type-mismatch\"]}").WithStandardLibrary(false);
    [Fact] public void Snapshot()
    {
        Assert.Equal(12,Inputs.Count);
        Assert.Equal(14,Regex.Matches(Rust,@"assert(?:_eq)?!\(").Count);
        Assert.All(Inputs.Values,s=>Assert.False(string.IsNullOrWhiteSpace(s)));
    }
    [Theory]
    [InlineData("custom_binary","a ^ 1","AA")]
    [InlineData("issue_559","A","Origin")]
    [InlineData("issue_867","c","number")]
    [InlineData("intersection_call_infers_return_type","F()","string")]
    [InlineData("setmetatable_local_table_argument_keeps_table_shape","Foo","integer")]
    [InlineData("setmetatable_local_table_argument_keeps_table_shape","Bar","integer")]
    [InlineData("setmetatable_global_table_argument_does_not_use_global_shape","Foo","integer")]
    [InlineData("flow_assign_preserves_doc_type_on_infer_error","R","nil")]
    [InlineData("issue_1071_repeated_any_member_arithmetic_loads","c","any")]
    [InlineData("safe_nav","a",null)]
    public void Query(string name,string query,string expected)
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var ws=new Workspace([root],analyzerConfig:Config);
        LuaFile Add(string file,string text)=>ws.AddFile(Path.Combine(root,file+".lua"),text);
        var def=Add("definition",Inputs["test_"+name]);
        var result=Add("query","local t = "+query);
        var contract=expected==null?null:Add("type","---@type "+expected+"\nlocal t");
        ws.Analyze();
        var actual=result.Model.FindSymbol("t").Type;
        if(expected==null)
        {
            Assert.Contains(def.Model.SyntaxTree.Root.Descendants(),n=>n.SyntaxKind==LuaSyntaxKind.SafeIndexExpr);
            Assert.DoesNotContain(def.Model.Diagnostics,d=>d.Code=="syntax-error");
            Assert.True(actual is NullableType || actual is UnionType u && u.Types.Contains(LuaType.Nil),actual.DisplayName);
            return;
        }
        var want=contract.Model.FindSymbol("t").Type;
        Assert.Equal(expected,want.DisplayName);
        if(name.StartsWith("setmetatable_"))
        {
            Assert.NotEqual(LuaType.Unknown,actual);Assert.NotEqual(LuaType.Any,actual);
            Assert.Equal(name.StartsWith("setmetatable_local_"),contract.Model.IsAssignable(want,actual));
        }
        else Assert.Equal(want,actual);
    }
    [Theory]
    [InlineData("keeps_shared_return_when_arg_declines",true)]
    [InlineData("declines_when_declined_arg_returns_differ",false)]
    public void Replay(string suffix,bool success)
    {
        var model=SemanticModel.Analyze(Inputs["test_no_flow_overload_call_"+suffix],analyzerConfig:Config);
        var call=model.SyntaxTree.Root.Descendants().Single(n=>n.SyntaxKind==LuaSyntaxKind.CallExpr);
        Assert.Equal(success,model.TryInferWithoutFlow(call,out var type));
        if(success) Assert.Equal(LuaType.Boolean,type); else Assert.Null(type);
    }
    [Theory]
    [InlineData("undefined-field","b")]
    [InlineData("assign-type-mismatch","1")]
    public void FailedSlot(string code,string token)
    {
        var text=Inputs["test_infer_expr_list_types_tolerates_infer_failures"];
        var model=SemanticModel.Analyze(text,analyzerConfig:Config);
        Assert.Contains(model.Diagnostics,d=>d.Code==code && d.Range.Start==text.LastIndexOf(token,StringComparison.Ordinal));
    }
    [Theory]
    [InlineData("1",true)]
    [InlineData("'ok'",false)]
    public void MixedTargets(string value,bool mismatch)
    {
        var text="local t={}\n---@type string\nlocal y\nt.x,y=1,"+value;
        var model=SemanticModel.Analyze(text,analyzerConfig:Config);
        var errors=model.Diagnostics.Where(d=>d.Code=="assign-type-mismatch").ToArray();
        if(mismatch) Assert.Equal(text.Length-value.Length,Assert.Single(errors).Range.Start);
        else Assert.Empty(errors);
    }
    [Theory]
    [InlineData("unknown","unknown")]
    [InlineData("integer","integer")]
    [InlineData("string?","string?")]
    public void DeclarationNotFlow(string annotation,string expected)
    {
        var model=SemanticModel.Analyze("---@type "+annotation+"\nlocal v\nv=1\nlocal r=v",analyzerConfig:Config);
        var use=model.SyntaxTree.Root.Descendants().Last(n=>n.SyntaxKind==LuaSyntaxKind.NameExpr);
        Assert.True(model.TryInferWithoutFlow(use,out var t));Assert.Equal(expected,t.DisplayName);
    }
    [Theory]
    [InlineData("'key'","string")]
    [InlineData("2","boolean")]
    public void IntersectionOverloads(string arg,string expected)
    {
        var model=SemanticModel.Analyze("---@type (fun(x: string): string) & (fun(x: integer): boolean)\nlocal f\nlocal r=f("+arg+")",analyzerConfig:Config);
        Assert.Equal(expected,model.FindSymbol("r").Type.DisplayName);
    }
}
