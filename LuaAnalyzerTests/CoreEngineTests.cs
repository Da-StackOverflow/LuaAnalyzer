using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
namespace LuaAnalyzer.Tests;

public sealed class CoreEngineTests
{
    static readonly string Calls=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"InferCallUpstream.rs"));
    static readonly JsonArray Cases=JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"CoreDisplay.json"))).AsArray();
    public static IEnumerable<object[]> DisplayCases()=>Cases.SelectMany(row=>row["expected"].AsArray().Select(pair=>new object[]{(string)row["id"],(string)pair[0],(string)pair[1]}));
    static LuaType Query(string source,string name)
    {
        var ws=new Workspace(["/engine"],analyzerConfig:ProjectConfig.Parse("{}").WithStandardLibrary(false));
        ws.AddFile("/engine/definitions.lua",source);
        var file=ws.AddFile("/engine/query.lua","local t = "+name);
        ws.Analyze();return file.Model.FindSymbol("t").Type;
    }
    [Theory, MemberData(nameof(DisplayCases))]
    public void Display(string id,string name,string expected)
    {
        var row=Cases.Single(c=>(string)c["id"]==id);
        Assert.Equal(expected,Query((string)row["source"],name).HumanizeType());
    }
    [Theory]
    [InlineData("higher_order_call_with_unresolved_remaining_arg_should_not_hard_fail","ok","boolean")]
    [InlineData("higher_order_call_with_unresolved_remaining_arg_should_not_hard_fail","payload","string")]
    [InlineData("union_call_ignores_unresolved_alias_member","result","integer")]
    [InlineData("union_call_breaks_recursive_alias_cycle","result","integer")]
    public void Call(string test,string variable,string expected)
    {
        var match=Regex.Match(Calls,"(?s)fn test_"+test+"\\(\\).*?r#\"(.*?)\"#");
        Assert.True(match.Success);Assert.Equal(expected,Query(match.Groups[1].Value,variable).DisplayName);
    }
    [Fact] public void NonCallableNotSticky()
    {
        var model=SemanticModel.Analyze("local i = 1\n i()\n");
        var expr=model.SyntaxTree.Root.Descendants().Single(n=>n.SyntaxKind==LuaSyntaxKind.CallExpr);
        Assert.Equal(LuaType.Unknown,model.InferValue(expr));Assert.Equal(LuaType.Unknown,model.InferValue(expr));
    }
    [Fact]
    public void NestedBlocks()
    {
        var source=string.Concat(Enumerable.Repeat("if true then ",100))+"local x=1"+string.Concat(Enumerable.Repeat(" end",100));
        var model=SemanticModel.Analyze(source);
        Assert.Empty(model.SyntaxTree.Errors);
    }
    [Theory]
    [InlineData(".x",1500)]
    [InlineData("()",2000)]
    [InlineData("()paren",150)]
    [InlineData(" + 1",1500)]
    [InlineData(" and 1",1500)]
    public void Deep(string suffix,int count)
    {
        var ws=new Workspace(["/deep"]);
        ws.AddFile("/deep/d.lua","---@type { x: integer }\nlocal t\n---@type fun(): any\nlocal f");
        var expr=suffix=="()paren"?new string('(',count)+"1"+new string(')',count):
            (suffix==".x"?"t":suffix=="()"?"f":"1")+string.Concat(Enumerable.Repeat(suffix,count));
        var query=ws.AddFile("/deep/q.lua","local result="+expr);ws.Analyze();
        var type=query.Model.FindSymbol("result").Type;
        if(expr[0] is '(' or '1') Assert.Equal(LuaType.Integer,type); else Assert.NotNull(type);
    }
    [Theory]
    [InlineData("_")]
    [InlineData("no-require")]
    public void VisibleCandidate(string flag)
    {
        var ws=new Workspace(["/first","/second"]);
        var hidden=ws.AddFile("/first/m.lua","---@meta "+flag+"\n---@public\nreturn {}");
        var visible=ws.AddFile("/second/m.lua","return {}");ws.Analyze();
        Assert.Same(visible,ws.FindModule("m"));ws.RemoveFile(visible.Path);ws.AnalyzeFile(visible.Path);
        Assert.Same(hidden,ws.FindModule("m"));
    }
    [Theory]
    [InlineData("internal","public",false)]
    [InlineData("public","internal",true)]
    [InlineData("internal",null,true)]
    public void ExplicitVisibility(string first,string last,bool hidden)
    {
        var ws=new Workspace(["/main"],analyzerConfig:new AnalyzerConfig(),libraryRoots:["/lib"]);
        var source="if flag then\n---@"+first+"\nreturn {} end\n"+(last==null?"":"---@"+last+"\n")+"return {}";
        ws.AddFile("/lib/m.lua",source);var user=ws.AddFile("/main/q.lua","local m=require('m')");ws.Analyze();
        Assert.Equal(hidden,user.Model.Diagnostics.Any(d=>d.Code=="require-module-not-visible"));
    }
    [Theory]
    [InlineData("file:///C:/Users/username/Documents/test.lua")]
    [InlineData("file:///C:/dir/a%20b.lua")]
    [InlineData("file:///C:/dir/%E4%B8%AD.lua")]
    public void FileLifecycle(string text)
    {
        var ws=new Workspace();var uri=new Uri(text);var id=ws.GetOrCreateFileId(uri.LocalPath);
        Assert.Equal(0,id);Assert.Equal(1,ws.GetOrCreateFileId(uri.LocalPath+"2"));Assert.Null(ws.FileById(id));
        Assert.Equal(id,ws.SetFileContent(uri,"return 1"));var old=ws.FileById(id);
        Assert.Equal("return 1",old.Text);Assert.Equal(id,ws.SetFileContent(uri,"return 2"));Assert.NotSame(old,ws.FileById(id));
        ws.SetFileContent(uri,null);Assert.Null(ws.FileById(id));Assert.Equal(id,ws.FindFileId(uri.LocalPath));
        Assert.True(ws.RemoveFile(uri.LocalPath));Assert.Null(ws.GetFilePath(id));Assert.True(ws.SetFileContent(uri,"return 3")>id);
    }
    [Theory]
    [InlineData("abc",3)]
    [InlineData("中文",2)]
    [InlineData("\U00020000a",3)]
    public void Utf16(string token,int width)
    {
        var file=new Workspace().AddFile("/x.lua","--\r\n"+token+"\n");var lines=file.Lines;
        Assert.Equal((1,width),lines.GetLineCol(4+width,file.Text).Value);
        Assert.Equal(4+width,lines.GetOffset(1,100,file.Text));Assert.Null(lines.GetCol(file.Text.Length+1,file.Text));
    }
}
