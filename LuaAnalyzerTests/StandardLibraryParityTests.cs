using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;

public class StandardLibraryParityTests
{
    private static SemanticModel Analyze(string source,LuaLanguageLevel version=LuaLanguageLevel.Lua54) =>
        SemanticModel.Analyze(source,analyzerConfig:new AnalyzerConfig { RuntimeVersion=version });

    [Theory]
    [InlineData("tonumber('ff',16)","integer?")]
    [InlineData("tonumber('1')","number?")]
    [InlineData("tostring(false)","string")]
    [InlineData("rawequal({}, {})","boolean")]
    [InlineData("collectgarbage('param','pause',120)","integer")]
    [InlineData("string.dump(function() end,true)","string")]
    [InlineData("string.rep('ab',2,',')","string")]
    [InlineData("string.byte('abc',1,2)","integer")]
    [InlineData("math.log(8,2)","number")]
    [InlineData("math.max(1,2,3)","integer")]
    [InlineData("math.min(1,2.5)","number")]
    [InlineData("debug.traceback(42)","integer")]
    [InlineData("debug.traceback({v=1}).v","integer")]
    [InlineData("utf8.offset('abc')","integer")]
    [InlineData("require('math').sqrt(4)","number")]
    [InlineData("require('string').dump(function() end)","string")]
    public void Calls(string expression,string expected)
    {
        var m=Analyze("local r="+expression);
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "missing-parameter" or "redundant-parameter" or "param-type-mismatch" or "undefined-global");
    }

    [Theory]
    [InlineData("local convert=tonumber local r=convert('10',2)","integer?")]
    [InlineData("local m=math local r=m.log(10,10)","number")]
    [InlineData("local s=string local r=s.rep('a',2,'-')","string")]
    [InlineData("local t=table local r=t.concat({'a','b'})","string")]
    [InlineData("local read=rawget local r=read({id=12},'id')","integer")]
    [InlineData("local read=rawget local r=read({id=12},'other')","nil")]
    [InlineData("local m=require('math') local r=m.max(1,2)","integer")]
    [InlineData("local loadlib=require local r=loadlib('string').upper('abc')","string")]
    [InlineData("local tonumber=function(v) return 'custom' end local r=tonumber(1)","string")]
    [InlineData("local step=ipairs({1,2}) local i,r=step({},0)","integer")]
    [InlineData("local k,r=next({x=1})","integer?")]
    [InlineData("local r=next({x=1})","string?")]
    [InlineData("local r=next({'a','b'})","integer?")]
    [InlineData("local advance=next local k,r=advance({'a','b'})","string?")]
    [InlineData("local k,r=next(({x='abc'}))","string?")]
    [InlineData("local read=rawget local r=read({},'missing')","nil")]
    [InlineData("local read=rawget local r=read(({x='ok'}),'x')","string")]
    [InlineData("local step=pairs({x=1}) local k,r=step({},nil)","integer")]
    [InlineData("local r=debug.traceback(({x='ok'})).x","string")]
    [InlineData("local t=coroutine.create(function() end) local r=debug.traceback(t,{x=3}).x","integer")]
    [InlineData("local f=io.tmpfile() local ok,why,r=f:close()","integer")]
    public void AliasAndRows(string code,string expected) => Assert.Equal(expected,Analyze(code,LuaLanguageLevel.Lua52).FindSymbol("r").Type.DisplayName);

    [Theory]
    [InlineData("math.max()","missing-parameter")]
    [InlineData("math.min()","missing-parameter")]
    [InlineData("string.dump(1)","param-type-mismatch")]
    [InlineData("string.rep('x',1,false)","param-type-mismatch")]
    [InlineData("tonumber('1',false)","param-type-mismatch")]
    [InlineData("tonumber('10',2)","discard-returns")]
    [InlineData("table.getn({})","deprecated")]
    [InlineData("table.foreach({},function() end)","deprecated")]
    [InlineData("table.foreachi({},function() end)","deprecated")]
    [InlineData("debug.setcstacklimit(10)","deprecated")]
    public void Diagnostics(string call,string code) => Assert.Contains(Analyze(call,LuaLanguageLevel.Lua51).Diagnostics,d=>d.Code==code);

    [Theory]
    [InlineData(LuaLanguageLevel.Lua51,true)]
    [InlineData(LuaLanguageLevel.LuaJit,true)]
    [InlineData(LuaLanguageLevel.LuaJit2,true)]
    [InlineData(LuaLanguageLevel.LuaJit3,true)]
    [InlineData(LuaLanguageLevel.Lua52,false)]
    [InlineData(LuaLanguageLevel.Lua53,false)]
    [InlineData(LuaLanguageLevel.Lua54,false)]
    [InlineData(LuaLanguageLevel.Lua55,false)]
    public void Legacy(LuaLanguageLevel version,bool enabled)
    {
        foreach(var name in new[]{"foreach","foreachi"})
        {
            Assert.Equal(enabled,StdLib.FindMember("table",name,version) is FunctionType);
            Assert.Equal(enabled,StdLib.MembersOf("table",version).Any(f=>f.Name==name));
        }
        Assert.Equal(version>=LuaLanguageLevel.Lua53,StdLib.FindGlobal("_ENV",version)!=null);
        foreach(var name in new[]{"assert","collectgarbage","dofile","error","getmetatable","ipairs","next","pairs","print","rawequal","rawget","rawset","require","setmetatable","tonumber","tostring","type"})
            Assert.IsType<FunctionType>(StdLib.FindGlobal(name,version));
    }

    [Theory]
    [InlineData("math",LuaLanguageLevel.Lua51,true)]
    [InlineData("utf8",LuaLanguageLevel.Lua52,false)]
    [InlineData("utf8",LuaLanguageLevel.Lua54,true)]
    [InlineData("bit32",LuaLanguageLevel.Lua52,true)]
    [InlineData("bit32",LuaLanguageLevel.Lua54,false)]
    [InlineData("ffi",LuaLanguageLevel.Lua54,false)]
    [InlineData("jit.opt",LuaLanguageLevel.LuaJit,true)]
    public void ModuleAvailability(string module,LuaLanguageLevel version,bool available)
    {
        var w=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig {RuntimeVersion=version});
        var use=w.AddFile("/proj/use.lua",$"local m=require('{module}')");
        w.Analyze();
        Assert.Equal(!available,use.Model.Diagnostics.Any(d=>d.Code=="unresolved-require"));
    }

    [Fact]
    public void LocalModuleOverridesAndRestoresStandardModule()
    {
        var w=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        var use=w.AddFile("/proj/use.lua","local m=require('math') local r=m.pi");
        w.Analyze();
        Assert.Equal("number",use.Model.FindSymbol("r").Type.DisplayName);
        var local=w.AddFile("/proj/math.lua","return {pi='local'}");
        w.AnalyzeFile(local.Path);
        Assert.Equal("string",use.Model.FindSymbol("r").Type.DisplayName);
        w.RemoveFile(local.Path); w.AnalyzeFiles([]);
        Assert.Equal("number",use.Model.FindSymbol("r").Type.DisplayName);
    }
}
