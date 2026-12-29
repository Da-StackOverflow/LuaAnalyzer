using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using static LuaAnalyzer.Analysis.TypeOperations;
namespace LuaAnalyzer.Tests;
public class CoreTypeOperationTests
{
    [Fact] public void BasicSet()
    {
        var set=new BasicTypeUnion();Assert.True(set.IsEmpty);Assert.Empty(set);set.Add(LuaType.Nil);Assert.Contains(LuaType.Nil,set);Assert.DoesNotContain(LuaType.Table,set);
        set.Add(LuaType.Table);Assert.Contains(LuaType.Nil,set);Assert.Contains(LuaType.Table,set);set.Remove(LuaType.Nil);Assert.DoesNotContain(LuaType.Nil,set);Assert.Equal(LuaType.Table,Assert.Single(set));
    }
    [Fact] public void Operations()
    {
        LuaType a=new NamedType("a"),b=new NamedType("b"),s=LuaType.String,n=LuaType.Number,i=LuaType.Integer,one=new LiteralType(1L),two=new LiteralType(2L);
        Assert.Equal(LuaType.UnionOf(a,b),Union(a,b));Assert.Equal(LuaType.UnionOf(a,b,s),Union(Union(a,b),s));Assert.Equal(b,Remove(Union(a,b),a));
        Assert.Equal(a,Remove(new NullableType(a),LuaType.Nil));Assert.Equal(a,Remove(Union(a,LuaType.Nil),LuaType.Nil));
        Assert.Equal(s,Union(s,new LiteralType("ssss")));Assert.Equal(LuaType.UnionOf(s,n),Union(s,n));Assert.Equal(n,Union(n,i));Assert.Equal(i,Union(i,one));Assert.Equal(LuaType.UnionOf(one,two),Union(one,two));Assert.Equal(n,Remove(Union(s,n),s));
        var marker=new LiteralType("marker");Assert.Equal(LuaType.UnionOf(n,i,marker),UnionAll([LuaType.UnionOf(n,i),marker]));
    }
    [Fact] public void Callable()
    {
        var model=SemanticModel.Analyze("---@return boolean\nfunction foo() return true end\n---@type fun():boolean\nlocal doc");
        var a=model.FindSymbol("foo").Type;var b=model.FindSymbol("doc").Type;
        foreach(var t in new[]{Union(a,b),Union(b,a),UnionAll([a,b]),UnionAll([LuaType.UnionOf(a,b)])}) {Assert.IsNotType<UnionType>(t);Assert.Equal("fun() -> boolean",t.HumanizeType());}
    }
    [Fact] public void Replay()
    {
        var m=SemanticModel.Analyze("local value={}");var site=m.SyntaxTree.Root.Descendants().Single(n=>n.SyntaxKind==LuaSyntaxKind.TableEmptyExpr);
        Assert.False(m.TryInferWithoutFlow(site,out _));Assert.True(m.TryInferWithoutFlow(site,new Dictionary<SourceRange,LuaType>{{site.Range,LuaType.Table}},out var t));Assert.Equal(LuaType.Table,t);Assert.False(m.TryInferWithoutFlow(site,out _));
    }
    [Fact] public void GenericMetadata()
    {
        var m=SemanticModel.Analyze("---@class Box<T = string>\n---@alias Optional<T = number> T | nil\n---@generic T = string\n---@return T\nlocal function id() end");
        var box=m.Classes.Single();var alias=m.Aliases.Single();Assert.Equal("T",Assert.Single(box.Generics));Assert.Equal("T",Assert.Single(alias.Generics));
        Assert.Equal(LuaType.Number,alias.GenericDefaults["T"]);Assert.Equal(LuaType.String,box.GenericDefaults["T"]);
        var fn=Assert.IsType<FunctionType>(m.FindSymbol("id").Type);Assert.Equal("T",Assert.Single(fn.TypeParameters.Keys));Assert.Equal(LuaType.String,fn.GenericDefaults["T"]);
        m=SemanticModel.Analyze("---@class Box<const T, U>\n---@generic const R, S\n---@return R\nlocal function id() end\n---@alias Mapper fun<const A, B>(value:A):B");
        Assert.Equal(new[]{"T","U"},m.Classes.Single().Generics);Assert.Equal("T",Assert.Single(m.Classes.Single().ConstParameters));
        foreach(var (type,names) in new[]{(m.FindSymbol("id").Type,"RS"),(m.Aliases.Single().Type,"AB")}) {var f=Assert.IsType<FunctionType>(type);Assert.Equal(names,string.Concat(f.TypeParameters.Keys));Assert.Equal(names[..1],Assert.Single(f.ConstParameters));}
    }
    [Theory,InlineData("T = T",1),InlineData("T = U, U = T",2)] public void Cycles(string slots,int count)
    {
        var ws=new Workspace(["/src"]);ws.AddFile("/src/a.lua",$"---@class Box<{slots}>\n---@class Pair<T,U = string>\n---@type Pair\nPairValue={{}}");ws.Analyze();
        var args=ws.Symbols.CompleteGenericArguments("Box").CompletedArguments;Assert.Equal(count,args.Count);Assert.All(args,t=>Assert.Equal(LuaType.Unknown,t));
        var pair=ws.Symbols.CompleteGenericArguments("Pair");Assert.Equal(1,pair.MissingRequiredCount);Assert.Null(pair.CompletedArguments);Assert.Equal(LuaType.Any,ws.Files.Single().Model.FindSymbol("PairValue").Type);
    }
    [Theory,InlineData(true),InlineData(false)] public void ForwardDefault(bool reverse)
    {
        var a="---@class A<T = string>\n";var b="---@class B<U = A>\n";var m=SemanticModel.Analyze((reverse?b+a:a+b)+"---@type B\nBValue={}");
        Assert.Equal("B<A<string>>",m.FindSymbol("BValue").Type.HumanizeType());Assert.Equal("A<string>",m.Classes.Single(c=>c.Name=="B").GenericDefaults["U"].HumanizeType());
    }
    [Fact] public void Visibility()
    {
        var ws=new Workspace(["/src"],libraryRoots:["/lib","/std","/remote"]);
        var own=ws.AddFile("/lib/a.lua","---@namespace Shared\n---@internal\n---@class TaggedInternalType\n---@class PlainPublicType\n---@class (public) PublicType\n---@class (internal) InternalType\n---@class (file) PrivateType");
        var lib=ws.AddFile("/lib/use.lua","");var main=ws.AddFile("/src/use.lua","");
        foreach(var folder in new[]{"std","remote"}) ws.AddFile($"/{folder}/a.lua","---@namespace Shared\n---@class "+(folder=="std"?"StdType":"RemoteType"));ws.Analyze();
        foreach(var f in new[]{lib,main}) {var scope=ws.Symbols.ScopeFor(f);foreach(var n in new[]{"TaggedInternalType","PlainPublicType","PublicType","StdType","RemoteType"}) Assert.NotNull(scope.FindClass("Shared."+n));Assert.Equal(f==lib,scope.FindClass("Shared.InternalType")!=null);Assert.Null(scope.FindClass("Shared.PrivateType"));}
        Assert.NotNull(ws.Symbols.ScopeFor(own).FindClass("PrivateType"));
    }
}
