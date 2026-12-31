using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class CallArgumentTests
{
    [Theory]
    [InlineData("Wrap<{title:string}>")]
    [InlineData("Mid<{title:integer}>")]
    [InlineData("Leaf<{title:number}>")]
    public void InheritedNavigation(string type)
    {
        var ws=new Workspace(["/proj"]);
        var text="---@type "+type+"\nlocal x\nlocal value=x.title";
        var use=ws.AddFile("/proj/use.lua",text);
        ws.AddFile("/proj/lib.lua",Layers);
        ws.Analyze();
        var service=new LanguageService(ws);
        var loc=service.GotoDefinition(use.Path,text.LastIndexOf("title",StringComparison.Ordinal)+1);
        Assert.NotNull(loc);
        Assert.Equal(use.Path,loc.FilePath);
        Assert.Equal(text.IndexOf("title",StringComparison.Ordinal),loc.Range.Start);
        Assert.Equal(5,loc.Range.Length);
        Assert.Contains(service.CompleteInText(text[..^5],text.Length-5),i=>i.Label=="title");
    }
    [Theory]
    [InlineData("---@alias Payload {title:string}","Leaf<Payload>")]
    [InlineData("---@alias Payload<T> {title:T}","Leaf<Payload<string>>")]
    [InlineData("---@class Payload\n---@field title string\nlocal P={}","Leaf<Payload>")]
    [InlineData("---@class Payload<T>\n---@field title T\nlocal P={}","Leaf<Payload<string>>")]
    public void ForeignBaseDefinition(string definition,string type)
    {
        var ws=new Workspace(["/proj"]);
        var text="---@type "+type+"\nlocal x\nlocal r=x.title";
        var use=ws.AddFile("/proj/use.lua",text);
        ws.AddFile("/proj/lib.lua",Layers);
        var source=ws.AddFile("/proj/payload.lua",definition);
        ws.Analyze();
        Assert.Equal("string",use.Model.FindSymbol("r").Type.DisplayName);
        var loc=new LanguageService(ws).GotoDefinition(use.Path,text.LastIndexOf("title",StringComparison.Ordinal)+1);
        Assert.NotNull(loc);
        Assert.Equal(source.Path,loc.FilePath);
        Assert.Equal(definition.IndexOf("title",StringComparison.Ordinal),loc.Range.Start);
    }
    [Theory]
    [InlineData("Shape<T>","x.title","string")]
    [InlineData("Shape<T[]>","x.title","string[]")]
    [InlineData("Indirect<T>","x.title","string[]")]
    [InlineData("Shape<T>","x.get()","string")]
    [InlineData("Shape<T>","x.convert(1)","integer")]
    [InlineData("{title:T}","x.title","string")]
    public void AliasParent(string parent,string expr,string expected)
    {
        var ws=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        var use=ws.AddFile("/proj/use.lua","---@type Child<string>\nlocal x\nlocal result="+expr);
        ws.AddFile("/proj/class.lua","---@class Child<T>: "+parent+"\nlocal C={}");
        ws.AddFile("/proj/aliases.lua","---@alias Shape<V> {title:V,get:fun():V,convert:fun<U>(x:U):U}\n---@alias Indirect<X> Shape<X[]>");
        ws.Analyze();
        Assert.Equal(expected,use.Model.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(use.Model.Diagnostics,d=>d.Code=="undefined-field");
        var text="---@type Child<string>\nlocal x\nx.";
        Assert.Contains(new LanguageService(ws).CompleteInText(text,text.Length),i=>i.Label=="title");
    }
    [Theory]
    [InlineData("fun():string, next: integer","x.next","integer")]
    [InlineData("fun():string, next?: integer","x.first()","string")]
    [InlineData("fun():string, next: fun():number","x.next()","number")]
    [InlineData("fun():string, number, next: boolean","x.next","boolean")]
    [InlineData("fun():(a:string,b:number), next: boolean","x.next","boolean")]
    public void ReturnBoundary(string body,string expr,string expected)
    {
        var m=SemanticModel.Analyze("---@type {first:"+body+"}\nlocal x\nlocal r="+expr);
        Assert.Equal(expected,m.FindSymbol("r").Type.DisplayName);
        Assert.Equal(2,Assert.IsType<ObjectType>(m.FindSymbol("x").Type).Fields.Count);
    }
    [Theory]
    [InlineData("fun():(a:string,b:number)","string","number")]
    [InlineData("fun():string, integer","string","integer")]
    [InlineData("fun():integer, ok:boolean","integer","boolean")]
    public void NamedReturns(string signature,string first,string second)
    {
        var m=SemanticModel.Analyze("---@type "+signature+"\nlocal f\nlocal a,b=f()");
        Assert.Equal(first,m.FindSymbol("a").Type.DisplayName);
        Assert.Equal(second,m.FindSymbol("b").Type.DisplayName);
    }
    [Theory]
    [InlineData(@"x['\x74itle']",@"x['caption']")]
    [InlineData(@"x['ti\116le']",@"x['caption']")]
    [InlineData("x[ [[title]] ]","x[ [[caption]] ]")]
    [InlineData("x[(('title'))]","x[(('caption'))]")]
    [InlineData("rawget(x,('title'))","rawget(x,('caption'))")]
    [InlineData("x[ [[\ntitle]] ]","x[ [[\ncaption]] ]")]
    [InlineData("x[ [=[\r\ntitle]=] ]","x[ [=[\r\ncaption]=] ]")]
    [InlineData("rawget(x,[==[\rtitle]==])","rawget(x,[==[\rcaption]==])")]
    [InlineData("x[ [==[title]==] ]","x[ [==[caption]==] ]")]
    [InlineData("rawget(x,'title')","rawget(x,'caption')")]
    [InlineData(@"rawset(x,'\116itle',1)","rawset(x,'caption',1)")]
    [InlineData("rawget(x,[=[title]=])","rawget(x,[=[caption]=])")]
    public void LiteralMemberNavigation(string expression,string expected)
    {
        var ws=new Workspace(["/proj"]);
        var def=ws.AddFile("/proj/base.lua","---@class Record\n---@field title integer\nlocal R={}");
        const string prefix="---@type Record\nlocal x\nlocal a=x.title\nlocal b=";
        var use=ws.AddFile("/proj/use.lua",prefix+expression+"\nlocal rawget=function() end\nrawget(x,'title')");
        ws.Analyze(); var service=new LanguageService(ws);
        var pos=prefix.Length+expression.IndexOf("le",StringComparison.Ordinal);
        Assert.Equal(def.Path,service.GotoDefinition(use.Path,pos)?.FilePath);
        Assert.Equal(3,service.FindReferences(use.Path,pos).Count);
        var hover=service.Hover(use.Path,pos);
        Assert.Equal("field",hover.Kind);
        Assert.Equal("integer",hover.Type.DisplayName);
        Assert.Equal("title",hover.Name);
        var edit=service.Rename(use.Path,pos,"caption");
        var changed=use.Text;
        foreach(var e in edit.Changes[use.Path].OrderByDescending(e=>e.Range.Start))
            changed=changed.Remove(e.Range.Start,e.Range.Length).Insert(e.Range.Start,e.NewText);
        Assert.Equal(prefix.Replace("x.title","x.caption")+expected+"\nlocal rawget=function() end\nrawget(x,'title')",changed);
    }

    [Theory]
    [InlineData("x[key]")]
    [InlineData("x[(key)]")]
    [InlineData("rawget(x,key)")]
    [InlineData("rawset(x,key,2)")]
    [InlineData("x[key]=2")]
    public void ConstantFieldUsage(string access)
    {
        var ws=new Workspace(["/proj"]);
        var def=ws.AddFile("/proj/base.lua","---@class Record\n---@field title integer\nlocal R={}");
        const string prefix="---@type Record\nlocal x\nlocal key='title'\nlocal other=key\n";
        const string suffix="\nkey='other'\nlocal z=x[key]";
        var statement=access.Contains('=') || access.StartsWith("rawset") ? access : "local a="+access;
        var use=ws.AddFile("/proj/use.lua",prefix+statement+suffix);
        ws.Analyze(); var service=new LanguageService(ws);
        var pos=def.Text.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal(2,service.FindReferences(def.Path,pos).Count);
        var edit=Assert.Single(service.Rename(def.Path,pos,"caption").Changes[use.Path]);
        Assert.Equal(prefix+statement.Replace("key","'caption'")+suffix,use.Text.Remove(edit.Range.Start,edit.Range.Length).Insert(edit.Range.Start,edit.NewText));
        Assert.Equal(prefix.IndexOf("key",StringComparison.Ordinal),service.GotoDefinition(use.Path,prefix.Length+statement.IndexOf("key",StringComparison.Ordinal)).Range.Start);
    }

    [Theory]
    [InlineData("return {title=1,taken=2}")]
    [InlineData("return {['title']=1,taken=2}")]
    [InlineData("local M={[\"title\"]=1,taken=2} return M")]
    [InlineData("local M={taken=2} M['title']=1 return M")]
    [InlineData("return {[ [=[title]=] ]=1,taken=2}")]
    [InlineData("local M={title=1,taken=2} return M")]
    [InlineData("local M={taken=2} M.title=1 return M")]
    [InlineData("local M={taken=2} function M.title() end return M")]
    [InlineData("local M={taken=2} function M:title() end return M")]
    public void ForwardedExportIdentity(string source)
    {
        var ws=new Workspace(["/proj"]);
        var def=ws.AddFile("/proj/api.lua",source);
        ws.AddFile("/proj/bridge.lua","return require('api')");
        ws.AddFile("/proj/facade.lua","local F=require('bridge') return F");
        ws.AddFile("/proj/other.lua",source);
        var use=ws.AddFile("/proj/use.lua","local a=require('facade')\nlocal z=a.title\na:title()\nlocal b=require('api')['title']\nlocal q=require('other').title");
        ws.Analyze(); var service=new LanguageService(ws);
        var pos=source.IndexOf("title",StringComparison.Ordinal);
        foreach(var (file,start) in new[]{(def,pos),(use,use.Text.IndexOf("title",StringComparison.Ordinal))})
        {
            var location=service.GotoDefinition(file.Path,start+1);
            Assert.Equal(def.Path,location?.FilePath);
            Assert.Equal(pos,location.Range.Start);
            Assert.Equal(4,service.FindReferences(file.Path,start+1).Count);
            Assert.Null(service.Rename(file.Path,start+1,"taken"));
            var changes=service.Rename(file.Path,start+1,"caption").Changes;
            Assert.Equal(2,changes.Count);
            var declaration=Assert.Single(changes[def.Path]);
            Assert.Equal(source.Replace("title","caption"),source.Remove(declaration.Range.Start,declaration.Range.Length).Insert(declaration.Range.Start,declaration.NewText));
            var result=use.Text;
            foreach(var e in changes[use.Path].OrderByDescending(e=>e.Range.Start)) result=result.Remove(e.Range.Start,e.Range.Length).Insert(e.Range.Start,e.NewText);
            Assert.Equal(use.Text.Replace("a.title","a.caption").Replace("a:title","a:caption").Replace("'title'","'caption'"),result);
        }
    }

    [Theory]
    [InlineData("return {a={title=1},b={title=2}}")]
    [InlineData("local M={a={title=1},b={title=2}} return M")]
    [InlineData("local M={} M.a={title=1} M.b={title=2} return M")]
    [InlineData("local M={a={},b={}} M.a.title=1 M.b.title=2 return M")]
    [InlineData("local M={} M.a={} M.b={} M.a['title']=1 M['b'].title=2 return M")]
    [InlineData("local M={a={},b={}} function M.a.title() end function M.b:title() end return M")]
    [InlineData("local M={a={},b={}} M.a.title,M.b.title=1,2 return M")]
    public void NestedExportIdentity(string source)
    {
        var ws=new Workspace(["/proj"]);
        var def=ws.AddFile("/proj/api.lua",source);
        ws.AddFile("/proj/bridge.lua","return require('api')");
        var use=ws.AddFile("/proj/use.lua","local m=require('bridge')\nlocal x=m.a.title\nlocal y=m.b.title");
        ws.Analyze(); var service=new LanguageService(ws);
        foreach(var pos in new[]{source.IndexOf("title",StringComparison.Ordinal),source.LastIndexOf("title",StringComparison.Ordinal)})
        {
            int target=pos==source.IndexOf("title",StringComparison.Ordinal)?use.Text.IndexOf("title",StringComparison.Ordinal):use.Text.LastIndexOf("title",StringComparison.Ordinal);
            Assert.Equal(pos,service.GotoDefinition(use.Path,target)?.Range.Start);
            var changes=service.Rename(def.Path,pos,"caption").Changes;
            Assert.Equal(pos,Assert.Single(changes[def.Path]).Range.Start);
            Assert.Equal(target,Assert.Single(changes[use.Path]).Range.Start);
        }
    }

    [Theory]
    [InlineData("T","fun():self","()","Box<unknown>")]
    [InlineData("T=string","fun():self","()","Box<string>")]
    [InlineData("T","fun(x:T):self","(1)","Box<integer>")]
    [InlineData("T","fun(x:T):self","('abc')","Box<string>")]
    [InlineData("T:Base","fun(x:T):self","(child)","Box<Child>")]
    [InlineData("T","fun(x:T):self","--[[@<number>]](1)","Box<number>")]
    public void ClassConstructorSelf(string slots,string signature,string args,string expected)
    {
        var source="---@class Base\n\n---@class Child: Base\n\n---@type Child\nlocal child\n---@class Box<"+slots+">\n---@overload "+signature+"\nlocal Make\nlocal result=Make"+args;
        var model=SemanticModel.Analyze(source,analyzerConfig:new AnalyzerConfig());
        Assert.Equal(expected,model.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(model.Diagnostics,d=>d.Code is "call-non-callable" or "generic-constraint-mismatch" or "param-type-mismatch");
    }

    [Theory]
    [InlineData("factory(1)","Product<integer>","boolean")]
    [InlineData("factory('x')","Product<string>","boolean")]
    [InlineData("factory(2,3)","Product<integer>","number")]
    public void ConstructorOverloadHelp(string call,string expected,string second)
    {
        var ws=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        ws.AddFile("/proj/factory.lua","---@class Product<T>\n---@overload fun(x:T):self,boolean\n---@overload fun(x:T,count:integer):self,number\nlocal Product={}\nreturn Product");
        var use=ws.AddFile("/proj/use.lua","local factory=require('factory')\nlocal a,b="+call);
        ws.Analyze();
        Assert.Equal(expected,use.Model.FindSymbol("a").Type.DisplayName);
        Assert.Equal(second,use.Model.FindSymbol("b").Type.DisplayName);
        var help=new LanguageService(ws).SignatureHelp(use.Path,use.Text.Length-1);
        Assert.NotNull(help);
        Assert.Equal(2,help.Candidates.Count);
        Assert.Contains(expected,help.Label);
        Assert.Equal(call.Contains(',')?1:0,help.ActiveParameter);
    }

    [Theory]
    [InlineData("c(c,1)","integer")]
    [InlineData("m.Factory()","Factory")]
    [InlineData("m['Factory']()","Factory")]
    [InlineData("m.product()","Product<string>")]
    [InlineData("m.product():value()","string")]
    [InlineData("take(m.pair())","boolean")]
    public void CallableMember(string call,string expected)
    {
        const string source="---@class Callable\n---@overload fun<T>(self:self,value:T):T\n---@type Callable\nlocal c\n---@class Factory\n---@overload fun():self\n\n---@class Product<T>\n---@overload fun():self\nlocal Product={}\n---@return T\nfunction Product:value() end\n---@class Pair\n---@overload fun():string,boolean\n\n---@class Mod\n---@field Factory Factory\n---@field product Product<string>\n---@field pair Pair\n---@type Mod\nlocal m\n---@generic U\n---@param a string\n---@param b U\n---@return U\nlocal function take(a,b) end\nlocal result=";
        var model=SemanticModel.Analyze(source+call,analyzerConfig:new AnalyzerConfig());
        Assert.Equal(expected,model.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(model.Diagnostics,d=>d.Code is "missing-parameter" or "param-type-mismatch" or "call-non-callable");
    }

    [Theory]
    [InlineData("Box<number>","(1)",0)]
    [InlineData("Box<number>","('x')",1)]
    [InlineData("Box<string>","(1)",1)]
    [InlineData("Box<string>","('x')",0)]
    public void FixedCallableArgument(string type,string args,int errors)
    {
        var code="---@class Box<T>\n---@overload fun(x:T):self\n---@type "+type+"\nlocal b\nlocal result=b"+args;
        var model=SemanticModel.Analyze(code,analyzerConfig:new AnalyzerConfig());
        Assert.Equal(type,model.FindSymbol("result").Type.DisplayName);
        var issues=model.Diagnostics.Where(d=>d.Code=="param-type-mismatch").ToArray();
        Assert.Equal(errors,issues.Length);
        if (errors>0) Assert.Equal(code.LastIndexOf('(')+1,issues[0].Range.Start);
    }

    [Theory]
    [InlineData("Base<number>&Base<integer>","number",true)]
    [InlineData("Base<integer>&Base<number>","number",true)]
    [InlineData("Base<string>&Base<unknown>","string",true)]
    [InlineData("Base<boolean>&Base<true>","true",true)]
    [InlineData("Left&Right","never",false)]
    [InlineData("Right&Left","never",false)]
    [InlineData("Left&Other","never",true)]
    [InlineData("Base<string>&Base<number>","never",true)]
    [InlineData("Base<string>&Base<any>","string",true)]
    [InlineData("Base<string|integer>&Base<integer>","integer",true)]
    [InlineData("Base<integer>&Base<42>","42",true)]
    public void IntersectionMemberIdentity(string type,string expected,bool shared) =>
        CheckMemberIdentity(type,expected,shared);

    [Theory]
    [InlineData("Left|Right","string | integer",false)]
    [InlineData("Right|Left","integer | string",false)]
    [InlineData("Left|Other","string | number",true)]
    [InlineData("Base<string>|Base<number>","string | number",true)]
    [InlineData("Left|nil","string",true)]
    [InlineData("Left?","string",true)]
    public void UnionMemberIdentity(string type,string expected,bool shared) =>
        CheckMemberIdentity(type,expected,shared);

    [Theory]
    [InlineData("{left:string}&{right:integer}","left","string","right")]
    [InlineData("{left:string}&{right:integer}","right","integer","left")]
    [InlineData("Child&Side","value","boolean","extra")]
    [InlineData("Diamond&Side","value","string","extra")]
    [InlineData("Side&Child","extra","integer","value")]
    public void IntersectionUniqueField(string type,string key,string expected,string taken)
    {
        var ws = new Workspace(["/proj"]);
        var defs = ws.AddFile("/proj/types.lua","---@class Root<T>\n---@field value T\nlocal R={}\n---@class Child: Root<string>\n---@field value boolean\nlocal C={}\n---@class A: Root<string>\nlocal A={}\n---@class B: Root<string>\nlocal B={}\n---@class Diamond: A, B\nlocal D={}\n---@class Side\n---@field extra integer\nlocal S={}");
        var use = ws.AddFile("/proj/use.lua",$"---@type {type}\nlocal obj\nlocal result=obj.{key}");
        ws.Analyze();
        var service = new LanguageService(ws);
        var pos = use.Text.LastIndexOf(key,StringComparison.Ordinal);
        Assert.Equal(expected,use.Model.FindSymbol("result").Type.DisplayName);
        Assert.Equal(expected,Assert.Single(service.CompleteInText(use.Text[..pos],pos),i=>i.Label==key).Detail);
        var owner = type.StartsWith('{') ? use : defs;
        var declaration = service.GotoDefinition(use.Path,pos);
        Assert.Equal(owner.Path,declaration?.FilePath);
        Assert.Equal(owner.Text.IndexOf(expected=="boolean" ? "value boolean" : key,StringComparison.Ordinal),declaration.Range.Start);
        Assert.Equal(2,service.FindReferences(owner.Path,declaration.Range.Start).Count);
        Assert.Null(service.Rename(use.Path,pos,taken));
        Assert.Equal(2,service.Rename(use.Path,pos,"updated").Changes.Values.Sum(edits=>edits.Count));
    }

    [Theory]
    [InlineData("(fun<T: string>(x:T):T) | fun(x:integer):integer","1","integer","nil")]
    [InlineData("GenericStr | FnA","1","integer","nil")]
    [InlineData("FnA | FnB","1","integer | boolean","nil")]
    [InlineData("FnB | FnA","1","boolean | integer","nil")]
    [InlineData("FnA | Text","'x'","string","number")]
    [InlineData("Text | FnA","1","integer","nil")]
    [InlineData("FnA | Pair","1","integer | string","nil | boolean")]
    [InlineData("Pair | FnA","1","string | integer","boolean | nil")]
    public void UnionCallable(string type,string arg,string first,string second)
    {
        var defs="---@alias FnA fun(x:integer):integer\n---@alias FnB fun(y:integer):boolean\n---@alias GenericStr<T:string> fun(x:T):T\n---@alias Text fun(x:string):string,number\n---@alias Pair fun(x:integer):string,boolean\n";
        var source=$"---@type {type}\nlocal run\nlocal a,b=run({arg})";
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/types.lua",defs);
        var file=ws.AddFile("/proj/main.lua",source);
        ws.Analyze();
        foreach(var m in new[]{SemanticModel.Analyze(defs+source),file.Model})
        {
            Assert.Equal(first,m.FindSymbol("a").Type.DisplayName);
            Assert.Equal(second,m.FindSymbol("b").Type.DisplayName);
        }
    }

    [Theory]
    [InlineData("pcall(run,1)","integer | boolean | string","number?", "integer | boolean")]
    [InlineData("xpcall(run,handler,1)","integer | boolean | number","number?", "integer | boolean")]
    [InlineData("pcall(run,'s')","boolean | string","integer?", "boolean")]
    [InlineData("xpcall(run,handler,'s')","boolean | number","integer?", "boolean")]
    public void ProtectedUnionCallable(string call,string first,string second,string success)
    {
        var code="---@alias A fun(x:integer):integer,number\n---@alias B fun(x:integer):boolean,number\n---@alias C fun(x:string):boolean,integer\n---@type A|B|C\nlocal run\n---@type fun(err:any):number\nlocal handler\nlocal ok,a,b="+call+"\nif ok then local value=a else local failure=a end";
        var m=SemanticModel.Analyze(code,analyzerConfig:new AnalyzerConfig());
        Assert.Equal(first,m.FindSymbol("a").Type.DisplayName);
        Assert.Equal(second,m.FindSymbol("b").Type.DisplayName);
        string ReadAt(int offset) => m.InferExpression(m.SyntaxTree.Root.Descendants().Single(n =>
            n.SyntaxKind == LuaAnalyzer.Parser.LuaSyntaxKind.NameExpr && n.Start == offset)).DisplayName;
        Assert.Equal(success,ReadAt(code.IndexOf("a else",StringComparison.Ordinal)));
        Assert.Equal(call.StartsWith("xpcall",StringComparison.Ordinal) ? "number" : "string",ReadAt(code.LastIndexOf("a end",StringComparison.Ordinal)));
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "param-type-mismatch" or "missing-parameter");
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void NestedExportRefresh(bool redirect,bool move)
    {
        var ws=new Workspace(["/proj"]);
        var use=ws.AddFile("/proj/use.lua","local m=require('bridge')\nlocal result=m.api.data.title");
        var bridge=ws.AddFile("/proj/bridge.lua","return require('first')");
        const string source="local M={api={data={}}}\nM.api.data.title=1\nlocal copy=M.api.data.title\nreturn M";
        var first=ws.AddFile("/proj/first.lua",source);
        var other=ws.AddFile("/proj/other.lua",source);
        var service=new LanguageService(ws);
        void Verify(string path,string text)
        {
            ws.Analyze();
            var pos=use.Text.IndexOf("title",StringComparison.Ordinal);
            Assert.Equal("integer",use.Model.FindSymbol("result").Type.DisplayName);
            var loc=service.GotoDefinition(use.Path,pos);
            Assert.Equal(path,loc?.FilePath);
            Assert.Equal(text.IndexOf("title",StringComparison.Ordinal),loc.Range.Start);
            Assert.Equal(3,service.FindReferences(use.Path,pos).Count);
            var changes=service.Rename(use.Path,pos,"caption").Changes;
            Assert.Equal(2,changes.Count);
            Assert.Equal(2,changes[path].Count);
            Assert.Single(changes[use.Path]);
        }
        Verify(first.Path,source);
        var target=redirect ? other : first;
        var replacement=move ? "-- shifted\n"+source : source;
        ws.AddFile(target.Path,replacement);
        if(redirect) ws.AddFile(bridge.Path,"return require('other')");
        Verify(target.Path,replacement);
    }

    [Theory]
    [InlineData("if flag then return {title=1} end return {title='s'}","integer | string",3)]
    [InlineData("if flag then return {title=1} else return {title=2} end","integer",3)]
    [InlineData("local A={title=1} local B={title=false} if flag then return A end return B","integer | false",3)]
    [InlineData("local A={title=1} if flag then return A end return A","integer",2)]
    [InlineData("local A={title=1} if flag then return A end A.title='s' return A","integer | string",3)]
    public void ConditionalExport(string source,string expected,int count)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua",source);
        ws.AddFile("/proj/bridge.lua","return require('api')");
        var use=ws.AddFile("/proj/use.lua","local m=require('bridge')\nlocal y=m.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal(expected,use.Model.FindSymbol("y").Type.DisplayName);
        Assert.Equal(expected,service.Hover(use.Path,pos).Type.DisplayName);
        Assert.Equal(count,service.FindReferences(use.Path,pos).Count);
        if(source.Contains("return A end") && source.EndsWith("return A"))
            Assert.Equal(count,service.Rename(use.Path,pos,"caption").Changes.Values.Sum(v=>v.Count));
        else
        {
            Assert.Null(service.Rename(use.Path,pos,"caption"));
            Assert.Null(service.Rename(api.Path,source.IndexOf("title",StringComparison.Ordinal),"caption"));
        }
    }

    [Theory]
    [InlineData("if false then return 'bad' end return 1","integer")]
    [InlineData("if true then return 1 end return 'bad'","integer")]
    [InlineData("while {} do return 1 end return 'bad'","integer")]
    [InlineData("if nil then return 1 else return 'ok' end","string")]
    [InlineData("goto skip do return 'bad' end ::skip:: return 1","integer")]
    [InlineData("local function f() return false end if flag then return 1 end return 'ok'","integer | string")]
    [InlineData("if (false) then return 'bad' end return 1","integer")]
    [InlineData("if 0 then return 1 end return 'bad'","integer")]
    [InlineData("if '' then return 1 end return 'bad'","integer")]
    [InlineData("while {1} do return 1 end return 'bad'","integer")]
    [InlineData("if not false then return 1 end return 'bad'","integer")]
    [InlineData("if not not nil then return 1 end return 'ok'","string")]
    public void ReachableExports(string code,string expected)
    {
        var ws=new Workspace(["/proj"]);
        var file=ws.AddFile("/proj/api.lua",code);
        ws.Analyze();
        Assert.Equal(expected,file.ExportType.DisplayName);
    }

    [Theory]
    [InlineData("local M={} local A=M A.title=1 return M")]
    [InlineData("local M={} local A=M M.title=1 return A")]
    [InlineData("local M={} local A=M local B=A B.title=1 return A")]
    [InlineData("local M={} local A A=M A.title=1 return M")]
    [InlineData("local M={} local A=M A.title=1 A={} A.title='other' return M")]
    [InlineData("local M={} local A=M A.title=1 M={} M.title='other' return A")]
    [InlineData("local M={} local A=M A.title=1 do local A={} A.title='other' end return M")]
    public void ExportAliasIdentity(string source)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua",source);
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal result=m.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("title",StringComparison.Ordinal);
        var start=source.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal("integer",use.Model.FindSymbol("result").Type.DisplayName);
        Assert.Equal(start,service.GotoDefinition(use.Path,pos)?.Range.Start);
        Assert.Equal(2,service.FindReferences(api.Path,start).Count);
        var edits=service.Rename(use.Path,pos,"caption").Changes;
        Assert.Equal(start,Assert.Single(edits[api.Path]).Range.Start);
        Assert.Single(edits[use.Path]);
    }

    [Theory]
    [InlineData("if flag then M.title='s' end","integer | string")]
    [InlineData("if flag then M.title='s' else M.title=false end","string | false")]
    [InlineData("if flag then M.title='s' end M.title=false","false")]
    [InlineData("if false then M.title='s' end","integer")]
    [InlineData("if flag then A.title='s' else M.title=false end","string | false")]
    [InlineData("if flag then A.title='s' return M end M.title=false","string | false")]
    public void ExportBranchWrite(string body,string expected)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua","local M={title=1} local A=M "+body+" return M");
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal result=m.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        int pos=use.Text.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal(expected,use.Model.FindSymbol("result").Type.DisplayName);
        Assert.Equal(expected,service.Hover(use.Path,pos).Type.DisplayName);
        Assert.Equal(api.Text.IndexOf("title",StringComparison.Ordinal),service.GotoDefinition(use.Path,pos)?.Range.Start);
    }

    [Theory]
    [InlineData("if flag then M.api.data.title='s' end","integer | string")]
    [InlineData("if flag then A.title='s' else A.title=false end","string | false")]
    [InlineData("if false then A.title='bad' end","integer")]
    [InlineData("if flag then A.title='s' end A.title=false","false")]
    [InlineData("A.title='s' A={} A.title=false","string")]
    [InlineData("if flag then A.title='s' return M end A.title=false","string | false")]
    public void NestedBranchExport(string body,string expected)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua","local M={api={data={title=1}},other={title=2}} local A=M.api.data "+body+" return M");
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal result=m.api.data.title\nlocal other=m.other.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal(expected,use.Model.FindSymbol("result").Type.DisplayName);
        Assert.Equal("integer",use.Model.FindSymbol("other").Type.DisplayName);
        Assert.Equal(expected,service.Hover(use.Path,pos).Type.DisplayName);
        Assert.Equal(api.Text.IndexOf("title",StringComparison.Ordinal),service.GotoDefinition(use.Path,pos)?.Range.Start);
    }

    [Theory]
    [InlineData("local A=M.api.data A.title=1 local copy=A.title")]
    [InlineData("local A=M.api local B=A.data B.title=1 local copy=B.title")]
    [InlineData("local A=M.api A.data.title=1 local copy=A.data.title")]
    [InlineData("local A=M.api.data A['title']=1 local copy=A.title A={} A.title=false")]
    [InlineData("local A=M.api.data A.title=1 local copy=M.api.data.title")]
    public void NestedAliasExport(string body)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua","local M={api={data={}},other={title=false}} "+body+" return M");
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal result=m.api.data.title\nlocal other=m.other.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("title",StringComparison.Ordinal);
        var start=api.Text.IndexOf(body,StringComparison.Ordinal)+body.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal("integer",use.Model.FindSymbol("result").Type.DisplayName);
        Assert.Equal(start,service.GotoDefinition(use.Path,pos)?.Range.Start);
        Assert.Equal(3,service.FindReferences(api.Path,start).Count);
        var edits=service.Rename(use.Path,pos,"caption").Changes;
        Assert.Equal(new[]{start,api.Text.IndexOf("title",start+5,StringComparison.Ordinal)},edits[api.Path].Select(e=>e.Range.Start).Order().ToArray());
        Assert.Equal(pos,Assert.Single(edits[use.Path]).Range.Start);
    }

    [Theory]
    [InlineData("local M={api={data={}}} local A=M.api.data A.title=1 M.api.data={title='new'} local old=A.title return M")]
    [InlineData("local M={api={data={title=1}}} local A=M.api.data M.api.data={title='new'} A.title=false return M")]
    [InlineData("local M={api={data={}}} M.api.data.title=1 M.api.data={title='new'} return M")]
    [InlineData("local M={api={data={title=1}}} local old=M.api.data.title M.api={data={title='new'}} return M")]
    public void DetachedExportAlias(string source)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua",source);
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal result=m.api.data.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal("string",use.Model.FindSymbol("result").Type.DisplayName);
        var start=source.IndexOf("title='new'",StringComparison.Ordinal);
        Assert.Equal(start,service.GotoDefinition(use.Path,pos)?.Range.Start);
        Assert.Equal(start,Assert.Single(service.Rename(use.Path,pos,"caption").Changes[api.Path]).Range.Start);
    }

    [Theory]
    [InlineData("local S={title=1} local M={a=S,b=S} return M")]
    [InlineData("local S={} local M={a=S,b=S} S.title=1 return M")]
    [InlineData("local S={} local M={} M.a=S M.b=S M.a.title=1 return M")]
    [InlineData("local M={a={}} M.b=M.a M.b.title=1 return M")]
    [InlineData("local M={a={title=1}} M.b=M.a return M")]
    [InlineData("local S={} S.title=1 return {a=S,b=S}")]
    [InlineData("local S={title=1} local M={a=S,b=S} S.title=2 return M",4)]
    [InlineData("local S={} local M={a=S,b=S} S['title']=1 return M")]
    [InlineData("local S={} local M={a=S,b=S} S['\\x74itle']=1 return M")]
    [InlineData("local S={} local M={a=S,b=S} rawset(S,'title',1) return M")]
    [InlineData("local S={} local M={a=S,b=S} rawset(S,[=[title]=],1) return M")]
    [InlineData("local S={} local M={a=S,b=S} S[ [=[title]=] ]=1 return M")]
    public void SharedExportPaths(string source,int references=3)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua",source);
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal x=m.a.title\nlocal y=m.b.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var start=source.IndexOf("title",StringComparison.Ordinal);
        if (start < 0) start=source.IndexOf("\\x74",StringComparison.Ordinal);
        foreach(var name in new[]{"x","y"}) Assert.Equal("integer",use.Model.FindSymbol(name).Type.DisplayName);
        foreach(var pos in new[]{use.Text.IndexOf("title",StringComparison.Ordinal),use.Text.LastIndexOf("title",StringComparison.Ordinal)})
        {
            Assert.Equal(start,service.GotoDefinition(use.Path,pos)?.Range.Start);
            Assert.Equal(references,service.FindReferences(use.Path,pos).Count);
            var edits=service.Rename(use.Path,pos,"caption").Changes;
            Assert.Equal(references-2,edits[api.Path].Count);
            Assert.Equal(start,edits[api.Path].Min(e=>e.Range.Start));
            Assert.Equal(2,edits[use.Path].Count);
        }
    }

    [Theory]
    [InlineData("local S={data={title=1}} local M={a=S,b=S} return M")]
    [InlineData("local S={data={}} local M={a=S,b=S} S.data.title=1 return M")]
    [InlineData("local T={title=1} local S={data=T} local M={a=S,b=S} return M")]
    [InlineData("local T={} local S={data=T} local M={a=S,b=S} T.title=1 return M")]
    public void SharedDescendantExport(string source)
    {
        var ws=new Workspace(["/proj"]);
        var def=ws.AddFile("/proj/api.lua",source);
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal x=m.a.data.title\nlocal y=m.b.data.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        int start=source.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal("integer",use.Model.FindSymbol("x").Type.DisplayName);
        Assert.Equal("integer",use.Model.FindSymbol("y").Type.DisplayName);
        Assert.Equal(3,service.FindReferences(def.Path,start).Count);
        var changes=service.Rename(def.Path,start,"caption").Changes;
        Assert.Equal(2,changes[use.Path].Count);
        Assert.Equal(start,Assert.Single(changes[def.Path]).Range.Start);
    }

    [Theory]
    [InlineData("local R if flag then R=A else R=B end return R",false)]
    [InlineData("local R=A if flag then R=B end return R",false)]
    [InlineData("local R if flag then R=A else R=B end local S=R return S",false)]
    [InlineData("local R if flag then R=A else R=B end return R",true)]
    [InlineData("local R=A if flag then R=B end return R",true)]
    public void ConditionalTableAlias(string body,bool equal)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua","local A={title=1} local B={title="+(equal?"2":"'s'")+"} "+body);
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal result=m.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("title",StringComparison.Ordinal);
        var expected=equal ? new[]{"integer"} : new[]{"integer","string"};
        Assert.Equal(expected,use.Model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
        var refs=service.FindReferences(use.Path,pos);
        Assert.Equal(3,refs.Count);
        Assert.Equal(2,refs.Count(r=>r.FilePath==api.Path));
        Assert.Null(service.Rename(use.Path,pos,"caption"));
        Assert.Null(service.Rename(api.Path,api.Text.IndexOf("title",StringComparison.Ordinal),"caption"));
    }

    [Theory]
    [InlineData("local R if flag then R={title=1} else R={title='s'} end return R",2)]
    [InlineData("local R={title=1} if flag then R={title='s'} end return R",2)]
    [InlineData("local R if a then R={title=1} elseif b then R={title='s'} else R={title=2} end return R",3)]
    [InlineData("local A={} local B={} A.title=1 B.title='s' local R=A if flag then R=B end return R",2)]
    [InlineData("local A={title=1} local B={title='s'} local R=A if flag then R=B end R=A return R",1)]
    [InlineData("local A={title=1} local B={title='s'} local R=A if flag then R=B end local T=R R=B return T",2)]
    [InlineData("local A={title=1} local B={title='s'} local R=A local function choose() if flag then R=B end end choose() return R",2)]
    [InlineData("local A={title=1} local B={title='s'} local R=A if flag then R=B end local function reset() R=A end reset() return R",1)]
    public void ConditionalAllocation(string source,int declarations)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua",source);
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal result=m.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal(declarations==1 ? "integer" : "integer | string",use.Model.FindSymbol("result").Type.DisplayName);
        Assert.Equal(declarations,service.FindReferences(use.Path,pos).Count(r=>r.FilePath==api.Path));
        if(declarations==1) Assert.Single(service.Rename(use.Path,pos,"caption").Changes[api.Path]);
        else Assert.Null(service.Rename(use.Path,pos,"caption"));
    }

    [Theory]
    [InlineData("R.title=false","false")]
    [InlineData("local S=R S.title=false","false")]
    [InlineData("R.title=false R.title=2","integer")]
    [InlineData("R['title']=false","false")]
    [InlineData("local S=R if other then local k=1 end S.title=false","false")]
    [InlineData("R.title=false if other then local k=1 end","false")]
    public void ConditionalAliasWrite(string write,string expected)
    {
        var ws=new Workspace(["/proj"]);
        var source="local A={title=1} local B={title='s'} local R=A if flag then R=B end "+write+" return R";
        var api=ws.AddFile("/proj/api.lua",source);
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal result=m.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal(expected,use.Model.FindSymbol("result").Type.DisplayName);
        Assert.Equal(expected,service.Hover(use.Path,pos).Type.DisplayName);
        Assert.Equal(source.Split("title").Length-1,service.FindReferences(use.Path,pos).Count(r=>r.FilePath==api.Path));
        Assert.Null(service.Rename(use.Path,pos,"caption"));
    }

    [Theory]
    [InlineData("if other then R.title=false end","false,integer,string")]
    [InlineData("if other then R.title=false else R.title=2 end","false,integer")]
    [InlineData("local S=R if other then S.title=false end","false,integer,string")]
    [InlineData("if other then R.title=false end R.title=2","integer")]
    [InlineData("if other then R.title=false else R.title='x' end","false,string")]
    public void BranchAliasMutation(string write,string expected)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua","local A={title=1} local B={title='s'} local R=A if flag then R=B end "+write+" return R");
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal result=m.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal(expected.Split(','),use.Model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
        Assert.Equal(expected.Split(','),service.Hover(use.Path,pos).Type.DisplayName.Split(" | ").Order().ToArray());
        Assert.Equal(api.Text.Split("title").Length-1,service.FindReferences(use.Path,pos).Count(r=>r.FilePath==api.Path));
        Assert.Null(service.Rename(use.Path,pos,"caption"));
    }

    [Theory]
    [InlineData("R.data.title=false","false")]
    [InlineData("if more then R.data.title=false end","false,integer,string")]
    [InlineData("if more then R.data.title=false else R.data.title=3 end","false,integer")]
    [InlineData("local S=R if more then S['data'].title=false end","false,integer,string")]
    public void NestedConditionalMutation(string write,string expected)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua","local A={data={title=1}} local B={data={title='s'}} local R=A if flag then R=B end "+write+" return R");
        var use=ws.AddFile("/proj/use.lua","local m=require('api')\nlocal result=m.data.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal(expected.Split(','),use.Model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
        Assert.Equal(expected.Split(','),service.Hover(use.Path,pos).Type.DisplayName.Split(" | ").Order().ToArray());
        Assert.Equal(api.Text.Split("title").Length-1,service.FindReferences(use.Path,pos).Count(r=>r.FilePath==api.Path));
        Assert.Null(service.Rename(use.Path,pos,"caption"));
    }

    [Theory]
    [InlineData("R.title=false","false","false")]
    [InlineData("if other then R.title=false end","false,integer","false,string")]
    [InlineData("local S=R if other then S.title=false end","false,integer","false,string")]
    [InlineData("local function change() if other then R.title=false end end change()","false,integer","false,string")]
    [InlineData("local function change() R.title=false end change()","false","false")]
    public void CorrelatedAliasFields(string write,string left,string right)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua","local A={kind=1,title=1} local B={kind='b',title='s'} local R=A if flag then R=B end "+write+" return R");
        ws.Analyze();
        var branches=Assert.IsType<UnionType>(api.ExportType).Types.Cast<ObjectType>().ToArray();
        Assert.Equal(2,branches.Length);
        foreach(var (kind,expected) in new[]{("integer",left),("string",right)})
        {
            var branch=Assert.Single(branches,t=>t.Fields.Single(f=>f.Name=="kind").ValueType.DisplayName==kind);
            Assert.Equal(expected.Split(','),branch.Fields.Single(f=>f.Name=="title").ValueType.DisplayName.Split(" | ").Order().ToArray());
        }
    }

    [Theory]
    [InlineData("R.title=false", "A", "false,integer")]
    [InlineData("R.title=false", "B", "false,string")]
    [InlineData("local S=A if other then S=B end S.title=false", "R", "false,integer,string")]
    [InlineData("local S=A if other then S=C end S.title=false", "R", "false,integer,string")]
    [InlineData("local S=R R=A S.title=false", "R", "false,integer")]
    [InlineData("R.title=false R=R", "R", "false")]
    [InlineData("R.title=false", "C", "true")]
    [InlineData("R.title=false A.title=3", "A", "integer")]
    public void ConditionalSourceWrite(string write,string result,string expected)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/api.lua", "local A={title=1} local B={title='s'} local C={title=true} local R=A if flag then R=B end "+write+" return "+result);
        var use=ws.AddFile("/proj/use.lua","local m=require('api') local value=m.title");
        ws.Analyze();
        Assert.Equal(expected.Split(','),use.Model.FindSymbol("value").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("local k='title' R[k]=false","false","string")]
    [InlineData("local k='title' if other then k='extra' end R[k]=false","false,integer","false,string")]
    [InlineData("local k='title' if other then k='extra' end local S=R S[k]=false","false,integer","false,string")]
    [InlineData("local k='extra' R[k]=false","integer","false")]
    public void ConditionalDynamicWrite(string write,string title,string extra)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua","local A={kind=1,title=1,extra='a'} local B={kind='b',title='s',extra=2} local R=A if flag then R=B end "+write+" return R");
        ws.Analyze();
        var branches=Assert.IsType<UnionType>(api.ExportType).Types.Cast<ObjectType>().ToArray();
        Assert.Equal(2,branches.Length);
        foreach(var obj in branches)
        {
            string Field(string key)=>obj.Fields.Single(f=>f.Name==key).ValueType.DisplayName;
            var kind=Field("kind");
            Assert.Contains(kind,new[]{"integer","string"});
            Assert.Equal(title.Replace("integer",kind).Split(','),Field("title").Split(" | ").Order().ToArray());
            Assert.Equal(extra.Replace("string",kind=="integer"?"string":"integer").Split(','),Field("extra").Split(" | ").Order().ToArray());
        }
    }

    [Theory]
    [InlineData("if other then R.title=1 end",true,"integer?")]
    [InlineData("if other then R.title=1 else R.title=2 end",false,"integer")]
    [InlineData("local S=R if other then S.title=1 end",true,"integer?")]
    [InlineData("R.title=1 if other then R.title=nil end",true,"integer?")]
    [InlineData("R.title=1 R.title=nil",false,null)]
    [InlineData("R.title=1 R.title=nil R.title='new'",false,"string")]
    [InlineData("if false then R.title=1 end",false,null)]
    public void ConditionalFieldLifetime(string write,bool optional,string expected)
    {
        var ws=new Workspace(["/proj"]);
        var api=ws.AddFile("/proj/api.lua","local A={kind=1} local B={kind='b'} local R=A if flag then R=B end "+write+" return R");
        ws.Analyze();
        var branches=Assert.IsType<UnionType>(api.ExportType).Types.Cast<ObjectType>().ToArray();
        Assert.Equal(2,branches.Length);
        foreach(var obj in branches)
        {
            var field=obj.Fields.SingleOrDefault(f=>f.Name=="title");
            if(expected==null) { Assert.Null(field); continue; }
            Assert.NotNull(field);
            Assert.Equal(optional,field.Optional);
            if (expected == "integer?")
                Assert.Equal(new[]{"integer","nil"},Assert.IsType<UnionType>(field.ValueType).Types.Select(t=>t.DisplayName).Order().ToArray());
            else Assert.Equal(expected,field.ValueType.DisplayName);
        }
    }

    [Theory]
    [InlineData("", "integer,string")]
    [InlineData("rawset(R,'title',false)", "false")]
    [InlineData("local S=R rawset(S,'title',false)", "false")]
    [InlineData("if other then rawset(R,'title',false) end", "false,integer,string")]
    [InlineData("local k='title' rawset(R,k,false)", "false")]
    [InlineData("local k='title' if other then k='extra' end rawset(R,k,false)", "false,integer,string")]
    [InlineData("local function rawset() end rawset(R,'title',false)", "integer,string")]
    public void ConditionalRawAccess(string write,string expected)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/api.lua","local A={kind=1,title=1} local B={kind='b',title='s'} local R=A if flag then R=B end "+write+" return R");
        var use=ws.AddFile("/proj/use.lua","local m=require('api') local direct=m.title local result=rawget(m,'title')");
        ws.Analyze();
        foreach(var name in new[]{"direct","result"})
            Assert.Equal(expected.Split(','),use.Model.FindSymbol(name).Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("R.data={title=false}","false")]
    [InlineData("local S=R S.data={title=false}","false")]
    [InlineData("if other then R.data={title=false} end","false,integer,string")]
    [InlineData("rawset(R.data,'title',false)","false")]
    [InlineData("local old=R.data R.data={title=false} old.title=3","false")]
    public void ConditionalChildReplacement(string write,string expected)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/api.lua","local A={data={title=1}} local B={data={title='s'}} local R=A if flag then R=B end "+write+" return R");
        var use=ws.AddFile("/proj/use.lua","local m=require('api') local result=m.data.title");
        ws.Analyze();
        Assert.Equal(expected.Split(','),use.Model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("local function f(x) x.title=false end f(R)","false")]
    [InlineData("local function f(x) x.title=false end f((R))","false")]
    [InlineData("local function f(x) rawset(x,'title',false) end f(R)","false")]
    [InlineData("local function f(x) if other then x.title=false end end f(R)","false,integer,string")]
    [InlineData("local function f(x) x={} x.title=false end f(R)","integer,string")]
    [InlineData("local function f(x) return x end local S=f(R) S.title=false","false")]
    [InlineData("local function f() return R end local S=f() S.title=false","false")]
    [InlineData("local function f(x) return function() x.title=false end end local g=f(R) g()","false")]
    [InlineData("local function f(x) return x end local function g(x) return f(x) end local S=g(R) S.title=false","false")]
    [InlineData("local function f(x) return 1,x end local _,S=f(R) S.title=false","false")]
    [InlineData("local function f(x) return x,x end local S,T=f(R) T.title=false","false")]
    [InlineData("local function f(x) return x end local S=(f(R)) S.title=false","false")]
    [InlineData("local function f(x) if other then return x end return x end local S=f(R) S.title=false","false")]
    [InlineData("local function f(x) return x end local S=f(R) local T=f(A) S.title=false","false")]
    [InlineData("local function f(x) return x end local function g(x) return (f(x)) end local S=g(R) S.title=false","false")]
    [InlineData("local function f(x) return 1,x end local function g(x) return 2,f(x) end local a,b,S=g(R) S.title=false","false")]
    [InlineData("local function f(x) return x end local function g(x) return (f(x)),1 end local S=g(R) S.title=false","false")]
    [InlineData("local function f(x) return x end local function g(x) return 1,(f(x)) end local a,S=g(R) S.title=false","false")]
    public void ConditionalCallFlow(string body,string expected)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/api.lua","local A={title=1} local B={title='s'} local R=A if flag then R=B end "+body+" return R");
        var use=ws.AddFile("/proj/use.lua","local m=require('api') local result=m.title");
        ws.Analyze();
        Assert.Equal(expected.Split(','),use.Model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("if flag then return A end return B")]
    [InlineData("if flag then return B else return A end")]
    [InlineData("local R=A if flag then R=B end return R")]
    [InlineData("if flag then return A end if other then return B end return A")]
    public void ConditionalFunctionPaths(string body)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/api.lua","local A={kind=1,title=1} local B={kind='b',title='s'} local function choose() "+body+" end local R=choose() R.title=false return R");
        var use=ws.AddFile("/proj/use.lua","local m=require('api') local result=m.title local kind=m.kind");
        ws.Analyze();
        Assert.Equal("false",use.Model.FindSymbol("result").Type.DisplayName);
        Assert.Equal(new[]{"integer","string"},use.Model.FindSymbol("kind").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("return function(x) x.title=false end","f(R)","false")]
    [InlineData("return function(x) if other then x.title=false end end","f(R)","false,integer,string")]
    [InlineData("return function(x) rawset(x,'title',false) end","f(R)","false")]
    [InlineData("return function(x) x={} x.title=false end","f(R)","integer,string")]
    [InlineData("return function(x) return x end","local S=f(R) S.title=false","false")]
    [InlineData("return function(x) return 1,x end","local _,S=f(R) S.title=false","false")]
    [InlineData("return {set=function(x) x.title=false end}","f.set(R)","false")]
    [InlineData("return function(x) return x end","local S=f((R)) S.title=false","false")]
    [InlineData("if flag then return function(x) x.title=false end else return function(x) x.title=true end end","f(R)","false,true")]
    [InlineData("if flag then return function(x) x.title=false end end return function(x) x.title=true end","f(R)","false,true")]
    [InlineData("if true then return function(x) x.title=false end end return function(x) x.title=true end","f(R)","false")]
    [InlineData("if flag then return {set=function(x) x.title=false end} else return {set=function(x) x.title=true end} end","f.set(R)","false,true")]
    [InlineData("local function id(x) return x end if flag then return id else return id end","local s=f(R) s.title=false","false")]
    [InlineData("if flag then return function(x) return 1,x end else return function(x) return 2,x end end","local _,s=f(R) s.title=false","false")]
    [InlineData("if false then return function(x) x.title=false end elseif other then return function(x) x.title=true end else return function(x) x.title=true end end","f(R)","true")]
    [InlineData("if flag then return function(x) x.title=false end else return function(x) end end","f(R)","false,integer,string")]
    [InlineData("local m={} if flag then function m.set(x) x.title=true end return m end function m.set(x) x.title=false end return m","f.set(R)","false,true")]
    public void ImportedCandidateFlow(string module,string call,string expected)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/lib.lua",module);
        ws.AddFile("/proj/api.lua","local f=require('lib') local A={title=1} local B={title='s'} local R=A if flag then R=B end "+call+" return R");
        var use=ws.AddFile("/proj/use.lua","local m=require('api') local result=m.title");
        ws.Analyze();
        Assert.Equal(expected.Split(','),use.Model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData(false,false,false)]
    [InlineData(false,true,false)]
    [InlineData(true,false,false)]
    [InlineData(true,true,false)]
    [InlineData(false,false,true)]
    [InlineData(true,false,true)]
    [InlineData(false,true,true)]
    [InlineData(true,true,true)]
    public void CandidateFactoryIsolation(bool imported,bool split,bool second)
    {
        var ws=new Workspace(["/proj"]);
        var factory="function() local A={kind=1,title=1} local B={kind='b',title='s'} "+(split?"if flag then return A end return B":"local R=A if flag then R=B end return R")+" end";
        if(imported) ws.AddFile("/proj/lib.lua","return "+factory);
        ws.AddFile("/proj/api.lua","local f="+(imported?"require('lib')":factory)+" local X=f() local Y=f() X.title=false return "+(second?"Y":"X"));
        var use=ws.AddFile("/proj/use.lua","local m=require('api') local result=m.title local kind=m.kind");
        ws.Analyze();
        Assert.Equal(second?new[]{"integer","string"}:new[]{"false"},use.Model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
        Assert.Equal(new[]{"integer","string"},use.Model.FindSymbol("kind").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("m.set()", "false")]
    [InlineData("local x=m.get() x.title=false", "false")]
    [InlineData("local x=m.get() local y=m.get() y.title=false", "false")]
    [InlineData("local x=m.get() x.title=false m.reset()", "integer")]
    [InlineData("m.set() m.reset()", "integer")]
    public void ImportedPrivateChoice(string action,string expected)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/lib.lua","local A={title=1} local B={title='s'} local R=A if flag then R=B end return {get=function() return R end,set=function() R.title=false end,reset=function() R={title=1} end}");
        ws.AddFile("/proj/api.lua","local m=require('lib') "+action+" local result=m.get() return result");
        var use=ws.AddFile("/proj/use.lua","local a=require('api') local value=a.title");
        ws.Analyze();
        Assert.Equal(expected,use.Model.FindSymbol("value").Type.DisplayName);
    }

    [Theory]
    [InlineData("Callable|string","value()")]
    [InlineData("Box<Callable>","value()")]
    [InlineData("Box<Callable|string>","value()")]
    [InlineData("{run:Callable|string}","value.run()")]
    [InlineData("{run:Box<Callable>}","value.run()")]
    public void CallableSelfProjection(string type,string call)
    {
        var model=SemanticModel.Analyze("---@class Callable\n---@overload fun():self\nlocal C={}\n---@alias Box<T> T\n---@type "+type+"\nlocal value\nlocal result="+call);
        Assert.Equal("Callable",model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("U: string","integer","1","string")]
    [InlineData("U = string","integer","1","string")]
    [InlineData("U = boolean","U","1","integer")]
    [InlineData("U: number","integer","1","number")]
    public void HigherOrderCallableFallback(string generic,string param,string arg,string expected)
    {
        var model=SemanticModel.Analyze("---@generic T, R\n---@param f fun(...: T...): R\n---@param ... T...\n---@return R\nlocal function apply(f,...) return f(...) end\n---@generic "+generic+"\n---@param n "+param+"\n---@return U\nlocal function cb(n) end\nlocal result=apply(cb,"+arg+")");
        Assert.Equal(expected,model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("produce", "boolean,integer,string")]
    [InlineData("wrap,produce", "boolean,boolean,integer,string")]
    [InlineData("wrap,wrap,produce", "boolean,boolean,boolean,integer,string")]
    [InlineData("take,1", "boolean,integer")]
    [InlineData("take,box.missing", "boolean,integer")]
    [InlineData("function() return 1,'s' end", "boolean,integer,string")]
    [InlineData("function(x) return x,'s' end,1", "boolean,integer,string")]
    [InlineData("function() return false,1 end", "boolean,false,integer")]
    [InlineData("function() return 1 end", "boolean,integer,nil")]
    [InlineData("function() if flag then return 1,'s' end return 2 end", "boolean,integer,string | nil")]
    [InlineData("function() if flag then return 1,'s' else return 2,'t' end end", "boolean,integer,string")]
    [InlineData("function() return produce() end", "boolean,integer,string")]
    [InlineData("function() return false,produce() end", "boolean,false,integer,string")]
    [InlineData("function() return (produce()) end", "boolean,integer,nil")]
    [InlineData("function() if false then return 'bad' end return 1 end", "boolean,integer")]
    [InlineData("function() if 0 then return 1 end return 'bad' end", "boolean,integer")]
    [InlineData("function() if flag then return 1 end end", "boolean,integer | nil")]
    [InlineData("function() goto done do return 'bad' end ::done:: return 1 end", "boolean,integer")]
    [InlineData("function() if flag then return 1 end error('bad') end", "boolean,integer")]
    public void HigherOrderReturnPack(string args,string expected)
    {
        var model=SemanticModel.Analyze("---@generic T, R\n---@param f fun(...: T...): R...\n---@param ... T...\n---@return boolean, R...\nlocal function wrap(f,...) return true,f(...) end\n---@return integer,string\nlocal function produce() return 1,'s' end\n---@param x integer\n---@return integer\nlocal function take(x) return x end\nlocal box={}\nlocal a,b,c,d,e=wrap("+args+")");
        var types=expected.Split(',');
        Assert.Equal(types,"abcde".Take(types.Length).Select(c=>model.FindSymbol(c.ToString()).Type.DisplayName).ToArray());
    }

    [Theory]
    [InlineData("1","integer",false)]
    [InlineData("'s'","string",false)]
    [InlineData("false","boolean",false)]
    [InlineData("1","integer",true)]
    [InlineData("'s'","string",true)]
    [InlineData("false","boolean",true)]
    public void ForwardedOverload(string arg,string expected,bool rest)
    {
        var wrapper=rest?"---@param f fun(...: A...): R\n---@param ... A...\n---@return R\nlocal function apply(f,...) return f(...) end":"---@param f fun(x:A):R\n---@param x A\n---@return R\nlocal function apply(f,x) return f(x) end";
        var model=SemanticModel.Analyze("---@generic A,R\n"+wrapper+"\n---@overload fun(x:integer):integer\n---@overload fun(x:string):string\n---@param x any\n---@return boolean\nlocal function run(x) end\nlocal result=apply(run,"+arg+")");
        Assert.Equal(expected,model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("fun(x:integer,y:number):number","source.missing","number,string")]
    [InlineData("fun(x:integer):integer","source.missing","string")]
    [InlineData("fun(x:string,y:number):number","source.missing","string")]
    [InlineData("fun(x:integer,y:number):number","'s'","string")]
    [InlineData("fun(x:integer,y:number):number","2.5","number")]
    [InlineData("fun(x:integer,y:number):number","false","unknown")]
    public void ForwardedTail(string overload,string arg,string expected)
    {
        var model=SemanticModel.Analyze("---@generic A,B,R\n---@param f fun(x:A,y:B):R\n---@param x A\n---@param y B\n---@return R\nlocal function apply(f,x,y) return f(x,y) end\n---@overload "+overload+"\n---@param x integer\n---@param y string\n---@return string\nlocal function run(x,y) end\n---@type table\nlocal source\nlocal result=apply(run,1,"+arg+")");
        Assert.Equal(expected.Split(','),model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("fun():integer","integer")]
    [InlineData("fun():unknown","unknown")]
    [InlineData("fun(x:integer):unknown","integer")]
    [InlineData("fun(x:string):unknown","string")]
    [InlineData("fun(x:boolean):unknown","boolean")]
    public void ForwardedCallbackShape(string type,string expected)
    {
        var model=SemanticModel.Analyze("---@generic A,R\n---@param f fun(x:A):R\n---@param x A\n---@return R\nlocal function apply(f,x) return f(x) end\n---@overload fun<T>(cb:fun():T):T\n---@overload fun<T>(cb:fun(x:integer):T):integer\n---@overload fun<T>(cb:fun(x:string):T):string\n---@param cb function\n---@return boolean\nlocal function run(cb) end\n---@type "+type+"\nlocal cb\nlocal result=apply(run,cb)");
        Assert.Equal(expected,model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("source.missing","string,unknown")]
    [InlineData("'text'","string")]
    [InlineData("1","unknown")]
    public void ForwardedUnknownReturn(string arg,string expected)
    {
        var model=SemanticModel.Analyze("---@generic A,R\n---@param f fun(x:A):R\n---@param x A\n---@return R\nlocal function apply(f,x) return f(x) end\n---@overload fun(x:integer):unknown\n---@param x string\n---@return string\nlocal function run(x) end\n---@type table\nlocal source\nlocal result=apply(run,"+arg+")");
        Assert.Equal(expected.Split(','),model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("false","unknown")]
    [InlineData("1","integer")]
    [InlineData("'text'","string")]
    [InlineData("source.missing","integer,string")]
    public void ForwardedUnionDomain(string arg,string expected)
    {
        var model=SemanticModel.Analyze("---@generic A,R\n---@param f fun(x:A):R\n---@param x A\n---@return R\nlocal function apply(f,x) return f(x) end\n---@alias NumFn fun(x:integer):integer\n---@alias StrFn fun(x:string):string\n---@type NumFn|StrFn\nlocal run\n---@type table\nlocal source\nlocal result=apply(run,"+arg+")");
        Assert.Equal(expected.Split(','),model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("if flag then return require('a') else return require('b') end","false,true")]
    [InlineData("if flag then return require('a') end return require('b')","false,true")]
    [InlineData("if false then return require('a') end return require('b')","true")]
    [InlineData("if flag then return require('a') else return require('a') end","false")]
    [InlineData("if flag then return require('a') else return function(x) x.title=true end end","false,true")]
    public void ConditionalModuleForwarding(string body,string expected)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/a.lua","return function(x) x.title=false end");
        ws.AddFile("/proj/b.lua","return function(x) x.title=true end");
        ws.AddFile("/proj/lib.lua",body);
        ws.AddFile("/proj/api.lua","local f=require('lib') local A={title=1} local B={title='s'} local R=A if flag then R=B end f(R) return R");
        var use=ws.AddFile("/proj/use.lua","local m=require('api') local result=m.title");
        ws.Analyze();
        Assert.Equal(expected.Split(','),use.Model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    private const string GenericBases = "---@class Parent<T>\n---@field value T\nlocal P={}\n---@class Mid<U>: Parent<U>\nlocal M={}\n---@class Left: Mid<string>\nlocal L={}\n---@class Right: Mid<integer>\nlocal R={}\n---@class Both: Left, Right\nlocal B={}\n---@class ArrayChild<V>: Parent<V[]>\nlocal A={}\n---@class Loop<T>: Loop<T[]>\nlocal C={}\n";

    [Theory]
    [InlineData("Left","string",true)]
    [InlineData("Left","integer",false)]
    [InlineData("Mid<integer>","integer",true)]
    [InlineData("Both","integer",true)]
    [InlineData("Both","string",true)]
    [InlineData("Both","boolean",false)]
    [InlineData("ArrayChild<string>","string[]",true)]
    [InlineData("Loop<integer>","integer",false)]
    public void GenericAncestorConstraint(string type,string argument,bool valid)
    {
        var model=SemanticModel.Analyze(GenericBases+"---@generic X: Parent<"+argument+">\n---@param x X\n---@return X\nlocal function keep(x) return x end\n---@type "+type+"\nlocal obj\nlocal result=keep(obj)");
        Assert.Equal(!valid,model.Diagnostics.Any(d=>d.Code=="generic-constraint-mismatch"));
    }

    [Theory]
    [InlineData("Left","string")]
    [InlineData("Mid<integer>","integer")]
    [InlineData("Both","integer,string")]
    [InlineData("ArrayChild<string>","string[]")]
    public void GenericAncestorInference(string type,string expected)
    {
        var model=SemanticModel.Analyze(GenericBases+"---@generic X\n---@param x Parent<X>\n---@return X\nlocal function get(x) return x.value end\n---@type "+type+"\nlocal obj\nlocal result=get(obj)");
        Assert.Equal(expected.Split(','),model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
        Assert.DoesNotContain(model.Diagnostics,d=>d.Code=="param-type-mismatch");
    }

    [Theory]
    [InlineData("Left","string")]
    [InlineData("Right","integer")]
    [InlineData("ViaAlias","integer")]
    [InlineData("ViaDefault","string")]
    [InlineData("ViaCycle","integer")]
    [InlineData("Loop<string>","boolean")]
    [InlineData("Parent<integer>","integer")]
    public void AncestorOverloadAcrossFiles(string type,string expected)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/base.lua",GenericBases+"---@alias Forward<U> Mid<U>\n---@class ViaAlias: Forward<integer>\nlocal V={}\n---@class DefaultMid<T=string>: Parent<T>\nlocal D={}\n---@class ViaDefault: DefaultMid\nlocal E={}\n---@class ViaCycle: Loop<string>, Right\nlocal F={}");
        var use=ws.AddFile("/proj/use.lua","---@overload fun(x:Parent<string>):string\n---@overload fun(x:Parent<integer>):integer\n---@param x any\n---@return boolean\nlocal function classify(x) end\n---@type "+type+"\nlocal obj\nlocal result=classify(obj)");
        ws.Analyze();
        Assert.Equal(expected,use.Model.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(use.Model.Diagnostics,d=>d.Code=="param-type-mismatch");
    }

    [Theory]
    [InlineData("Left","string")]
    [InlineData("Right","integer")]
    [InlineData("Both","integer,string")]
    [InlineData("ArrayChild<integer>","integer[]")]
    [InlineData("Loop<string>","never")]
    [InlineData("Parent<integer>","integer")]
    [InlineData("Left|Right","integer,string")]
    public void AncestorConditionalCapture(string type,string expected)
    {
        var model=SemanticModel.Analyze(GenericBases+"---@alias Extract<T> T extends Parent<infer V> and V or never\n---@type Extract<"+type+">\nlocal result");
        Assert.Equal(expected.Split(','),model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    private const string PairBases = "---@class Pair<K,V>\nlocal P={}\n"
        + "---@class First: Pair<string,integer>\nlocal F={}\n---@class Second: Pair<boolean,string>\nlocal S={}\n"
        + "---@class Mixed: First, Second\nlocal M={}\n---@class Reverse<A,B>: Pair<B,A>\nlocal R={}\n"
        + "---@alias Forward<X> Reverse<X,string>\n---@class Via: Forward<boolean>\nlocal V={}\n"
        + "---@class DefaultPair<A,B=A>: Pair<A,B>\nlocal D={}\n";

    [Theory]
    [InlineData("Mixed","infer X,string","X","boolean")]
    [InlineData("Mixed","infer X,integer","X","string")]
    [InlineData("Mixed","infer X,boolean","X","never")]
    [InlineData("Mixed","infer X,infer Y","Y","integer,string")]
    [InlineData("First","infer X,infer X","X","integer,string")]
    [InlineData("Reverse<integer,boolean>","infer X,infer Y","X","boolean")]
    [InlineData("Via","string,infer X","X","boolean")]
    [InlineData("DefaultPair<integer>","integer,infer X","X","integer")]
    [InlineData("First&Second","infer X,string","X","boolean")]
    public void AncestorPairCapture(string type,string pattern,string result,string expected)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/base.lua",PairBases);
        ws.AddFile("/proj/types.lua",$"---@alias Extract<T> T extends Pair<{pattern}> and {result} or never\n");
        var use=ws.AddFile("/proj/use.lua",$"---@type Extract<{type}>\nlocal value");
        ws.Analyze();
        Assert.Equal(expected.Split(','),use.Model.FindSymbol("value").Type.DisplayName.Split(" | ").Order().ToArray());
    }

    [Theory]
    [InlineData("string","boolean")]
    [InlineData("integer","string")]
    public void AncestorPairInference(string filter,string expected)
    {
        var model=SemanticModel.Analyze(PairBases+$"---@generic X\n---@param x Pair<X,{filter}>\n---@return X\nlocal function key(x) end\n---@type Mixed\nlocal m\nlocal value=key(m)");
        Assert.Equal(expected,model.FindSymbol("value").Type.DisplayName);
        Assert.DoesNotContain(model.Diagnostics,d=>d.Code=="param-type-mismatch");
    }

    [Theory]
    [InlineData("Left|Right","integer,string")]
    [InlineData("Left|Parent<boolean>","boolean,string")]
    [InlineData("Mid<integer>|Mid<boolean>","boolean,integer")]
    [InlineData("Both|ArrayChild<boolean>","boolean[],integer,string")]
    public void AncestorUnionInference(string type,string expected)
    {
        var model=SemanticModel.Analyze(GenericBases+$"---@generic X\n---@param x Parent<X>\n---@return X\nlocal function get(x) end\n---@type {type}\nlocal obj\nlocal result=get(obj)");
        Assert.Equal(expected.Split(','),model.FindSymbol("result").Type.DisplayName.Split(" | ").Order().ToArray());
        Assert.DoesNotContain(model.Diagnostics,d=>d.Code=="param-type-mismatch");
    }

    private static void CheckMemberIdentity(string type,string expected,bool shared)
    {
        var ws=new Workspace(["/proj"]);
        var def=ws.AddFile("/proj/base.lua","---@class Base<T>\n---@field title T\nlocal B={}\n---@class Left: Base<string>\n---@field extra boolean\nlocal L={}\n---@class Other: Base<number>\nlocal O={}");
        var right=ws.AddFile("/proj/right.lua","---@class Right\n---@field title integer\n---@field flag boolean\nlocal R={}");
        var use=ws.AddFile("/proj/use.lua",$"---@type {type}\nlocal x\nlocal title=false\nlocal y=x.title");
        ws.Analyze(); var service=new LanguageService(ws);
        var pos=use.Text.LastIndexOf("title",StringComparison.Ordinal);
        var items=service.CompleteInText(use.Text[..pos],pos);
        Assert.Equal(expected,Assert.Single(items,i=>i.Label=="title").Detail);
        if (type.Contains('&')) Assert.Equal(expected,use.Model.FindSymbol("y").Type.DisplayName);
        Assert.Equal(expected,service.Hover(use.Path,pos).Type.DisplayName);
        var start=def.Text.IndexOf("title",StringComparison.Ordinal);
        Assert.Equal(2,service.FindReferences(def.Path,start).Count);
        Assert.Equal(shared?2:3,service.FindReferences(use.Path,pos).Count);
        if(shared)
        {
            Assert.Equal(def.Path,service.GotoDefinition(use.Path,pos)?.FilePath);
            Assert.Equal(2,service.Rename(use.Path,pos,"caption").Changes.Count);
        }
        else
        {
            Assert.Contains(items,i=>i.Label=="extra"); Assert.Contains(items,i=>i.Label=="flag");
            Assert.Equal(2,service.FindReferences(right.Path,right.Text.IndexOf("title",StringComparison.Ordinal)).Count);
            Assert.Null(service.GotoDefinition(use.Path,pos));
            Assert.Null(service.Rename(use.Path,pos,"caption"));
            Assert.Null(service.Rename(def.Path,start,"caption"));
        }
    }

    private const string BoxMethods = "---@class A\n---@field one 1\n---@field two string\n\n---@class Box<T>\nlocal Box={}\n---@generic K extends keyof T\n---@param key K\n---@return T[K]\nfunction Box:get(key) end\n---@generic U = T\n---@return U\nfunction Box:getDefault() end\n---@return T\nfunction Box:value() end\n---@class Child<X>: Box<X>\nlocal Child={}";

    [Theory]
    [InlineData("Box<A>","b:get('one')","1")]
    [InlineData("Box<A>","b:get('two')","string")]
    [InlineData("Box<string>","b:getDefault()","string")]
    [InlineData("Box<number>","b:value()","number")]
    [InlineData("Child<integer>","b:value()","integer")]
    [InlineData("Child<A>","b.get(b,'two')","string")]
    public void GenericClassMethod(string type,string call,string expected)
    {
        var code=$"\n---@type {type}\nlocal b\nlocal result={call}";
        Assert.Equal(expected,SemanticModel.Analyze(BoxMethods+code).FindSymbol("result").Type.DisplayName);
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/box.lua",BoxMethods);
        var use=ws.AddFile("/proj/use.lua",code);
        ws.Analyze();
        Assert.Equal(expected,use.Model.FindSymbol("result").Type.DisplayName);
    }

    [Theory]
    [InlineData("b:get('one')",0)]
    [InlineData("b.get(b,'two')",0)]
    [InlineData("b:get('absent')",1)]
    [InlineData("b.get(b,'absent')",1)]
    public void GenericMethodDiagnostics(string call,int errors)
    {
        var ws=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        var def=ws.AddFile("/proj/box.lua",BoxMethods);
        var use=ws.AddFile("/proj/use.lua","---@type Child<A>\nlocal b\nlocal r="+call);
        ws.Analyze();
        var issues=use.Model.Diagnostics.Where(d=>d.Code=="generic-constraint-mismatch").ToArray();
        Assert.Equal(errors,issues.Length);
        if(errors!=0) Assert.Equal(use.Text.IndexOf("'absent'",StringComparison.Ordinal),issues[0].Range.Start);
        Assert.DoesNotContain(use.Model.Diagnostics,d=>d.Code is "missing-parameter" or "param-type-mismatch" or "undefined-field");
        var service=new LanguageService(ws);
        var pos=use.Text.IndexOf("get",StringComparison.Ordinal);
        Assert.Equal(def.Path,service.GotoDefinition(use.Path,pos)?.FilePath);
        Assert.Equal(2,service.FindReferences(use.Path,pos).Count);
        Assert.Equal(2,service.FindReferences(def.Path,BoxMethods.IndexOf(":get(",StringComparison.Ordinal)+1).Count);
    }

    [Theory]
    [InlineData("x[k]","title")]
    [InlineData("x[k]","other")]
    [InlineData("rawget(x,k)","title")]
    [InlineData("rawset(x,k,1)","other")]
    public void ChoiceMemberRename(string access,string field)
    {
        var ws=new Workspace(["/proj"]);
        var def=ws.AddFile("/proj/base.lua","---@class Record\n---@field title integer\n---@field other integer\n---@field free integer\nlocal R={}");
        var use=ws.AddFile("/proj/use.lua","---@type Record\nlocal x\nlocal k if flag then k='title' else k='other' end\nlocal y="+access);
        ws.Analyze(); var service=new LanguageService(ws);
        int pos=def.Text.IndexOf(field,StringComparison.Ordinal);
        var refs=service.FindReferences(def.Path,pos);
        Assert.Equal(2,refs.Count);
        Assert.Equal(use.Text.LastIndexOf('k'),Assert.Single(refs,r=>r.FilePath==use.Path).Range.Start);
        Assert.Null(service.Rename(def.Path,pos,"caption"));
        Assert.NotNull(service.Rename(def.Path,def.Text.IndexOf("free",StringComparison.Ordinal),"caption"));
    }

    [Theory]
    [InlineData("local title=1\nlocal y=title")]
    [InlineData("local function f(title) return title end")]
    public void LocalRenameIdentity(string source)
    {
        var ws=new Workspace(["/proj"]);
        var file=ws.AddFile("/proj/a.lua",source+"\nlocal z=x.title\ndo local title=2;print(title) end");
        ws.AddFile("/proj/b.lua",source);
        ws.Analyze(); var service=new LanguageService(ws);
        var edit=service.Rename(file.Path,source.LastIndexOf("title",StringComparison.Ordinal),"value");
        Assert.Single(edit.Changes);
        Assert.Equal(2,edit.Changes[file.Path].Count);
        Assert.All(edit.Changes[file.Path],e=>Assert.True(e.Range.End<=source.Length));
    }

    [Theory]
    [InlineData("---@class Base\n---@field taken integer\nlocal B={}")]
    [InlineData("---@alias Base {taken:integer}")]
    public void UnusedInheritedConflict(string parent)
    {
        var ws=new Workspace(["/proj"]);
        ws.AddFile("/proj/base.lua",parent);
        var file=ws.AddFile("/proj/child.lua","---@class Child: Base\n---@field title string\nlocal C={}");
        ws.Analyze();
        var service=new LanguageService(ws);
        var pos=file.Text.IndexOf("title",StringComparison.Ordinal);
        Assert.Null(service.Rename(file.Path,pos,"taken"));
        Assert.NotNull(service.Rename(file.Path,pos,"caption"));
    }

    [Theory]
    [InlineData("---@alias Base<T> {title:T}")]
    [InlineData("---@class Base<T>\n---@field title T\nlocal B={}")]
    public void OverrideFieldIdentity(string parent)
    {
        var ws=new Workspace(["/proj"]);
        var file=ws.AddFile("/proj/base.lua",parent);
        ws.AddFile("/proj/child.lua","---@class Child: Base<string>\n---@field title integer\nlocal C={}\n---@type Child\nlocal c\nlocal y=c.title");
        var use=ws.AddFile("/proj/use.lua","---@type Base<string>\nlocal b\nlocal y=b[\"title\"]");
        ws.Analyze();
        var service=new LanguageService(ws);
        var edit=service.Rename(file.Path,file.Text.IndexOf("title",StringComparison.Ordinal),"caption");
        Assert.Equal(2,edit.Changes.Count);
        Assert.Single(edit.Changes[file.Path]);
        Assert.Equal(use.Text.IndexOf("title",StringComparison.Ordinal),Assert.Single(edit.Changes[use.Path]).Range.Start);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void CrossFileField(int origin)
    {
        var ws=new Workspace(["/proj"]);
        var def=ws.AddFile("/proj/def.lua","---@class Base<T>\n---@field title T\n---@field taken string\nlocal B={}\n---@class Child: Base<string>\nlocal C={}");
        var use=ws.AddFile("/proj/use.lua","---@type Child\nlocal x\nlocal title=1\nlocal y=x.title\nx['title']='ok'\nlocal z=title");
        var other=ws.AddFile("/proj/other.lua","---@type Base<number>\nlocal b\nb.title=3");
        ws.AddFile("/proj/no.lua","---@class Other\n---@field title boolean\nlocal O={}\n---@type Other\nlocal q\nlocal z=q.title");
        ws.Analyze();
        var service=new LanguageService(ws);
        var (file,pos)=new[]{(def,def.Text.IndexOf("title",StringComparison.Ordinal)),(use,use.Text.IndexOf(".title",StringComparison.Ordinal)+1),(use,use.Text.IndexOf("'title",StringComparison.Ordinal)+1),(other,other.Text.IndexOf("title",StringComparison.Ordinal))}[origin];
        var refs=service.FindReferences(file.Path,pos+1);
        Assert.Equal(4,refs.Count);
        var edit=service.Rename(file.Path,pos+1,"caption");
        Assert.NotNull(edit);
        Assert.Equal(3,edit.Changes.Count);
        foreach(var doc in new[]{def,use,other})
        {
            var changed=doc.Text;
            foreach(var e in edit.Changes[doc.Path].OrderByDescending(e=>e.Range.Start)) changed=changed.Remove(e.Range.Start,e.Range.Length).Insert(e.Range.Start,e.NewText);
            Assert.Equal(doc.Text.Replace("field title","field caption").Replace(".title",".caption").Replace("'title'","'caption'"),changed);
        }
        Assert.Null(service.Rename(file.Path,pos+1,"taken"));
        Assert.Null(service.Rename(file.Path,pos+1,"end"));
    }
    const string Layers="---@class Wrap<T>: T\nlocal W={}\n---@class Mid<U>: Wrap<U>\nlocal M={}\n---@class Leaf<V>: Mid<V>\n---@field own boolean\nlocal L={}\n";
    [Theory]
    [InlineData("Wrap<{a:string}>","x.a","string")]
    [InlineData("Mid<{a:integer}>","x.a","integer")]
    [InlineData("Leaf<{a:number}>","x.a","number")]
    [InlineData("Leaf<{own:string}>","x.own","boolean")]
    [InlineData("Leaf<{sub:{n:string}}>","x.sub.n","string")]
    [InlineData("Leaf<{get:fun():integer}>","x.get()","integer")]
    [InlineData("Wrap<{a:string}&{b:number}>","x.b","number")]
    [InlineData("Leaf<{a:string}>","x['a']","string")]
    public void StructuralBase(string type,string expr,string expected)
    {
        var ws=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        var main=ws.AddFile("/proj/main.lua","---@type "+type+"\nlocal x\nlocal r="+expr);
        ws.AddFile("/proj/lib.lua",Layers);
        ws.Analyze();
        Assert.Equal(expected,main.Model.FindSymbol("r").Type.DisplayName);
        Assert.DoesNotContain(main.Model.Diagnostics,d=>d.Code=="undefined-field");
    }
    [Theory]
    [InlineData("NumberBox<T:number>", "NumberBox<string>", 1)]
    [InlineData("NumberBox<T:number>", "NumberBox<integer>", 0)]
    [InlineData("NumberBox<T:number=string>", "NumberBox", 1)]
    [InlineData("Pair<T,U:T>", "Pair<string,integer>", 1)]
    [InlineData("Pair<T,U:T>", "Pair<string,string>", 0)]
    public void Bounds(string declaration,string use,int count)
    {
        var ws=new Workspace(["/proj"],analyzerConfig:new AnalyzerConfig());
        ws.AddFile("/proj/use.lua",$"---@type {use}\nlocal v");
        ws.AddFile("/proj/def.lua",$"---@class {declaration}\nlocal C={{}}");
        ws.Analyze();
        Assert.Equal(count,ws.Diagnostics.Count(d=>d.Code=="generic-constraint-mismatch"));
    }

    [Theory]
    [InlineData("Box", "string[]")]
    [InlineData("Box<integer>", "integer[]")]
    [InlineData("Box<integer,boolean>", "boolean")]
    [InlineData("Child", "number[]")]
    public void Defaults(string type,string expected)
    {
        var ws=new Workspace(["/proj"]);
        var main=ws.AddFile("/proj/main.lua",$"---@type {type}\nlocal b\nlocal result=b.value");
        ws.AddFile("/proj/lib.lua","---@class Box<T=string,U=T[]>\n---@field value U\nlocal B={}\n---@class Child: Box<number>\nlocal C={}");
        ws.Analyze();
        Assert.Equal(expected,main.Model.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(main.Model.Diagnostics,d=>d.Code=="missing-type-argument");
    }

    [Theory]
    [InlineData("", "string[]")]
    [InlineData("1", "integer[]")]
    public void FunctionDefaults(string args,string expected)
    {
        var m=SemanticModel.Analyze("---@generic T=string,U=T[]\n---@param x? T\n---@return U\nlocal function f(x) error() end\nlocal result=f("+args+")",analyzerConfig:new AnalyzerConfig());
        Assert.Equal(expected,m.FindSymbol("result").Type.DisplayName);
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "generic-constraint-mismatch" or "missing-parameter");
    }

    [Theory]
    [InlineData("f(pair())",0,0,0)]
    [InlineData("f((pair()))",1,0,0)]
    [InlineData("f(pair(),'x')",0,0,0)]
    [InlineData("f(1,pair())",0,1,1)]
    [InlineData("f(1,2,3,4)",0,2,1)]
    [InlineData("f(...)",0,0,0)]
    [InlineData("f('oops',...)",0,0,1)]
    [InlineData("local x=f('oops')",1,0,1)]
    public void Slots(string call,int missing,int extra,int mismatch)
    {
        var m=SemanticModel.Analyze("---@return integer,string\nlocal function pair() return 1,'x' end\n---@param a integer\n---@param b string\nlocal function f(a,b) end\n"+call,analyzerConfig:new AnalyzerConfig());
        Assert.Equal(missing,m.Diagnostics.Count(d=>d.Code=="missing-parameter"));
        Assert.Equal(extra,m.Diagnostics.Count(d=>d.Code=="redundant-parameter"));
        Assert.Equal(mismatch,m.Diagnostics.Count(d=>d.Code=="param-type-mismatch"));
    }

    [Theory]
    [InlineData("1,2,3",0)]
    [InlineData("1,'a','b'",2)]
    [InlineData("",0)]
    public void Rest(string args,int errors)
    {
        var m=SemanticModel.Analyze("---@param ... number\nlocal function f(...) end\nf("+args+")",analyzerConfig:new AnalyzerConfig());
        Assert.Equal(errors,m.Diagnostics.Count(d=>d.Code=="param-type-mismatch"));
        Assert.DoesNotContain(m.Diagnostics,d=>d.Code is "missing-parameter" or "redundant-parameter");
    }
}
