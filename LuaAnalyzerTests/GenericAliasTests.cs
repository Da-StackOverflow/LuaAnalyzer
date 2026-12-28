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
    [Theory]
    [InlineData("T=T", "T", "Box", "unknown")]
    [InlineData("T=U,U=T", "T", "Box", "unknown")]
    [InlineData("T=U,U=T", "U", "Box", "unknown")]
    [InlineData("T=U,U=string", "T", "Box", "string")]
    [InlineData("T=U[],U=integer", "T", "Box", "integer[]")]
    [InlineData("T=U,U=T", "U", "Box<boolean>", "boolean")]
    public void ResolvesDefaultDependencies(string parameters, string body, string instance, string expected)
    {
        var model = SemanticModel.Analyze($"---@alias Box<{parameters}> {body}\n---@type {instance}\nlocal x");
        Assert.Equal(expected, model.FindSymbol("x").Type.DisplayName);
    }

    [Theory]
    [InlineData("'one', A", false)]
    [InlineData("'two', A", true)]
    [InlineData("'one'", false)]
    [InlineData("'two'", true)]
    public void LaterKeyConstraint(string arguments, bool invalid)
    {
        var code = "---@class A\n---@field one 1\n\n---@alias B<K extends keyof T,T=A> T[K]\n" +
            $"---@type B<{arguments}>\nlocal result";
        var model = SemanticModel.Analyze(code);
        var issues = model.Diagnostics.Where(d => d.Code == "generic-constraint-mismatch").ToArray();
        if (invalid) Assert.Equal(code.LastIndexOf("'two'", StringComparison.Ordinal), Assert.Single(issues).Range.Start);
        else { Assert.Empty(issues); Assert.Equal("1", model.FindSymbol("result").Type.DisplayName); }
    }

    [Theory]
    [InlineData("A<T=string>", "B<U=A>", "B", "B<A<string>>")]
    [InlineData("B<U=A>", "A<T=string>", "B", "B<A<string>>")]
    [InlineData("A<T=B>", "B<U=A>", "A", "A<B>")]
    [InlineData("A<T=T>", "B<U=integer>", "A", "A<unknown>")]
    [InlineData("A<T,U=string>", "B<U=integer>", "A", "any")]
    public void ClassDefaultCompletion(string first, string second, string type, string expected)
    {
        var model = SemanticModel.Analyze($"---@class {first}\n\n---@class {second}\n\n---@type {type}\nlocal value");
        Assert.Equal(expected, model.FindSymbol("value").Type.DisplayName);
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
