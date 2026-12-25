using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class MemberCompletionTests
{
    const string Def="local o={}\n---@param n integer\n---@return string\nfunction o:read(n) return '' end\n";
    [Theory]
    [InlineData("o:",false)]
    [InlineData("o.",true)]
    [InlineData("o:re",false)]
    public void Local(string suffix,bool showSelf)
    {
        var src=Def+suffix;
        var item=Assert.Single(new LanguageService(new Workspace()).CompleteInText(src,src.Length),i=>i.Label=="read");
        Assert.Equal(showSelf,item.Detail.Contains("self"));
        Assert.Contains("integer",item.Detail);
        Assert.Contains("string",item.Detail);
    }
    [Fact]
    public void Shadow()
    {
        var src=Def+"local o={}\no:";
        Assert.DoesNotContain(new LanguageService(new Workspace()).CompleteInText(src,src.Length),i=>i.Label=="read");
    }
    [Fact]
    public void Inherited()
    {
        var src="---@class Base<T>\n---@field data T\n---@class Child: Base<string>\n---@type Child\nlocal c\nc.";
        Assert.Equal("string",Assert.Single(new LanguageService(new Workspace()).CompleteInText(src,src.Length),i=>i.Label=="data").Detail);
    }
    [Theory]
    [InlineData(":",false)]
    [InlineData(".",true)]
    public void Import(string op,bool data)
    {
        var ws=new Workspace();
        ws.AddFile("/p/m.lua",Def+"o.data=1\nreturn o");
        ws.Analyze();
        var src="local m=require('m')\nm"+op;
        var items=new LanguageService(ws).CompleteInText(src,src.Length,"/p/main.lua");
        Assert.Contains(items,i=>i.Label=="read" && i.Kind==CompletionItemKind.Function);
        Assert.Equal(data,items.Any(i=>i.Label=="data"));
    }
}
