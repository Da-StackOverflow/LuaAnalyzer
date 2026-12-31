using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class SequenceContractTests
{
    [Theory]
    [InlineData("table.insert(a,1,false)","a[2]()","integer")]
    [InlineData("table.remove(a,1)","a[1]()","string")]
    [InlineData("local f=table.remove(a,1)","f()","integer")]
    [InlineData("local f=table.remove(a)","f()","string")]
    public void ShiftFunctions(string operation,string expr,string expected)
    {
        var src="local a={function() return 42 end,function() return 's' end} "+operation+" local r="+expr;
        Assert.Equal(expected,SemanticModel.Analyze(src).FindSymbol("r").Type.DisplayName);
    }

    [Fact]
    public void Comparator()
    {
        const string src="local a={{rank=2},{rank=1}} table.sort(a,function(x,y) return x.rank<y.rank end)";
        var service=new LanguageService(new Workspace());
        foreach(var name in new[]{"x.rank","y.rank"})
            Assert.Contains("rank: integer",service.HoverInText(src,src.IndexOf(name)).Type.DisplayName);
    }

    [Theory]
    [InlineData("a[1]","integer | string")]
    [InlineData("b[2]","integer | string")]
    [InlineData("a.tag","true")]
    public void Sorted(string expr,string expected)
    {
        var src="local a={1,'s',tag=true} local b=a table.sort(b,function(x,y) return tostring(x)<tostring(y) end) local r="+expr;
        Assert.Equal(expected,SemanticModel.Analyze(src).FindSymbol("r").Type.DisplayName);
    }

    [Theory]
    [InlineData("{'s',42}","",0)]
    [InlineData("{'s',false}","",1)]
    [InlineData("{false,'s',42}",",',',2,3",0)]
    [InlineData("{'s',{},42}",",',',1,2",1)]
    [InlineData("{false}",",',',2,1",0)]
    [InlineData("{1,2}",",',',1,3",1)]
    public void Concat(string data, string bounds, int errors)
    {
        var m=SemanticModel.Analyze("local a="+data+" local r=table.concat(a"+bounds+")",analyzerConfig:new AnalyzerConfig());
        Assert.Equal("string",m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code=="redundant-parameter");
        Assert.Equal(errors,m.Diagnostics.Count(d=>d.Code=="param-type-mismatch"));
    }
}
