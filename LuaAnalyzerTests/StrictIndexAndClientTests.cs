using LuaAnalyzer.Analysis;
using System.Text.Json.Nodes;
namespace LuaAnalyzer.Tests;

public class StrictIndexTests
{
    [Theory]
    [InlineData("{}",true)]
    [InlineData("{\"strict.arrayIndex\":false}",false)]
    [InlineData("{\"strict\":{\"arrayIndex\":true}}",true)]
    [InlineData("{\"strict\":{\"arrayIndex\":false}}",false)]
    public void ProjectDefaults(string json,bool strict)
    {
        var cfg=ProjectConfig.Parse(json);
        Assert.Equal(strict,cfg.StrictArrayIndex);
        var model=SemanticModel.Analyze("---@type string[]\nlocal list\nlocal result=list[42]",analyzerConfig:cfg);
        Assert.Equal(strict?"string?":"string",model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("1,#list","i","string")]
    [InlineData("1,#list,2","i","string")]
    [InlineData("#list,1,-1","i","string")]
    [InlineData("1,#other","i","string?")]
    [InlineData("1,10","i","string?")]
    [InlineData("1,10","#list","string")]
    [InlineData("1,10","#other","string?")]
    [InlineData("1,#list,0","i","string?")]
    public void LoopBounds(string limits,string index,string expected)
    {
        var source="---@type string[]\nlocal list\n---@type string[]\nlocal other\nfor i="+limits+" do\nlocal result=list["+index+"]\nend";
        var model=SemanticModel.Analyze(source,analyzerConfig:ProjectConfig.Parse("{}"));
        Assert.Equal(expected,model.RootScope.InnermostAt(source.IndexOf("result",StringComparison.Ordinal)).Lookup("result").Type.DisplayName);
    }

    [Fact]
    public void ForwardGenericCallbackPack()
    {
        var model=SemanticModel.Analyze("""
            ---@generic T, R
            ---@param f fun(...: T...): R...
            ---@param ... T...
            ---@return boolean, R...
            local function wrap(f, ...) return true, f(...) end
            ---@return integer
            local function produce() return 1 end
            local ok,status,payload=wrap(wrap,produce)
            """);
        Assert.Equal("boolean",model.FindSymbol("ok").Type.DisplayName);
        Assert.Equal("boolean",model.FindSymbol("status").Type.DisplayName);
        Assert.Equal("integer",model.FindSymbol("payload").Type.DisplayName);
    }
}

public partial class RequestPumpTests
{
    [Theory]
    [InlineData("#")]
    [InlineData("")]
    public async Task NestedFoldRegions(string prefix)
    {
        var text=$"--{prefix}region outer\nlocal x=1\n--{prefix}region inner\nx=2\n--{prefix}endregion\nx=3\n--{prefix}endregion";
        var replies=await Send(Init(),OpenMain(text),Message("textDocument/foldingRange",2,new {textDocument=new {uri=MainUri}}));
        var regions=replies[^1]["result"].AsArray().Where(n=>(string)n["kind"]=="region").ToArray();
        Assert.Equal(2,regions.Length);
        Assert.Contains(regions,n=>(int)n["startLine"]==0 && (int)n["endLine"]==6);
        Assert.Contains(regions,n=>(int)n["startLine"]==2 && (int)n["endLine"]==4);
    }

    [Theory]
    [InlineData("Visual Studio Code",true)]
    [InlineData("VSCodium",true)]
    [InlineData("Cursor",true)]
    [InlineData("Neovim",false)]
    [InlineData("Rider",false)]
    [InlineData("Other",false)]
    public async Task ClientReferenceCommand(string name,bool vscode)
    {
        var init=Init();init.Params["clientInfo"]=new JsonObject { ["name"]=name };
        var replies=await Send(init,OpenMain("local function f() end\nf()"),Message("textDocument/codeLens",2,new {textDocument=new {uri=MainUri}}));
        var lens=Assert.Single(replies[^1]["result"].AsArray());
        Assert.Equal(vscode?"emmy.showReferences":"editor.action.showReferences",(string)lens["command"]["command"]);
    }

    [Theory]
    [InlineData("IntelliJ IDEA",true)]
    [InlineData("JetBrains Rider",true)]
    [InlineData("Neovim",false)]
    public async Task ClientFoldColumns(string name,bool columns)
    {
        var init=Init();init.Params["clientInfo"]=new JsonObject { ["name"]=name };
        var replies=await Send(init,OpenMain("local t={\n  a=1\n}"),Message("textDocument/foldingRange",2,new {textDocument=new {uri=MainUri}}));
        var fold=Assert.Single(replies[^1]["result"].AsArray());
        Assert.Equal(columns,fold["startCharacter"]!=null);
        Assert.Equal(columns,fold["endCharacter"]!=null);
        if(columns) { Assert.Equal(9,(int)fold["startCharacter"]);Assert.Equal(1,(int)fold["endCharacter"]); }
    }
}
