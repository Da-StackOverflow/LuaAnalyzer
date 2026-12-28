using LuaAnalyzer.Analysis;
using System.Text.RegularExpressions;
namespace LuaAnalyzer.Tests;
public class HtmlDocumentationTests
{
    [Fact] public void LinksAndEscaping()
    {
        var a=SemanticModel.Analyze("---@class Box<T>\n---@field private secret string\n---@field item T\nlocal Box={}");
        var b=SemanticModel.Analyze("---@class Child: Box<string>\n---@field count integer\nlocal C={}");
        var html=HtmlDocumentation.Render([("z",b),("<script>bad()</script>",a)]);
        Assert.Contains("&lt;script&gt;bad()&lt;/script&gt;",html);
        Assert.DoesNotContain("<script>bad()",html);
        Assert.Contains("Box&lt;T&gt;",html);
        Assert.DoesNotContain("secret",html);
        Assert.Contains("<code><a href=\"#m0-s0\">Box</a>",html);
        var ids=Regex.Matches(html," id=\"([^\"]+)\"").Select(m=>m.Groups[1].Value).ToArray();
        Assert.Equal(ids.Length,ids.Distinct().Count());
        foreach(Match match in Regex.Matches(html,"href=\"#(m[0-9s-]+)\"")) Assert.Contains(match.Groups[1].Value,ids);
    }
    [Theory]
    [InlineData("return {run=hidden}","run")]
    [InlineData("local M={} M.run=hidden return M","run")]
    [InlineData("return hidden","default")]
    public void Exports(string tail,string label)
    {
        var model=SemanticModel.Analyze("local function helper() end\n---@param n integer\n---@return string\nlocal function hidden(n) return 'a' end\n"+tail);
        var html=HtmlDocumentation.Render([("test",model)]);
        var markdown=ApiDocumentation.Markdown([("test",model)]);
        Assert.Contains("### Function `"+label+"`",markdown);
        Assert.DoesNotContain("`helper`",markdown);
        Assert.DoesNotContain("`hidden`",markdown);
        Assert.Contains("<h3>"+label+"</h3>",html);
        Assert.Contains("n: integer",html);
        Assert.DoesNotContain("<h3>helper</h3>",html);
        Assert.DoesNotContain("<h3>hidden</h3>",html);
    }
    [Fact] public void CorrelatedReturns()
    {
        var model=SemanticModel.Analyze("---@return_overload integer\n---@return_overload nil, string\nlocal function read() end\nreturn {read=read}");
        foreach(var doc in new[]{ApiDocumentation.Markdown([("io",model)]),HtmlDocumentation.Render([("io",model)])})
        {
            Assert.Contains("Return variant",doc);
            Assert.Contains("(integer)",doc);
            Assert.Contains("(nil, string)",doc);
        }
    }
    [Fact] public void Stable()
    {
        var a=SemanticModel.Analyze("---@alias Kind string|integer\nlocal a=1");
        var b=SemanticModel.Analyze("---@enum Color\nlocal Color={Red=1}");
        var html=HtmlDocumentation.Render([("b",b),("a",a)]);
        Assert.Equal(html,HtmlDocumentation.Render([("a",a),("b",b)]));
        Assert.Contains("<h3>Kind</h3>",html); Assert.Contains("<h3>Color</h3>",html);
    }
}
