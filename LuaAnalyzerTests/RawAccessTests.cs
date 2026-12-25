using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class RawAccessTests
{
    [Theory]
    [InlineData("local o={} local k='name' o[k]='Tom'", "o.name", "string")]
    [InlineData("local o={} local k='x' o.x=42", "o[k]", "integer")]
    [InlineData("local o={} local i=1 rawset(o,i,'Lua')", "o[1]", "string")]
    [InlineData("local o={} local k='x' local j=k k='y' o[j]=42 o[k]='s'", "rawget(o,j)", "integer")]
    [InlineData("local o={} local k=1 o[k]=42 k='1' o[k]='s'", "o[k]", "string")]
    [InlineData("local o={} local k='a' do local k='b' o[k]=1 end o[k]='s'", "o.b", "integer")]
    [InlineData("local o={} local k if flag then k='x' else k='x' end o[k]=42", "o.x", "integer")]
    [InlineData("local o={} o.x=42 local k='x' if flag then k='y' end", "o[k]", "unknown")]
    [InlineData("local o={} o.x=42 local k='x' k=other", "o[k]", "unknown")]
    [InlineData("local o={} local k='x' k,o[k]='y',42", "o.x", "integer")]
    [InlineData("local o={} o[1]='a' o[2]=42", "o[1]", "string")]
    [InlineData("local o={} o[1]=42 o['1']='a'", "o[1]", "integer")]
    [InlineData("local o={} o['1']='a' o[1]=42", "o['1']", "string")]
    [InlineData("local o={} local b=o b[0]=42", "rawget(o,0)", "integer")]
    [InlineData("local o={} rawset(o,1,'a')", "o[1]", "string")]
    [InlineData("local o={} rawset(o,1,'a') rawset(o,1,nil)", "rawget(o,1)", "nil")]
    [InlineData("local o={} o[1]=42", "rawget(o,2)", "nil")]
    [InlineData("local o={} if flag then o[1]=42 else o[1]='s' end", "o[1]", "integer | string")]
    [InlineData("local o={}\nrawset(o,'x',1)","o.x","integer")]
    [InlineData("local o={}\nrawset(o,'x',1)","rawget(o,'x')","integer")]
    [InlineData("local o={x=1}","rawget(o,'x')","integer")]
    [InlineData("local o={}\nrawset(o,'x',1)\nrawset(o,'x','s')","o.x","string")]
    [InlineData("local o={x=1}\nrawset(o,'x',nil)","rawget(o,'x')","nil")]
    [InlineData("local o=setmetatable({},{__index={x=1}})","rawget(o,'x')","nil")]
    [InlineData("local o=setmetatable({},{__index={x=1}})\nrawset(o,'x','s')","o.x","string")]
    [InlineData("local o=setmetatable({x='s'},{__index={x=1}})\nrawset(o,'x',nil)","o.x","integer")]
    [InlineData("local o=setmetatable({},{__index=function() return 1 end})","rawget(o,'x')","nil")]
    public void Lookup(string setup,string expr,string expected)
    {
        var m=SemanticModel.Analyze(setup+"\nlocal y="+expr);
        Assert.Equal(expected,m.FindSymbol("y").Type.DisplayName);
    }
}
