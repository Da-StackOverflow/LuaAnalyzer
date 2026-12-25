using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class IterationFlowTests
{
    [Theory]
    [InlineData("v.level=10", "a[1].level", "integer")]
    [InlineData("v.level=10", "a[2].level", "integer")]
    [InlineData("v.name=42", "a[1].name", "integer")]
    [InlineData("v.name=nil", "rawget(a[2],'name')", "nil")]
    [InlineData("v.active=true", "a[2].active", "true")]
    [InlineData("v.level=10 break", "a[1].level", "integer")]
    [InlineData("v.level=10 break", "rawget(a[2],'level')", "nil")]
    [InlineData("if flag then break end v.level=10", "a[1].level", "nil | integer")]
    [InlineData("if flag then v.level=10 end", "a[2].level", "nil | integer")]
    [InlineData("local p=v p.level=10", "a[2].level", "integer")]
    [InlineData("rawset(v,'level',10)", "a[1].level", "integer")]
    [InlineData("v.level=k", "a[2].level", "integer")]
    public void Sequence(string body, string expr, string expected)
    {
        var src = "local a={{name='Tom'},{name='Jerry'}}\nfor k,v in ipairs(a) do " + body + " end\nlocal result=" + expr;
        Assert.Equal(expected, SemanticModel.Analyze(src).FindSymbol("result").Type.DisplayName);
    }

    [Fact]
    public void AfterLoopCompletion()
    {
        const string src = "local a={{},{}} for _,v in ipairs(a) do v.level=10 end\na[2].";
        var items = new LanguageService(new Workspace()).CompleteInText(src, src.Length);
        Assert.Equal("integer", Assert.Single(items, i => i.Label == "level").Detail);
    }

    [Fact]
    public void SharedWriteHasOneEditAndTwoReaders()
    {
        const string src = "local a={{},{}} for _,v in ipairs(a) do v.level=10 end\nprint(a[1].level,a[2].level)";
        var service = new LanguageService(new Workspace());
        foreach (var offset in new[] {src.IndexOf("level", src.IndexOf("print")), src.LastIndexOf("level")})
        {
            Assert.Equal(src.IndexOf("level"), service.GotoDefinitionInText(src, offset).Range.Start);
            var changes = Assert.Single(service.RenameInText(src, offset, "rank").Changes).Value;
            Assert.Equal(3, changes.Count);
            Assert.Equal(3, changes.Select(c => c.Range.Start).Distinct().Count());
        }
    }

    [Fact]
    public void AfterLoopHover()
    {
        const string src = "local a={{},{}} for _,v in ipairs(a) do v.level=10 end\nprint(a[1].level)";
        var hover = new LanguageService(new Workspace()).HoverInText(src, src.LastIndexOf("level"));
        Assert.NotNull(hover);
        Assert.Equal("integer", hover.Type.DisplayName);
    }

    [Theory]
    [InlineData("local a={{},{}} for _,v in ipairs(a) do v.x=42 end", "a[2].x")]
    [InlineData("local a={left={},right={}} for _,v in pairs(a) do v.x=42 end", "a.left.x")]
    [InlineData("local a={{{}},{{}}} for _,row in ipairs(a) do for _,v in ipairs(row) do v.x=42 end end", "a[2][1].x")]
    [InlineData("local a={{},{}} local b=a[1] for _,v in ipairs(a) do v.x=42 end", "b.x")]
    public void Aliases(string src, string expr)
    {
        Assert.Equal("integer", SemanticModel.Analyze(src + "\nlocal result=" + expr).FindSymbol("result").Type.DisplayName);
    }
}
