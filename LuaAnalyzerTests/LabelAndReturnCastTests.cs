using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public sealed class LabelAndReturnCastTests
{
    readonly LanguageService service=new(new Workspace());
    [Theory]
    [InlineData("while true do goto cont ::cont:: end")]
    [InlineData("::cont:: do goto cont end")]
    [InlineData("local cont=1; print(cont); goto cont; ::cont::")]
    [InlineData("local function f() goto cont ::cont:: end; goto cont ::cont::")]
    [InlineData("do goto cont ::cont:: end; do goto cont ::cont:: end")]
    [InlineData("-- cont\nprint('cont'); goto cont ::cont::")]
    public void JumpAndLabel(string text)
    {
        var jump=text.LastIndexOf("goto cont",StringComparison.Ordinal)+5;
        var label=text.LastIndexOf("::cont::",StringComparison.Ordinal)+2;
        int[] expected=[Math.Min(jump,label),Math.Max(jump,label)];
        foreach(var pos in expected)
        {
            var target=service.GotoDefinitionInText(text,pos+1);
            Assert.Equal(label,target.Range.Start);
            Assert.Equal(4,target.Range.Length);
            var refs=service.FindReferencesInText(text,pos+1);
            Assert.Equal(expected,refs.Select(r=>r.Range.Start).Order().ToArray());
            var edits=Assert.Single(service.RenameInText(text,pos+1,"again").Changes).Value;
            Assert.Equal(expected,edits.Select(e=>e.Range.Start).Order().ToArray());
            Assert.All(edits,e=>Assert.Equal("again",e.NewText));
        }
    }

    [Theory]
    [InlineData("goto out; do ::out:: end")]
    [InlineData("local out=1; goto out")]
    [InlineData("::out:: local function f() goto out end")]
    public void UnresolvedJump(string text)
    {
        var at=text.IndexOf("goto out",StringComparison.Ordinal)+5;
        Assert.Null(service.GotoDefinitionInText(text,at));
        Assert.Empty(service.FindReferencesInText(text,at));
        Assert.Null(service.RenameInText(text,at,"other"));
    }

    [Theory]
    [InlineData("goto a ::a:: ::b::")]
    [InlineData("do goto a ::b:: end ::a::")]
    [InlineData("::b:: do goto b ::a:: end")]
    public void RenameCannotCapture(string text) => Assert.Null(service.RenameInText(text,text.IndexOf("::a::",StringComparison.Ordinal)+2,"b"));

    [Theory]
    [InlineData("check(1,x)","string")]
    [InlineData("not check(1,x)","integer")]
    [InlineData("check(1,x)==false","integer")]
    [InlineData("false~=check(1,x)","string")]
    public void SecondArgument(string condition,string expected)
    {
        var model=SemanticModel.Analyze("---@return boolean\n---@return_cast v string else integer\nlocal function check(id,v) end\n---@type string|integer\nlocal x\nif not ("+condition+") then return end\nlocal got=x");
        Assert.Equal(expected,model.FindSymbol("got").Type.DisplayName);
    }
}
