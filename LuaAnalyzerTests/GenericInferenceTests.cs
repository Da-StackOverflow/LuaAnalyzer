using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public class GenericInferenceTests
{
    [Theory]
    [InlineData("string...", "string")]
    [InlineData("integer...", "integer")]
    public void OpenPackSurvivesFixedParameter(string returns, string expected)
    {
        var source = $"---@return {returns}\nlocal function many() end\n" +
            "---@generic T\n---@param first any\n---@param ... T...\n---@return T...\nlocal function drop(first,...) end\nlocal a,b,c=drop(many())";
        var model = SemanticModel.Analyze(source);
        foreach (var name in new[] { "a", "b", "c" }) Assert.Equal(expected, model.FindSymbol(name).Type.DisplayName);
    }

    [Theory]
    [InlineData("T=string", "string")]
    [InlineData("T: string", "string")]
    [InlineData("T=integer", "integer")]
    public void VariadicGenericFallback(string parameter, string expected)
    {
        var model = SemanticModel.Analyze($"---@generic {parameter}\n---@return T...\nlocal function f() end\nlocal a,b,c=f()");
        foreach (var name in new[] { "a", "b", "c" }) Assert.Equal(expected, model.FindSymbol(name).Type.DisplayName);
    }

    [Theory]
    [InlineData("many()", "integer,string,string")]
    [InlineData("false,many()", "false,integer,string")]
    [InlineData("(many())", "integer,nil,nil")]
    [InlineData("identity(many())", "integer,string,string")]
    [InlineData("42,'text',true", "integer,string,true")]
    [InlineData("false,42", "false,integer,nil")]
    [InlineData("pair()", "integer,string,nil")]
    [InlineData("(pair())", "integer,nil,nil")]
    public void IdentityPackPreservesSlots(string args, string expected)
    {
        var code = "---@return integer,string...\nlocal function many() end\n---@return integer,string\nlocal function pair() end\n" +
            "---@generic T\n---@param ... T...\n---@return T...\nlocal function identity(...) end\n" +
            $"local a,b,c=identity({args})";
        var model = SemanticModel.Analyze(code);
        Assert.Equal(expected.Split(','), new[] { "a", "b", "c" }.Select(key => model.FindSymbol(key).Type.DisplayName));
    }

    [Theory]
    [InlineData("T=integer extends infer T and T or string", "integer")]
    [InlineData("T=string[] extends infer T[] and T or boolean", "string")]
    [InlineData("T=integer extends infer T[] and T or string", "string")]
    public void InferBinderIsNotADefaultCycle(string declaration, string expected)
    {
        var code = $"---@alias Pick<{declaration}> T\n---@type Pick\nlocal result";
        Assert.Equal(expected, SemanticModel.Analyze(code).FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("'one'", "1")]
    [InlineData("'two'", "string")]
    public void KeyBoundUsesLaterArgument(string key, string expected)
    {
        var source = "---@class A\n---@field one 1\n---@field two string\n\n" +
            "---@generic K extends keyof T,T\n---@param object T\n---@param key K\n---@return T[K]\n" +
            $"local function pick(object,key) end\n---@type A\nlocal a\nlocal result=pick(a,{key})";
        var model = SemanticModel.Analyze(source);
        Assert.Equal(expected, model.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(model.Diagnostics, d => d.Code == "generic-constraint-mismatch");
    }

    [Theory]
    [InlineData("first", "boolean")]
    [InlineData("second", "integer")]
    [InlineData("third", "string")]
    public void CallbackRestArgumentsFollowFixedPrefix(string selected, string expected)
    {
        var source = "---@generic T,R\n---@param f fun(flag:boolean,...:T...):R\n---@param ... T...\n" +
            "---@return R\nlocal function apply(f,...) end\n" +
            $"local result=apply(function(first,second,third) return {selected} end,42,'s')";
        Assert.Equal(expected, SemanticModel.Analyze(source).FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("fun<T>(x:T):T", "string")]
    [InlineData("fun<U>(x:U):U", "string")]
    [InlineData("fun<U>(x:U):T", "integer")]
    public void ReturnedFunctionKeepsItsOwnGenericScope(string signature, string expected)
    {
        var source = $"---@generic T\n---@param seed T\n---@return {signature}\nlocal function factory(seed) end\nlocal callback = factory(42)\nlocal result = callback('text')";
        var model = SemanticModel.Analyze(source);
        Assert.Equal(expected, model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("T=U,U=string", "T", "string")]
    [InlineData("T=U[],U=T", "T", "unknown")]
    [InlineData("T=U[],U=T", "U", "unknown")]
    public void CallDefaultsResolveDependencies(string parameters, string result, string expected)
    {
        var source = $"---@generic {parameters}\n---@return {result}\nlocal function make() end\nlocal value = make()";
        var model = SemanticModel.Analyze(source);
        Assert.Equal(expected, model.FindSymbol("value").Type.DisplayName);
    }

    [Theory]
    [InlineData("string|integer|boolean","T extends number and T or never","integer")]
    [InlineData("string|nil","T extends nil and never or T","string")]
    [InlineData("'a'|'b'","T extends 'a' and T or never","\"a\"")]
    [InlineData("never","T extends any and T[] or never","never")]
    [InlineData("string|integer","T extends any and T[] or never","string[] | integer[]")]
    [InlineData("string|integer","T extends string and boolean or T","boolean | integer")]
    [InlineData("{value:string}|{value:integer}","T extends {value:infer P} and P or never","string | integer")]
    [InlineData("{value:string}|{other:number}","T extends {value:infer P} and P or never","string")]
    [InlineData("string|integer","[T] extends [string] and T or boolean","boolean")]
    [InlineData("[integer,string]","T extends [infer A,infer B] and B or never","string")]
    [InlineData("[integer,string]|[boolean,number]","T extends [infer A,infer B] and A or never","integer | boolean")]
    [InlineData("[integer]","T extends [infer A,infer B] and A or boolean","boolean")]
    public void DistributedAlias(string input,string body,string expected)
    {
        var code=$"---@alias Transform<T> {body}\n---@type Transform<{input}>\nlocal direct\n---@generic T\n---@param x T\n---@return Transform<T>\nlocal function transform(x) end\n---@type {input}\nlocal arg\nlocal result=transform(arg)";
        var m=SemanticModel.Analyze(code);
        Assert.Equal(expected,m.FindSymbol("direct").Type.DisplayName);
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("T extends U and T or never","string|integer|nil","string|nil","string | nil")]
    [InlineData("T extends U and never or T","string|integer|nil","string|nil","integer")]
    [InlineData("T extends U and never or T","string?","nil","string")]
    [InlineData("T extends U and T or never","string?","nil","nil")]
    [InlineData("T extends U and T or never","integer|number","string","never")]
    [InlineData("T extends U and T or never","'ok'|'bad'|integer","'ok'","\"ok\"")]
    [InlineData("{value:T} extends {value:U} and T or never","string|nil","nil","string | nil")]
    [InlineData("[T] extends [U] and T or never","string|nil","nil","string | nil")]
    public void DistributedFilter(string body,string input,string filter,string expected)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/types.lua",$"---@alias Filter<T,U> {body}");
        var use=ws.AddFile("/proj/use.lua",$"---@generic T\n---@param x T\n---@return Filter<T,{filter}>\nlocal function filter(x) end\n---@type {input}\nlocal value\nlocal result=filter(value)");
        ws.Analyze();
        Assert.Equal(expected,use.Model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("keyof T",0)]
    [InlineData("keyof User",1)]
    [InlineData("'id'",0)]
    [InlineData("'name'",1)]
    public void DependentKeys(string fallback,int count)
    {
        var source=Records+"\n---@alias From<T extends Base = User,K extends keyof T = "+fallback+"> any";
        var issues=SemanticModel.Analyze(source).Diagnostics.Where(d=>d.Code=="generic-constraint-mismatch").ToArray();
        Assert.Equal(count,issues.Length);
        if(count!=0) Assert.Equal(source.LastIndexOf(fallback,StringComparison.Ordinal),issues[0].Range.Start);
    }
    [Theory]
    [InlineData("'id'",0)]
    [InlineData("'name'",0)]
    [InlineData("'other'",1)]
    public void KeyCallSite(string key,int count)
    {
        var prefix=Records+"\n---@generic T,K extends keyof T\n---@param obj T\n---@param k K\n---@return std.RawGet<T,K>\nlocal function pick(obj,k) end\n---@type User\nlocal u\nlocal r=pick(u,";
        var m=SemanticModel.Analyze(prefix+key+")");
        var issues=m.Diagnostics.Where(d=>d.Code=="generic-constraint-mismatch").ToArray();
        Assert.Equal(count,issues.Length);
        if(count!=0) Assert.Equal(prefix.Length,issues[0].Range.Start);
        else Assert.Equal(key=="'id'" ? "integer" : "string",m.FindSymbol("r").Type.DisplayName);
    }
    [Theory]
    [InlineData("Box<User>['value']['id']","integer")]
    [InlineData("Pick<Box<number>,'value'>","number")]
    [InlineData("Pick<{x:string}&{y:number},'y'>","number")]
    [InlineData("Pick<{x:string}&{x:integer},'x'>","never")]
    [InlineData("Pick<{x:number}&{x:integer},'x'>","number")]
    [InlineData("Pick<{x:integer}&{x:42},'x'>","42")]
    [InlineData("Pick<{x:string|number}&{x:boolean|string},'x'>","string")]
    [InlineData("Pick<{x:string}|{x:number},'x'>","string | number")]
    public void CompositeIndex(string spec,string expected)
    {
        var m=SemanticModel.Analyze(Records+"\n---@class Box<T>\n---@field value T\n\n---@type "+spec+"\nlocal r");
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code=="generic-constraint-mismatch");
    }
    [Theory]
    [InlineData("string","string","integer","boolean","integer")]
    [InlineData("integer","string","integer","boolean","boolean")]
    [InlineData("integer","number","T","boolean","integer")]
    [InlineData("User","Base","T['id']","string","integer")]
    [InlineData("User","infer P","P","boolean","User")]
    [InlineData("{foo:string}","{foo:infer F}","F","boolean","string")]
    [InlineData("{bar:string}","{foo:infer F}","F","boolean","boolean")]
    [InlineData("number[]","infer V[]","V","boolean","number")]
    public void ConditionalAlias(string arg,string pattern,string yes,string no,string expected)
    {
        var m=SemanticModel.Analyze(Records+$"\n---@alias Choose<T> T extends {pattern} and {yes} or {no}\n---@type Choose<{arg}>\nlocal r");
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
    }
    [Theory]
    [InlineData("fun(a:string[],b:number[])","fun(a:infer P[],b:infer P[])","never")]
    [InlineData("fun(a:{x:string},b:{x:integer})","fun(a:{x:infer P},b:{x:infer P})","never")]
    [InlineData("fun(a:fun(x:string),b:fun(x:number))","fun(a:fun(x:infer P),b:fun(x:infer P))","string | number")]
    [InlineData("fun(x:integer):number","fun(x:number):infer P","boolean")]
    [InlineData("fun(x:number):string","fun(x:integer):infer P","string")]
    [InlineData("fun(x:string):number","fun(x:infer P):any","string")]
    [InlineData("fun(x:string):number","fun(x:any):infer P","number")]
    [InlineData("fun(a:string,b:number)","fun(a:infer P,b:infer P)","never")]
    [InlineData("fun(a:integer,b:number)","fun(a:infer P,b:infer P)","integer")]
    [InlineData("fun(a:string,b:string)","fun(a:infer P,b:infer P)","string")]
    [InlineData("fun(self:any,x:string,y:number):any","fun(self:any,...:infer P):any","[string, number]")]
    [InlineData("fun(self:any,x:string):any","fun(self:any,...:infer P):any","[string]")]
    [InlineData("fun(self:any,...:string):any","fun(self:any,...:infer P):any","string")]
    [InlineData("fun(cb:fun(x:string):number)","fun(cb:fun(x:infer P):any)","string")]
    [InlineData("fun():string,number","fun():any,infer P","number")]
    [InlineData("fun():string","fun():any,infer P","boolean")]
    [InlineData("{a:string,b:number}","{a:infer P,b:infer P}","string | number")]
    [InlineData("fun(a:string):integer","fun(a:infer P):infer P","integer")]
    [InlineData("fun(a:string,b:number):integer","fun(a:infer P,b:infer P):infer P","integer")]
    [InlineData("fun(a:string):number,integer","fun(a:infer P):infer P,infer P","number | integer")]
    [InlineData("{a:string,b:fun(x:integer)}","{a:infer P,b:fun(x:infer P)}","string")]
    [InlineData("{a:fun(x:integer),b:string}","{a:fun(x:infer P),b:infer P}","string")]
    [InlineData("fun(cb:fun(x:string):number)","fun(cb:fun(x:infer P):infer P)","string")]
    public void SignatureCapture(string actual,string pattern,string expected)
    {
        var m=SemanticModel.Analyze($"---@alias Capture<T> T extends ({pattern}) and P or boolean\n---@type Capture<({actual})>\nlocal r");
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
    }
    [Theory]
    [InlineData("any","string","integer,string")]
    [InlineData("any","any","integer,string")]
    [InlineData("any","unknown","integer,string")]
    [InlineData("unknown","integer","string")]
    [InlineData("unknown","unknown","integer")]
    [InlineData("unknown","any","integer")]
    [InlineData("never","string","never")]
    [InlineData("string","never","string")]
    [InlineData("any","{x:infer P}","string")]
    [InlineData("unknown","infer P","integer")]
    [InlineData("any","infer P","integer")]
    public void ConditionalSpecialTypes(string input,string pattern,string expected)
    {
        var m=SemanticModel.Analyze($"---@alias Check<T> T extends {pattern} and integer or string\n---@type Check<{input}>\nlocal r");
        Assert.Equal(expected.Split(','),m.FindSymbol("r").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("{foo:string}","string")]
    [InlineData("{bar:string}","integer")]
    public void CaptureScope(string arg,string expected)
    {
        var m=SemanticModel.Analyze("---@alias Choose<P,T> T extends {foo:infer P} and P or P\n---@type Choose<integer,"+arg+">\nlocal r");
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
    }
    [Theory]
    [InlineData("[K in keyof T]: T[K]","User","'name'","string")]
    [InlineData("[K in keyof T]: T[K]","User","'id'","integer")]
    [InlineData("[K in keyof T]?: T[K]","User","'id'","integer | nil")]
    [InlineData("[K in keyof T]-?: T[K]","{x?:string}","'x'","string")]
    [InlineData("[K in keyof T]: boolean","User","'name'","boolean")]
    [InlineData("[K in 'x'|'y']: T","number","'y'","number")]
    [InlineData("[K in 1|2]: T","string","2","string")]
    [InlineData("[K in keyof T]: T[K] extends Wrapper<infer U> and U or unknown","{a:Wrapper<string>,b:Wrapper<number>}","'a'","string")]
    [InlineData("[K in keyof T]: T[K] extends Wrapper<infer U> and U or unknown","{a:Wrapper<string>,b:Wrapper<number>}","'b'","number")]
    [InlineData("[K in keyof T as 'other']: T[K]","{x:integer}","'other'","integer")]
    public void MappedProjection(string body,string arg,string key,string expected)
    {
        var m=SemanticModel.Analyze(Records+"\n---@alias Transform<T> { "+body+"; }\n---@type Transform<"+arg+">["+key+"]\nlocal r");
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
    }
    [Theory]
    [InlineData("'a'|'b'","{x:integer}","a:integer,b:integer")]
    [InlineData("K|'copy'","{x:integer}","copy:integer,x:integer")]
    [InlineData("K|'copy'","{x:integer,y:string}","copy:integer | string,x:integer,y:string")]
    [InlineData("'a'|'b'","{x:integer,y:string}","a:integer | string,b:integer | string")]
    [InlineData("'a'|never","{x:integer}","a:integer")]
    public void MappedOutputKeys(string output,string input,string expected)
    {
        var m=SemanticModel.Analyze("---@alias Spread<T> { [K in keyof T as "+output+"]: T[K]; }\n---@type Spread<"+input+">\nlocal r");
        var obj=Assert.IsType<ObjectType>(m.FindSymbol("r").Type);
        Assert.Equal(expected.Split(','),obj.Fields.Select(f=>f.Name+":"+f.ValueType.DisplayName).Order().ToArray());
    }

    [Theory]
    [InlineData("",true)]
    [InlineData("?",true)]
    [InlineData("+?",true)]
    [InlineData("-?",false)]
    public void MappedOptional(string modifier,bool optional)
    {
        var m=SemanticModel.Analyze("---@alias Copy<T> { [P in keyof T]"+modifier+": T[P]; }\n---@type Copy<{foo?:string}>\nlocal r");
        var field=Assert.Single(Assert.IsType<ObjectType>(m.FindSymbol("r").Type).Fields);
        Assert.Equal(optional,field.Optional);
        Assert.Equal("string",field.ValueType.DisplayName);
    }
    [Theory]
    [InlineData("K")]
    [InlineData("K|'copy'")]
    [InlineData("K extends 'x' and K or never")]
    public void MappedFieldOrigin(string output)
    {
        var ws=new Workspace(["/proj"]);
        var def=ws.AddFile("/proj/base.lua","---@class Base<T>\n---@field x T\nlocal B={}\n---@class Child: Base<string>\nlocal C={}");
        var use=ws.AddFile("/proj/use.lua","---@alias Copy<T> { [K in keyof T as "+output+"]: T[K]; }\n---@type Copy<Child>\nlocal obj\nlocal v=obj.x");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.Length-1;
        Assert.Equal("string",use.Model.FindSymbol("v").Type.DisplayName);
        Assert.Equal(def.Path,service.GotoDefinition(use.Path,pos)?.FilePath);
        Assert.Equal(2,service.FindReferences(def.Path,def.Text.IndexOf("x T",StringComparison.Ordinal)).Count);
    }

    [Theory]
    [InlineData("{x:integer,y?:string}","",false)]
    [InlineData("{y?:string,x:integer}","",false)]
    [InlineData("{x?:integer,y?:string}","",true)]
    [InlineData("{x:integer,y:string}","+?",true)]
    [InlineData("{x?:integer,y?:string}","-?",false)]
    public void MappedCollisionOptional(string input,string modifier,bool expected)
    {
        var m=SemanticModel.Analyze("---@alias Fold<T> { [K in keyof T as 'value']"+modifier+": T[K]; }\n---@type Fold<"+input+">\nlocal r");
        var field=Assert.Single(Assert.IsType<ObjectType>(m.FindSymbol("r").Type).Fields);
        Assert.Equal(expected,field.Optional);
        Assert.Equal(new[]{"integer","string"},field.ValueType.DisplayName.Split(" | ").Order().ToArray());
    }

    [Fact]
    public void DirectMap()
    {
        var m=SemanticModel.Analyze("---@type { [K in 'a'|'b']: K; }\nlocal r");
        var obj=Assert.IsType<ObjectType>(m.FindSymbol("r").Type);
        Assert.Equal(new[]{"a","b"},obj.Fields.Select(f=>f.Name));
        Assert.All(obj.Fields,f=>Assert.Equal(f.Name,Assert.IsType<LiteralType>(f.ValueType).Value));
    }
    [Theory]
    [InlineData("Lock<User>","u.id=2",1)]
    [InlineData("Lock<User>","u['name']='a'",1)]
    [InlineData("Lock<User>","local a=u.id",0)]
    [InlineData("Lock<User>","local a=u a.id=3",1)]
    [InlineData("Lock<User>","u.id,u.name=1,'s'",2)]
    [InlineData("Lock<User>","u.id=2 u.id=3",2)]
    [InlineData("Copy<Lock<User>>","u.id=3",1)]
    [InlineData("Open<Lock<User>>","u.id=3",0)]
    [InlineData("{ -readonly [K in 'x']?: integer; }","u.x=2",0)]
    [InlineData("{ readonly [K in 'x']-?: integer; }","u.x=2",1)]
    [InlineData("{ readonly [K in string]: integer; }","u.x=2",1)]
    [InlineData("Lock<User>","do local u={} u.id=1 end",0)]
    [InlineData("Copy<User>","u.id=3",0)]
    [InlineData("{ +readonly [K in 'x']?: integer; }","u.x=2",1)]
    [InlineData("{ readonly [K in 1|2]: integer; }","u[2]=2",1)]
    [InlineData("Lock<{child:{x:number}}>","u.child.x=2",1)]
    public void MappedReadOnly(string type,string statement,int count)
    {
        var source=Records+"\n---@alias Lock<T> { readonly [K in keyof T]: T[K]; }\n---@alias Open<T> { -readonly [K in keyof T]: T[K]; }\n---@alias Copy<T> { [K in keyof T]: T[K]; }\n---@type "+type+"\nlocal u\n"+statement;
        var issues=SemanticModel.Analyze(source).Diagnostics.Where(d=>d.Code=="read-only").ToArray();
        Assert.Equal(count,issues.Length);
        Assert.All(issues,d=>Assert.True(d.Range.Start>=source.Length-statement.Length));
    }
    [Theory]
    [InlineData("string, number","123","number",0)]
    [InlineData("string, boolean","true","boolean",1)]
    [InlineData("integer, boolean","true","boolean",0)]
    [InlineData("integer, number","123","number",1)]
    public void ExplicitCondition(string types,string arg,string expected,int count)
    {
        var prefix="---@generic U, T extends U extends string and number or boolean\n---@param val T\n---@return T\nlocal function process(val) end\nlocal r=process--[[@<";
        var m=SemanticModel.Analyze(prefix+types+">]]("+arg+")");
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        var issues=m.Diagnostics.Where(d=>d.Code=="generic-constraint-mismatch").ToArray();
        Assert.Equal(count,issues.Length);
        if(count>0) Assert.Equal(prefix.Length+types.IndexOf(',')+2,issues[0].Range.Start);
    }
    [Theory]
    [InlineData("string","string")]
    [InlineData("integer[]","integer[]")]
    [InlineData("table<string, number>","table<string, number>")]
    [InlineData("string | boolean","string | boolean")]
    public void ExplicitFactory(string type,string expected)
    {
        var m=SemanticModel.Analyze("---@generic T\n---@return T\nlocal function make() end\nlocal r=make--[[@<"+type+">]]()");
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
    }
    [Fact]
    public void ExplicitSyntax()
    {
        var root=LuaAnalyzer.Parser.LuaParser.Parse("local r=make--[[@<string>]]()").Root;
        var nodes=root.DescendantsAndSelf().ToArray();
        var tag=Assert.Single(nodes,n=>n.SyntaxKind==LuaAnalyzer.Parser.LuaSyntaxKind.DocTagCallGeneric);
        // The original call_generic snapshot places the annotation beside the callee.
        var call=tag.Parent.Parent;
        Assert.Equal(LuaAnalyzer.Parser.LuaSyntaxKind.CallExpr,call.SyntaxKind);
        Assert.Equal(call.FirstChild(LuaAnalyzer.Parser.LuaSyntaxKind.NameExpr).End,tag.Parent.Start);
        Assert.Equal(call.FirstChild(LuaAnalyzer.Parser.LuaSyntaxKind.CallArgList).Start,tag.Parent.End);
        Assert.Equal("string",tag.FirstChild(LuaAnalyzer.Parser.LuaSyntaxKind.DocTypeList).GetText());
    }
    [Theory]
    [InlineData("id--[[@<number>]](1)","number",0)]
    [InlineData("id--[[@<string>]](1)","string",1)]
    [InlineData("id--[[@<number>]](id--[[@<integer>]](1))","number",0)]
    [InlineData("id(id--[[@<number>]](1))","number",0)]
    [InlineData("id(1)","integer",0)]
    public void ExplicitIsolation(string expr,string result,int errors)
    {
        var m=SemanticModel.Analyze(Id+"local a=id--[[@<string>]]('s')\nlocal r="+expr,analyzerConfig:new AnalyzerConfig());
        Assert.Equal(result,m.FindSymbol("r").Type.DisplayName);
        Assert.Equal(errors,m.Diagnostics.Count(d=>d.Code=="param-type-mismatch"));
    }
    const string Records = "---@class Base\n---@field id integer\n\n---@class User: Base\n---@field name string\n\n---@alias Pick<T,K extends keyof T> T[K]\n";
    [Theory]
    [InlineData("std.RawGet<User,'name'>", "string")]
    [InlineData("keyof User", "\"name\" | \"id\"")]
    [InlineData("Pick<User,keyof User>", "string | integer")]
    [InlineData("Pick<{x?:number},'x'>", "number | nil")]
    [InlineData("User['name']", "string")]
    [InlineData("User['id']", "integer")]
    [InlineData("Pick<User,'id'>", "integer")]
    [InlineData("Pick<User,'name'|'id'>", "string | integer")]
    [InlineData("Pick<{x:number},'x'>", "number")]
    [InlineData("Pick<string[],1>", "string")]
    [InlineData("Pick<table<string,number>,'x'>", "number")]
    public void IndexedType(string spec,string expected)
    {
        var m=SemanticModel.Analyze(Records+"---@type "+spec+"\nlocal result");
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code=="generic-constraint-mismatch");
    }
    [Theory]
    [InlineData("keyof Base",0)]
    [InlineData("keyof User",0)]
    [InlineData("keyof {name:string,other:boolean}",1)]
    [InlineData("'name'",0)]
    [InlineData("'id'|'name'",0)]
    [InlineData("'id'|'missing'",1)]
    [InlineData("'missing'",1)]
    [InlineData("string",1)]
    public void KeyConstraint(string key,int count)
    {
        var prefix=Records+"---@type Pick<User,";
        var m=SemanticModel.Analyze(prefix+key+">\nlocal result");
        var issues=m.Diagnostics.Where(d=>d.Code=="generic-constraint-mismatch").ToArray();
        Assert.Equal(count,issues.Length);
        if(count!=0) Assert.Equal(prefix.Length,issues[0].Range.Start);
    }
    [Theory]
    [InlineData("'name'","string")]
    [InlineData("'id'","integer")]
    public void KeyFunction(string key,string expected)
    {
        var m=SemanticModel.Analyze("---@generic T,K extends keyof T\n---@param obj T\n---@param key K\n---@return T[K]\nlocal function get(obj,key) error() end\nlocal result=get({name='a',id=2},"+key+")");
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code=="generic-constraint-mismatch" || d.Code=="param-type-mismatch");
    }
    const string Id = "---@generic T\n---@param x T\n---@return T\nlocal function id(x) return x end\n";
    [Theory]
    [InlineData("1", "integer")]
    [InlineData("'abc'", "string")]
    [InlineData("id(1.5)", "number")]
    public void IndependentCalls(string arg,string expected)
    {
        var m = SemanticModel.Analyze(Id + $"local a=id('x')\nlocal b=id({arg})", analyzerConfig:new AnalyzerConfig());
        Assert.Equal("string",m.FindSymbol("a").Type.DisplayName);
        Assert.Equal(expected,m.FindSymbol("b").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "param-type-mismatch" or "return-type-mismatch");
    }
    [Theory]
    [InlineData("1",0)]
    [InlineData("'x'",1)]
    public void Constraint(string arg,int count)
    {
        var src=Id.Replace("generic T","generic T: number")+$"local a=id({arg})";
        var m=SemanticModel.Analyze(src);
        Assert.Equal(count,m.Diagnostics.Count(d=>d.Code=="generic-constraint-mismatch"));
        Assert.DoesNotContain(SemanticModel.Analyze(src,analyzerConfig:new AnalyzerConfig { DisabledDiagnostics=new HashSet<string>{"generic-constraint-mismatch"} }).Diagnostics,d=>d.Code=="generic-constraint-mismatch");
    }
    [Theory]
    [InlineData("T[]","string[]","T","string")]
    [InlineData("Box<T>","Box<integer>","T","integer")]
    [InlineData("T","string","Box<T[]>","Box<string[]>")]
    [InlineData("T?","integer?","T","integer")]
    public void Nested(string pattern,string actual,string result,string expected)
    {
        var src=$"---@generic T\n---@param x {pattern}\n---@return {result}\nlocal function f(x) error('external') end\n---@type {actual}\nlocal v\nlocal y=f(v)";
        var m=SemanticModel.Analyze(src);
        Assert.Equal(expected,m.FindSymbol("y").Type.DisplayName);
    }
    private const string Classes="---@class Component\n---@class G.A\n---@class G.B: Component\n---@class G.C: G.B\n";
    [Theory]
    [InlineData("`T`","'G.A'","G.A",1)]
    [InlineData("`T`","'G.B'","G.B",0)]
    [InlineData("`T`","'G.C'","G.C",0)]
    [InlineData("`T`","'Component'","Component",0)]
    [InlineData("T","'G.C'","string",1)]
    [InlineData("T","obj","G.C",0)]
    public void ClassBound(string pattern,string argument,string expected,int errors)
    {
        var src=Classes+"---@generic T: Component\n---@param name "+pattern+"\n---@return T\nlocal function make(name) error() end\n---@type G.C\nlocal obj\nlocal r=make("+argument+")";
        var m=SemanticModel.Analyze(src);
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        var issues=m.Diagnostics.Where(d=>d.Code=="generic-constraint-mismatch").ToArray();
        Assert.Equal(errors,issues.Length);
        if(errors>0) Assert.Equal(src.LastIndexOf(argument,StringComparison.Ordinal),issues[0].Range.Start);
    }
    [Theory]
    [InlineData("{value:T}","{value=1}","integer")]
    [InlineData("{value:T}","{other=2,value='s'}","string")]
    [InlineData("{data:{value:T}}","{data={value=2.5}}","number")]
    [InlineData("{items:T[]}","{items={1,2}}","integer")]
    [InlineData("{left:T,right:T}","{left=1,right='a'}","integer | string")]
    [InlineData("{value:T}","{value=false}","false")]
    public void ShapeArgument(string pattern,string arg,string expected)
    {
        var text="---@generic T\n---@param input "+pattern+"\n---@return T\nlocal function take(input) error() end\nlocal result=take("+arg+")";
        var m=SemanticModel.Analyze(text);
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code=="param-type-mismatch");
    }
    [Theory]
    [InlineData("string","v","string")]
    [InlineData("integer","v","integer")]
    [InlineData("string[]","v[1]","string")]
    [InlineData("string","42","integer")]
    public void CallbackDefault(string fallback,string expression,string expected)
    {
        var src="---@generic T="+fallback+",R\n---@param cb fun(v:T):R\n---@return R\nlocal function transform(cb) error() end\nlocal result=transform(function(v) return "+expression+" end)";
        Assert.Equal(expected,SemanticModel.Analyze(src).FindSymbol("result").Type.DisplayName);
    }
    [Theory]
    [InlineData("---@class Box<T extends string, U extends T = \"x\">",1)]
    [InlineData("---@class Box<T extends string, U extends T = T>",0)]
    [InlineData("---@class Box<T extends string, U extends string = T>",0)]
    [InlineData("---@class Box<T extends number, U extends string = T>",1)]
    [InlineData("---@class Box<T extends number = string>",1)]
    [InlineData("---@alias Box<T extends number = string> T",1)]
    [InlineData("---@generic T extends number = string\nlocal function f() end",1)]
    [InlineData("---@class Box<T extends number[] = string[]>",1)]
    [InlineData("---@class Box<T extends number[] = integer[]>",0)]
    public void DefaultConstraint(string source,int errors)
    {
        var model=SemanticModel.Analyze(source);
        var issues=model.Diagnostics.Where(d=>d.Code=="generic-constraint-mismatch").ToArray();
        Assert.Equal(errors,issues.Length);
        if(errors>0) Assert.Equal(source.IndexOf("= ",StringComparison.Ordinal)+2,issues[0].Range.Start);
    }
    [Fact]
    public void MultipleResults()
    {
        var m=SemanticModel.Analyze("---@generic T,U\n---@param a T\n---@param b U\n---@return U,T\nlocal function swap(a,b) return b,a end\nlocal x,y=swap(1,'a')");
        Assert.Equal("string",m.FindSymbol("x").Type.DisplayName);
        Assert.Equal("integer",m.FindSymbol("y").Type.DisplayName);
    }
}
