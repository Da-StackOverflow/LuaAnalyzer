using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class TableAliasTests
{
    [Theory]
    [InlineData("if flag then a.x=1 else a.x='s' end","integer,string")]
    [InlineData("if flag then a.x=1 end","integer,nil")]
    [InlineData("a.x=1 if flag then a.x=nil end","integer,nil")]
    [InlineData("if flag then b.x=1 else a.x='s' end","integer,string")]
    [InlineData("while flag do a.x=1 end","integer,nil")]
    public void Merge(string branch,string expected)
    {
        var src="local a={}\nlocal b=a\n"+branch+"\nlocal y=a.x";
        var union=Assert.IsType<UnionType>(SemanticModel.Analyze(src).FindSymbol("y").Type);
        Assert.Equal(expected.Split(',').Order(),union.Types.Select(t=>t.DisplayName).Order());
    }

    [Theory]
    [InlineData("b.x=1","integer")]
    [InlineData("rawset(a,'x','s')","string")]
    [InlineData("a.x=1 b.x='abc'","string")]
    public void Complete(string writes,string expected)
    {
        var src="local a={}\nlocal b=a\n"+writes+"\na.";
        var items=new LanguageService(new Workspace()).CompleteInText(src,src.Length);
        Assert.Equal(expected,Assert.Single(items,i=>i.Label=="x").Detail);
    }

    [Theory]
    [InlineData("b.x=1","a.x","integer")]
    [InlineData("a.x='s'","b.x","string")]
    [InlineData("local c=b\nc.x=1","a.x","integer")]
    [InlineData("rawset(b,'x',1)","a.x","integer")]
    [InlineData("a.x=1\nb.x=nil","rawget(a,'x')","nil")]
    [InlineData("a.x=1\nb={}\nb.x='s'","a.x","integer")]
    [InlineData("a.x=1\nb={}\nb.x='s'","b.x","string")]
    [InlineData("a.x=1\nb.x='s'","a.x","string")]
    [InlineData("a.x,b.y=1,'s'","a.y","string")]
    [InlineData("b['x']=1","a.x","integer")]
    [InlineData("b.x=1","a.id","string")]
    [InlineData("local c={}\nc.x=1","a.x","unknown")]
    public void Shared(string statements,string access,string expected)
    {
        var model=SemanticModel.Analyze("local a={id='a'}\nlocal b=a\n"+statements+"\nlocal result="+access);
        Assert.Equal(expected,model.FindSymbol("result").Type.DisplayName);
    }
}
