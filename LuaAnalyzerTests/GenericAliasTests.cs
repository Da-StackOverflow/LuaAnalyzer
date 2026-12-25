using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class GenericAliasTests
{
    [Theory]
    [InlineData("Wrap<string>","string")]
    [InlineData("Wrap<Wrap<integer>>","integer")]
    [InlineData("List<boolean>","boolean[]")]
    [InlineData("List<List<string>>","string[][]")]
    [InlineData("Pair","string[]")]
    [InlineData("Pair<integer>","integer[]")]
    [InlineData("Pair<string,boolean>","boolean")]
    public void Substitute(string type,string expected)
    {
        var model=SemanticModel.Analyze("---@alias Wrap<T> T\n---@alias List<T> Wrap<T>[]\n---@alias Pair<T=string,U=T[]> U\n---@type "+type+"\nlocal x");
        Assert.Equal(expected,model.FindSymbol("x").Type.DisplayName);
    }
    [Fact]
    public void Constraint()
    {
        var m=SemanticModel.Analyze("---@alias Num<T:number> T\n---@type Num<string>\nlocal x\n---@type Num<integer>\nlocal y");
        Assert.Single(m.Diagnostics,d=>d.Code=="generic-constraint-mismatch");
    }
    [Fact]
    public void AcrossFiles()
    {
        var ws=new Workspace();
        ws.AddFile("/p/types.lua","---@alias Response<T> {data:T}");
        ws.AddFile("/p/app.lua","---@type Response<string>\nlocal x\nlocal y=x.data");
        ws.Analyze();
        Assert.Equal("string",ws.FindFile("/p/app.lua").Model.FindSymbol("y").Type.DisplayName);
    }
    [Fact]
    public void Cycle()
    {
        var m=SemanticModel.Analyze("---@alias A<T> B<T>\n---@alias B<T> A<T>\n---@type A<string>\nlocal x");
        Assert.IsType<GenericType>(m.FindSymbol("x").Type);
    }
}
