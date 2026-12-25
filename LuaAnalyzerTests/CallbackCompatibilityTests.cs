using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class CallbackCompatibilityTests
{
    [Theory]
    [InlineData("fun(x:number):integer", true)]
    [InlineData("fun(x:string):integer", false)]
    [InlineData("fun(x:number):boolean", false)]
    public void Argument(string source, bool valid)
    {
        var src = $"---@type {source}\nlocal cb\n---@param action fun(x:integer):number\nlocal function run(action) end\nrun(cb)";
        var ds = SemanticModel.Analyze(src, emmyrc:new Emmyrc()).Diagnostics;
        if (valid) Assert.DoesNotContain(ds,d=>d.Code=="param-type-mismatch");
        else Assert.Equal(src.LastIndexOf("cb",StringComparison.Ordinal), Assert.Single(ds,d=>d.Code=="param-type-mismatch").Range.Start);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VariadicResults(bool valid)
    {
        var contract = new FunctionType([], [new VariadicType(LuaType.Number)]);
        var impl = new FunctionType([], [LuaType.Integer, valid ? LuaType.Number : LuaType.String]);
        Assert.Equal(valid, TypeCheck.IsAssignable(contract, impl));
    }

    [Theory]
    [InlineData("fun(x:number):integer", "fun(x:integer):number", true)]
    [InlineData("fun(x:integer):integer", "fun(x:number):integer", false)]
    [InlineData("fun(x:string):integer", "fun(x:number):integer", false)]
    [InlineData("fun(x:number):string", "fun(x:number):integer", false)]
    [InlineData("fun(x:number,y:string):integer", "fun(x:number):integer", false)]
    [InlineData("fun(x:number,y?:string):integer", "fun(x:number):integer", true)]
    [InlineData("fun():integer", "fun(x:number):integer", true)]
    [InlineData("fun(x:number):integer", "fun(x?:number):integer", false)]
    public void Assignment(string source, string contract, bool valid)
    {
        var src = $"---@type {source}\nlocal cb\n---@type {contract}\nlocal f=cb";
        var ds = SemanticModel.Analyze(src, emmyrc:new Emmyrc()).Diagnostics;
        if (valid) Assert.DoesNotContain(ds,d=>d.Code=="assign-type-mismatch");
        else Assert.Single(ds,d=>d.Code=="assign-type-mismatch");
    }
}
