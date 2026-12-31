using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using System.Text.Json.Nodes;
namespace LuaAnalyzer.Tests;

public sealed class TypeContractTests
{
    static readonly JsonArray Corpus=JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"TypeCheckUpstream.json"))).AsArray();
    public static IEnumerable<object[]> Cases()=>Corpus.Select(r=>new object[]{(string)r[0]});

    [Theory,MemberData(nameof(Cases))]
    public void Original(string id)
    {
        var row=Corpus.Single(r=>(string)r[0]==id);
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var cfg=ProjectConfig.Parse("{\"diagnostics.enables\":[\"param-type-mismatch\",\"assign-type-mismatch\"]}").WithStandardLibrary((bool)row[1]);
        var ws=new Workspace([root],analyzerConfig:cfg);
        LuaFile Add(string name,string text)=>ws.AddFile(Path.Combine(root,name),text);
        foreach(var def in row[2].AsArray()) Add((string)def[0],(string)def[1]);
        if((string)row[3]=="diagnostic")
        {
            var query=Add("query.lua",(string)row[4][1]);ws.Analyze();
            var hits=query.Model.Diagnostics.Where(d=>d.Code==(string)row[4][0]).ToArray();
            Assert.True((bool)row[6]==(hits.Length!=0),id+" "+row[4]+" "+string.Join("; ",hits.Select(d=>d.Message)));
            return;
        }
        LuaFile Operand(string name,JsonNode op)=>Add(name,(string)op[0]=="ty"?"---@type "+(string)op[1]+"\nlocal t":"local t = "+(string)op[1]);
        var left=Operand("left.lua",row[4]);var right=Operand("right.lua",row[5]);ws.Analyze();
        LuaType Value(LuaFile file,JsonNode op)
        {
            if((string)op[0]=="expr_ty" && ((string)op[1]).StartsWith('{'))
            {
                var expr=file.Model.SyntaxTree.Root.Descendants().First(n=>n.SyntaxKind is LuaSyntaxKind.TableObjectExpr or LuaSyntaxKind.TableArrayExpr or LuaSyntaxKind.TableEmptyExpr);
                return Assert.IsType<ObjectType>(file.Model.InferValue(expr));
            }
            return file.Model.FindSymbol("t").Type;
        }
        var target=Value(left,row[4]);var source=Value(right,row[5]);
        if((string)row[3]=="equal")
        {
            Assert.Equal((string)row[5][1],source.DisplayName);
            Assert.Equal(source,target);
            if(source.Equals(LuaType.Unknown)) Assert.Contains(ws.FindFile(Path.Combine(root,"def.lua")).Model.RootScope.Symbols,s=>s.Name==(string)row[4][1] && s.Kind==SymbolKind.Global);
            return;
        }
        Assert.NotEqual(LuaType.Unknown,target);Assert.NotEqual(LuaType.Unknown,source);
        Assert.True(left.Model.IsAssignable(target,source)==(bool)row[6],$"{id}: {target.DisplayName} <- {source.DisplayName}, expected {row[6]}");
    }

    private static readonly Lazy<SemanticModel> Probe=new(()=>SemanticModel.Analyze(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"TypeContracts.lua")),analyzerConfig:new AnalyzerConfig()));
    [Theory]
    [InlineData("first","Holder<string>")]
    [InlineData("second","NumberHolder")]
    [InlineData("goodB","StringHolderWith<table>")]
    [InlineData("label","string")]
    [InlineData("size","number")]
    [InlineData("enabled","boolean")]
    [InlineData("arrayElement","integer")]
    [InlineData("packedKey","integer")]
    [InlineData("packedValue","integer")]
    [InlineData("tupleKey","integer")]
    [InlineData("tupleValue","string | number")]
    [InlineData("recovered","[string, number]")]
    [InlineData("capture","string?")]
    public void ExactType(string name,string expected)=>Assert.Equal(expected,Probe.Value.FindSymbol(name).Type.DisplayName);

    [Theory]
    [InlineData("'text',42",false)]
    [InlineData("'text',false",true)]
    [InlineData("42,42",true)]
    public void MultiAnnotationDiagnostics(string values,bool expected)
    {
        var model=SemanticModel.Analyze("---@type string, integer\nlocal a,b="+values,analyzerConfig:ProjectConfig.Parse("{\"diagnostics.enables\":[\"assign-type-mismatch\"]}"));
        Assert.Equal(expected,model.Diagnostics.Any(d=>d.Code=="assign-type-mismatch"));
    }

    [Theory]
    [InlineData("{ [1]: number }","[integer]",true)]
    [InlineData("{ [1]: string }","[integer]",false)]
    [InlineData("{ [2]: number }","[integer]",false)]
    [InlineData("{ [0]: number }","[integer]",false)]
    [InlineData("table<integer,number>","[integer,number]",true)]
    [InlineData("table<integer,number>","[integer,string]",false)]
    [InlineData("table<string,number>","[number]",false)]
    [InlineData("table<integer,number>","integer[] & {n:integer}",true)]
    public void TupleAndMap(string expected,string actual,bool matches)
    {
        var model=SemanticModel.Analyze("---@type "+expected+", "+actual+"\nlocal a,b");
        Assert.Equal(matches,model.IsAssignable(model.FindSymbol("a").Type,model.FindSymbol("b").Type));
    }

    [Theory]
    [InlineData("table","integer")]
    [InlineData("math","boolean")]
    [InlineData("SharedApi","string")]
    public void ExtensionLifecycle(string owner,string type)
    {
        var ws=new Workspace(["/proj"]);
        string Def(string result)=>"---@return "+result+"\nfunction "+owner+".readValue() end";
        var client=ws.AddFile("/proj/client.lua","local answer="+owner+".readValue()");
        var provider=ws.AddFile("/proj/lib.lua",Def(type));
        var shadow=ws.AddFile("/proj/shadow.lua","local "+owner+"={}\nlocal answer="+owner+".readValue()");
        ws.Analyze();
        Assert.Equal(type,client.Model.FindSymbol("answer").Type.DisplayName);
        Assert.NotEqual(type,shadow.Model.FindSymbol("answer").Type.DisplayName);
        var prefix=owner+".";
        Assert.Contains(new LanguageService(ws).CompleteInText(prefix,prefix.Length),c=>c.Label=="readValue");
        ws.AddFile(provider.Path,Def("number"));ws.AnalyzeFile(provider.Path);
        Assert.Equal("number",client.Model.FindSymbol("answer").Type.DisplayName);
        ws.RemoveFile(provider.Path);ws.AnalyzeFile(provider.Path);
        Assert.Equal("unknown",client.Model.FindSymbol("answer").Type.DisplayName);
        Assert.DoesNotContain(new LanguageService(ws).CompleteInText(prefix,prefix.Length),c=>c.Label=="readValue");
    }
}
