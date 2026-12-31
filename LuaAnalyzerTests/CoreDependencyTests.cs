using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;

public sealed class CoreDependencyTests
{
    readonly Workspace ws=new(["/core"]);
    LuaFile Add(int id,string edges,bool meta=false)=>ws.AddFile($"/core/m{id}.lua",
        (meta?"---@meta\n":"")+string.Concat(edges.Select(k=>$"local r{k}=require('m{k}')\n"))+"return 1",$"m{id}");
    static string Ids(IEnumerable<string> files)=>string.Concat(files.Select(f=>Path.GetFileNameWithoutExtension(f)[1..]));
    // db_index/dependency/file_dependency_relation.rs: each digit names one file ID.
    [Theory]
    [InlineData("2,","","21")]
    [InlineData("23,3,","","321")]
    [InlineData("2,1,,","","3412")]
    [InlineData(",,,","24","2413")]
    [InlineData("2,,","2","231")]
    [InlineData("3,3,","2","321")]
    [InlineData("1,2,","","312")]
    public void Schedule(string edges,string metas,string order)
    {
        var nodes=edges.Split(',');
        for(int i=0;i<nodes.Length;i++) Add(i+1,nodes[i],metas.Contains((i+1).ToString()));
        ws.Analyze();
        var sequence=Ids(ws.LastAnalysisOrder);
        if(edges=="1,2,") { Assert.StartsWith("3",sequence); Assert.Equal("123",new string(sequence.Order().ToArray())); }
        else Assert.Equal(order,sequence);
    }
    [Theory]
    [InlineData(3,"124")]
    [InlineData(2,"1")]
    [InlineData(1,"")]
    [InlineData(4,"")]
    public void OriginalDependents(int seed,string expected)
    {
        Add(1,"23");Add(2,"3");Add(3,"");Add(4,"3");ws.Analyze();
        var path=$"/core/m{seed}.lua";
        Assert.Equal(expected,Ids(ws.CollectDependents([path,path]).Select(f=>f.Path)));
    }
    [Fact] public void RedirectAndRemove()
    {
        var a=Add(1,"2");var b=Add(2,"3");var c=Add(3,"");var d=Add(4,"");ws.Analyze();
        var saved=d.Model;
        Add(2,"4");Assert.Throws<InvalidOperationException>(()=>ws.CollectDependents([c.Path]));
        ws.AnalyzeFile(b.Path);Assert.Same(saved,d.Model);
        Assert.Empty(ws.CollectDependents([c.Path]));
        Assert.Equal("12",Ids(ws.CollectDependents([d.Path]).Select(f=>f.Path)));
        Assert.True(ws.RemoveFile(b.Path));ws.AnalyzeFile(b.Path);
        Assert.Empty(ws.CollectDependents([d.Path]));Assert.Contains(a.Path,ws.LastAnalysisOrder);
    }
    [Theory]
    [InlineData("m4.lua","m4")]
    [InlineData("pkg/m4.lua","pkg.m4")]
    [InlineData("pkg/init.lua","pkg")]
    public void VirtualRename(string target,string module)
    {
        var provider=Add(2,"");var before=Add(1,"2");
        var after=ws.AddFile("/core/after.lua",$"local x=require('{module}')");ws.Analyze();
        Assert.Null(ws.FindModule(module));
        var next=ws.RenameFile(provider.Path,"/core/"+target);
        ws.AnalyzeFiles([provider.Path,next.Path]);
        Assert.Null(ws.FindFile(provider.Path));Assert.Null(ws.FindModule("m2"));
        Assert.Same(next,ws.FindModule(module));Assert.Equal(provider.Text,next.Text);
        Assert.Same(after,Assert.Single(ws.CollectDependents([next.Path])));
        Assert.Contains(before.Path,ws.LastAnalysisOrder);Assert.Contains(after.Path,ws.LastAnalysisOrder);
    }
    [Fact] public void RenameCollisionPreservesIndex()
    {
        var a=Add(1,"2");var b=Add(2,"");ws.Analyze();
        Assert.Throws<InvalidOperationException>(()=>ws.RenameFile(a.Path,b.Path));
        Assert.Same(a,ws.FindModule("m1"));Assert.Same(b,ws.FindModule("m2"));
        Assert.Same(a,Assert.Single(ws.CollectDependents([b.Path])));
    }
    [Fact] public void CycleIncludesSeed()
    {
        var a=Add(1,"2");Add(2,"1");Add(3,"2");ws.Analyze();
        Assert.Equal("123",Ids(ws.CollectDependents([a.Path]).Select(f=>f.Path)));
    }
    [Theory]
    [InlineData("and","x and y")]
    [InlineData("&&","x && y")]
    [InlineData("or","not (not x or not y)")]
    [InlineData("||","not (not x || not y)")]
    public void BothOperandsNarrow(string op,string condition)
    {
        var cfg=ProjectConfig.Parse("{\"runtime.nonstandardSymbol\":[\"&&\",\"||\"]}");
        var model=SemanticModel.Analyze("---@type string?,integer?\nlocal x,y\nif "+condition+" then Left=x Right=y end",analyzerConfig:cfg);
        Assert.Contains(op,condition);Assert.DoesNotContain(model.Diagnostics,d=>d.Code=="syntax-error");
        Assert.Equal(LuaType.String,model.FindSymbol("Left").Type);
        Assert.Equal(LuaType.Integer,model.FindSymbol("Right").Type);
    }
    [Theory]
    [InlineData("Identity<T>","string","string")]
    [InlineData("Nested<T>","integer","integer")]
    [InlineData("List<T>","number[]","number")]
    [InlineData("List<T>","boolean[]","boolean")]
    public void AliasSlots(string pattern,string input,string expected)
    {
        var model=SemanticModel.Analyze("---@alias Identity<T> T\n---@alias Nested<X> Identity<X>\n---@alias List<U> U[]\n---@generic T\n---@param arg "+pattern+"\n---@return T\nlocal function apply(arg) end\n---@type "+input+"\nlocal value\nlocal result=apply(value)");
        Assert.Equal(expected,model.FindSymbol("result").Type.DisplayName);
    }
}
