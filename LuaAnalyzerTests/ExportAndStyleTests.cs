using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class ExportAndStyleTests
{
    [Theory]
    [InlineData("local x=assert(v,format())","non-literal-expressions-in-assert",1)]
    [InlineData("local x=assert(v,'a'..v)","non-literal-expressions-in-assert",1)]
    [InlineData("local msg='x' local x=assert(v,msg)","non-literal-expressions-in-assert",0)]
    [InlineData("local x=assert(v,t.msg)","non-literal-expressions-in-assert",0)]
    [InlineData("assert(v,format())","non-literal-expressions-in-assert",0)]
    [InlineData("if x then a() b() c() else return end d()","invert-if",1)]
    [InlineData("while ok do if x then a() b() c() else break end d() end","invert-if",1)]
    [InlineData("if x then a() b() c() else return end","invert-if",0)]
    [InlineData("if x then a() b() else return end d()","invert-if",0)]
    [InlineData("if x then a() b() c() elseif y then a() else return end d()","invert-if",0)]
    [InlineData("if x then a() b() return else return end d()","invert-if",0)]
    [InlineData("local t={x=1} local a=t.x print(t.x)","preferred-local-alias",1)]
    [InlineData("local t={x=1} local a=t.x a=2 print(t.x)","preferred-local-alias",0)]
    [InlineData("local t={x=1} local a=t.x t.x=2 print(t.x)","preferred-local-alias",0)]
    [InlineData("local t={x=1} local a=t.x do local t={} print(t.x) end","preferred-local-alias",0)]
    [InlineData("local t={x=1} do local a=t.x end print(t.x)","preferred-local-alias",0)]
    public void Style(string src,string code,int count)
    {
        Assert.Equal(count,SemanticModel.Analyze(src,analyzerConfig:new AnalyzerConfig()).Diagnostics.Count(d=>d.Code==code));
        Assert.DoesNotContain(SemanticModel.Analyze(src).Diagnostics,d=>d.Code==code);
    }

    [Theory]
    [InlineData("return {}",1)]
    [InlineData("return {['x']=1}",0)]
    [InlineData("return {y=1}",1)]
    [InlineData("return {[key]=1}",0)]
    public void DirectTable(string source,int count)
    {
        var ws = new Workspace(["/proj"], analyzerConfig:new AnalyzerConfig());
        ws.AddFile("/proj/sub.lua",source);
        var file = ws.AddFile("/proj/main.lua","local v=require('sub').x");
        ws.Analyze();
        Assert.Equal(count,file.Model.Diagnostics.Count(d=>d.Code=="undefined-field"));
    }

    [Theory]
    [InlineData("local x=m.nope",1,0)]
    [InlineData("local x=m.value",0,0)]
    [InlineData("m.run()",0,0)]
    [InlineData("m.extra=1",0,1)]
    [InlineData("m.value=1",0,1)]
    [InlineData("m['value']=1",0,1)]
    [InlineData("require('m').extra=1",0,1)]
    [InlineData("local x=require('m').nope",1,0)]
    [InlineData("do local m={} m.extra=1 end",0,0)]
    [InlineData("local x=m[k]",0,0)]
    [InlineData("local x=m.added",0,0)]
    public void Export(string body,int reads,int writes)
    {
        var ws=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        var main=ws.AddFile("/proj/main.lua","local m=require('m')\n"+body);
        var mod=ws.AddFile("/proj/m.lua","local M={value=1}\nM.added=2\nfunction M.run() end\nlocal x=M.nope\nreturn M");
        ws.Analyze();
        Assert.Single(mod.Model.Diagnostics,d=>d.Code=="undefined-field");
        Assert.DoesNotContain(mod.Model.Diagnostics,d=>d.Code=="inject-field");
        Assert.Equal(reads,main.Model.Diagnostics.Count(d=>d.Code=="undefined-field"));
        Assert.Equal(writes,main.Model.Diagnostics.Count(d=>d.Code=="inject-field"));
    }
}
