using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class ExpressionWidthTests
{
    const string Chain="builder:set_name(name):set_age(age):build()\n";
    [Theory]
    [InlineData(32,Chain,"builder\n    :set_name(name):set_age(age)\n    :build()\n")]
    [InlineData(24,Chain,"builder\n    :set_name(name)\n    :set_age(age)\n    :build()\n")]
    [InlineData(60,Chain,Chain)]
    [InlineData(0,Chain,Chain)]
    [InlineData(21,"x = alpha + beta * gamma\n","x = alpha\n    + beta * gamma\n")]
    [InlineData(22,"x = alpha .. beta + gamma\n","x = alpha\n    .. beta + gamma\n")]
    [InlineData(22,"x = alpha == beta + gamma\n","x = alpha\n    == beta + gamma\n")]
    [InlineData(22,"x = alpha + (beta * gamma)\n","x = alpha\n    + (beta * gamma)\n")]
    [InlineData(20,"x = (alpha + betaaaaa)\n","x = (alpha\n        + betaaaaa)\n")]
    [InlineData(27,"if alpha or beta and gamma then\nend\n","if alpha\n    or beta and gamma then\nend\n",true)]
    [InlineData(29,"while alpha or beta and gamma do\nend\n","while alpha\n    or beta and gamma do\nend\n",true)]
    [InlineData(29,"if a then\nelseif alpha or beta and gamma then\nend\n","if a then\nelseif alpha\n    or beta and gamma then\nend\n",true)]
    [InlineData(24,"-- fmt: off\n"+Chain+"-- fmt: on\n","-- fmt: off\n"+Chain+"-- fmt: on\n")]
    [InlineData(24,"x = 'builder:a():b():c()'\n","x = 'builder:a():b():c()'\n")]
    [InlineData(24,"builder:set_name(name):set_age(age):build()\r\n","builder\r\n    :set_name(name)\r\n    :set_age(age)\r\n    :build()\r\n")]
    public void Wrap(int width,string input,string expected,bool logical=false)
    {
        var layout=new LuaFormatter.Layout(PreferBinaryChainOperandPerLine:logical);
        var result=LuaFormatter.Format(input,maxLineWidth:width,layout:layout);
        Assert.Equal(expected,result);
        Assert.Empty(LuaFormatter.Edits(result,maxLineWidth:width,layout:layout));
        Assert.Equal(LuaParser.Parse(input).Root.DescendantsAndSelf().Select(n=>n.SyntaxKind),LuaParser.Parse(result).Root.DescendantsAndSelf().Select(n=>n.SyntaxKind));
    }
    [Theory]
    [InlineData(24)] [InlineData(32)]
    public void Cli(int width)
    {
        using var output=new StringWriter(); using var error=new StringWriter();
        Assert.Equal(0,FormatterCommand.Run(["--format","--stdin","--verify","--max-line-width",width.ToString()],new StringReader(Chain),output,error));
        Assert.Equal(LuaFormatter.Format(Chain,maxLineWidth:width),output.ToString());
    }
}
