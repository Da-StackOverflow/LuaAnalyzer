using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class ReceiverInferenceTests
{
    const string Def="local Animal={}\nAnimal.__index=Animal\nfunction Animal:new(name) return setmetatable({name=name,id=1},self) end\nfunction Animal:speak() return self.name end\n";
    [Theory]
    [InlineData("a.name","string")]
    [InlineData("a.id","integer")]
    [InlineData("a:speak()","string")]
    [InlineData("b:speak()","integer")]
    [InlineData("b.name","integer")]
    public void Instances(string expr,string expected)
    {
        var m=SemanticModel.Analyze(Def+"local a=Animal:new('dog')\nlocal b=Animal.new(Animal,42)\nlocal y="+expr);
        Assert.Equal(expected,m.FindSymbol("y").Type.DisplayName);
    }
    [Theory]
    [InlineData("local t={} setmetatable(t,self) t.name=name t.age=0 return t", "a:speak()", "string")]
    [InlineData("local t={} setmetatable(t,self) t.name=name t.age=0 return t", "a.age", "integer")]
    [InlineData("local t=setmetatable({name=1},self) t['name']=name return t", "a.name", "string")]
    [InlineData("local t={} t.name,t.age=name,1 return setmetatable(t,self)", "a.age", "integer")]
    [InlineData("local t={} rawset(t,'name',name) setmetatable(t,self) return t", "a:speak()", "string")]
    [InlineData("local t={} setmetatable(t,self) t.name=name t={} return t", "a.name", "unknown")]
    [InlineData("local t={} t.name=name return t", "a:speak()", "unknown")]
    public void Steps(string body,string access,string expected)
    {
        var src=Def.Replace("return setmetatable({name=name,id=1},self)",body)+"local a=Animal:new('cat')\nlocal y="+access;
        Assert.Equal(expected,SemanticModel.Analyze(src).FindSymbol("y").Type.DisplayName);
    }

    [Fact]
    public void ImportedPrototype()
    {
        var ws=new Workspace();
        ws.AddFile("/p/animal.lua",Def+"return Animal");
        ws.AddFile("/p/main.lua","local A=require('animal')\nlocal a=A:new('dog')\nlocal y=a:speak()");
        ws.Analyze();
        Assert.Equal("string",ws.FindFile("/p/main.lua").Model.FindSymbol("y").Type.DisplayName);
    }
    [Fact]
    public void NoImplicitPrototype()
    {
        var m=SemanticModel.Analyze(Def.Replace("Animal.__index=Animal","")+"local a=Animal:new('dog')\nlocal y=a:speak()");
        Assert.Equal("unknown",m.FindSymbol("y").Type.DisplayName);
    }
}
