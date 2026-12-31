using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public sealed class PackOperatorTests
{
    private static readonly Lazy<SemanticModel> Model = new(() => SemanticModel.Analyze(
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"PackOperators.lua")),analyzerConfig:new AnalyzerConfig()));

    [Theory]
    [InlineData("second","integer")]
    [InlineData("third","string")]
    [InlineData("last","string")]
    [InlineData("count","3")]
    [InlineData("zero","unknown")]
    [InlineData("outside","true")]
    [InlineData("negative","true")]
    [InlineData("other","integer")]
    [InlineData("a","string")]
    [InlineData("b","integer")]
    [InlineData("c","boolean")]
    [InlineData("x","1")]
    [InlineData("y","\"two\"")]
    [InlineData("z","true")]
    [InlineData("first","string | nil")]
    [InlineData("more","string | nil")]
    [InlineData("left","string")]
    [InlineData("right","integer")]
    [InlineData("explicitA","string")]
    [InlineData("explicitB","number")]
    [InlineData("oa","1")]
    [InlineData("ob","2")]
    [InlineData("oc","3")]
    [InlineData("tailA","integer")]
    [InlineData("tailB","boolean")]
    [InlineData("past","unknown")]
    [InlineData("literalTail","2")]
    [InlineData("mapA","boolean | nil")]
    [InlineData("mapB","boolean | nil")]
    [InlineData("methodA","1")]
    [InlineData("methodB","2")]
    [InlineData("selfA","PackObj")]
    [InlineData("selfB","PackObj")]
    [InlineData("dotA","1")]
    [InlineData("dotB","2")]
    public void ReturnSlot(string name,string expected) =>
        Assert.Equal(expected,Model.Value.FindSymbol(name).Type.DisplayName);
}
