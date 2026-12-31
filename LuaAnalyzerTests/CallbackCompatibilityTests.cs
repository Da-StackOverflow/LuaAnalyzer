using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class CallbackCompatibilityTests
{
    [Fact]
    public void IdenticalDisplaysDoNotHideCallableRequirements()
    {
        var required = new FunctionType([], [LuaType.Integer]) { Overloads = [new FunctionType([], [LuaType.String])] };
        var supplied = new FunctionType([], [LuaType.Integer]);
        Assert.False(TypeCheck.IsAssignable(required, supplied));
        Assert.False(TypeCheck.IsAssignable(new ObjectType([]) { CallSignature = required }, new ObjectType([])));
        Assert.True(TypeCheck.IsAssignable(supplied, required));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true)]
    public void StructuralFieldOptionality(bool expectedOptional, bool actualOptional, bool valid)
    {
        var target = new ObjectType([new ObjectField("x", LuaType.Number, expectedOptional)]);
        var source = new ObjectType([new ObjectField("x", LuaType.Integer, actualOptional), new ObjectField("extra", LuaType.String)]);
        Assert.Equal(valid, TypeCheck.IsAssignable(target, source));
    }

    [Fact]
    public void NullableSourcesRequireBothBranches()
    {
        var source = new NullableType(LuaType.Integer);
        Assert.False(TypeCheck.IsAssignable(LuaType.Nil, source));
        Assert.False(TypeCheck.IsAssignable(LuaType.Number, source));
        Assert.True(TypeCheck.IsAssignable(new NullableType(LuaType.Number), source));
        Assert.True(TypeCheck.IsAssignable(LuaType.UnionOf(LuaType.Number, LuaType.Nil), source));
    }

    [Fact]
    public void StructuralCompatibilityChecksAllSlots()
    {
        var pair = new TupleType([LuaType.Integer, new LiteralType(2L)]);
        Assert.True(TypeCheck.IsAssignable(new ArrayType(LuaType.Number), pair));
        Assert.True(TypeCheck.IsAssignable(new TupleType([LuaType.Number, LuaType.Integer]), pair));
        Assert.False(TypeCheck.IsAssignable(new TupleType([LuaType.Integer]), pair));
        Assert.False(TypeCheck.IsAssignable(new ArrayType(LuaType.String), pair));
        Assert.False(TypeCheck.IsAssignable(new ObjectType([new ObjectField("x", LuaType.Number)]), new ObjectType([])));
    }

    [Theory]
    [InlineData("fun(x:number):integer", true)]
    [InlineData("fun(x:string):integer", false)]
    [InlineData("fun(x:number):boolean", false)]
    public void Argument(string source, bool valid)
    {
        var src = $"---@type {source}\nlocal cb\n---@param action fun(x:integer):number\nlocal function run(action) end\nrun(cb)";
        var ds = SemanticModel.Analyze(src, analyzerConfig:new AnalyzerConfig()).Diagnostics;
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
        var ds = SemanticModel.Analyze(src, analyzerConfig:new AnalyzerConfig()).Diagnostics;
        if (valid) Assert.DoesNotContain(ds,d=>d.Code=="assign-type-mismatch");
        else Assert.Single(ds,d=>d.Code=="assign-type-mismatch");
    }
}
