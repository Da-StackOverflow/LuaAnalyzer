using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Parser.LuaSyntaxKind;
using System.Text.Json;
namespace LuaAnalyzer.Tests;
public class FrontendInventoryTests
{
    [Fact] public void Inventory()
    {
        var map=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"FrontendCoverage.json")));
        Assert.Equal(731,map.Count);Assert.DoesNotContain("review",map.Values);Assert.Single(map.Values,v=>v=="commented-out");Assert.Equal(42,map.Values.Count(v=>v=="TokenValues"));
        Assert.Equal(488,map.Keys.Count(k=>k.StartsWith("formatter/")));Assert.Equal(51,map.Keys.Count(k=>k.StartsWith("parser_desc/")));
    }
    [Fact] public void Resources()
    {
        var asm=typeof(StdLib).Assembly;var names=asm.GetManifestResourceNames().ToDictionary(n=>n.Replace('\\','/'));
        var paths=names.Keys.Where(n=>n.StartsWith("Upstream/std/") && n.EndsWith(".lua")).ToArray();Assert.Equal(20,paths.Length);
        foreach(var path in paths)
        {
            var module=path[13..^4];
            foreach(var item in new[]{path,"Upstream/std_i18n/"+module+"/meta.yaml","Upstream/std_i18n/"+module+"/zh_CN.yaml"})
            {
                using var stream=asm.GetManifestResourceStream(names[item]);Assert.NotNull(stream);Assert.True(stream.Length>0);
            }
        }
    }
    [Fact] public void Versions()
    {
        foreach(var version in Enum.GetValues<LuaLanguageLevel>())
        {
            bool jit=version is LuaLanguageLevel.LuaJit or LuaLanguageLevel.LuaJit2 or LuaLanguageLevel.LuaJit3;
            Assert.Equal(jit,StdLib.IsLibrary("bit",version));Assert.Equal(jit,StdLib.IsLibrary("jit",version));Assert.Equal(version==LuaLanguageLevel.Lua52,StdLib.IsLibrary("bit32",version));
            Assert.Equal(version>=LuaLanguageLevel.Lua53,StdLib.IsLibrary("utf8",version));Assert.Equal(version==LuaLanguageLevel.Lua55,StdLib.FindMember("table","create",version)!=null);
            Assert.Equal(version>=LuaLanguageLevel.Lua54,StdLib.FindGlobal("warn",version)!=null);
            foreach(var lib in StdLib.Libraries.Keys)foreach(var field in StdLib.MembersOf(lib,version))Assert.NotNull(StdLib.FindMember(lib,field.Name,version));
        }
    }
    [Theory][InlineData("--hello","--  ","--  hello")][InlineData("---@param x string","---  ","---  @param x string")][InlineData("--[[@as integer]]","--  ","--[[@as integer]]")]
    public void Render(string text,string prefix,string expected)=>Assert.Equal(expected,LuaFormatter.RenderComment(text,prefix));
    [Fact] public void Layout()
    {
        var block=Assert.Single(LuaParser.Parse("-- hello\nlocal x = 1\n").Root.ChildNodes());Assert.Equal(Block,block.SyntaxKind);Assert.Equal(new[]{Comment,LocalStat},block.ChildNodes().Select(n=>n.SyntaxKind));
        const string source="local a, -- lhs\n    b = {\n        1,\n        2,\n    }, c\nreturn -- head\n    foo, bar\nreturn\n    -- standalone\n    baz\n";
        var statements=LuaParser.Parse(source).Root.Descendants().Where(n=>n.SyntaxKind is LocalStat or ReturnStat).ToArray();Assert.Equal(new[]{true,true,false},statements.Select(n=>LuaFormatter.HasInlineComment(source,n)));
        const string branches="if ok then -- note\n    print(1)\nelseif retry then -- retry note\n    print(2)\nelse -- fallback note\n    print(3)\nend\n";
        var nodes=LuaParser.Parse(branches).Root.Descendants().ToArray();Assert.Equal(3,nodes.Count(n=>n.SyntaxKind==Comment));Assert.DoesNotContain(nodes,n=>n.SyntaxKind==WhileStat);
        foreach(var kind in new[]{IfStat,ElseIfClauseStat,ElseClauseStat})Assert.Single(nodes,n=>n.SyntaxKind==kind);
    }
    [Theory][InlineData(ParamList,false)][InlineData(CallArgList,true)][InlineData(TableObjectExpr,true)]
    public void LayoutSequence(LuaSyntaxKind kind,bool preserve)
    {
        const string text="local function foo(\n    a,\n    b\n)\n    return call(\n        foo,\n        bar\n    ), {\n        x = 1,\n        y = 2,\n    }\nend\n";
        var node=LuaParser.Parse(text).Root.Descendants().First(n=>n.SyntaxKind==kind);var info=LuaFormatter.SequenceLayout(text,node,new());Assert.False(info.PreserveMultiline);Assert.True(info.PrefixWidth>0);
        Assert.Equal(preserve,LuaFormatter.SequenceLayout(text,node,new(){PreferCallArgsLayoutFromSource=true,PreferTableLayoutFromSource=true}).PreserveMultiline);
    }
}
