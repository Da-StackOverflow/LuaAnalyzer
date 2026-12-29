using System.Text.Json;
using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;

public class CoreIdentityTests
{
    [Theory,InlineData(0u),InlineData(42u),InlineData(uint.MaxValue)]
    public void Wire(uint id)
    {
        var value=new FileIdentity(id);
        var json=JsonSerializer.Serialize(value);
        Assert.Equal(id.ToString(),json);
        Assert.Equal(value,JsonSerializer.Deserialize<FileIdentity>(json));
        Assert.Equal(uint.MaxValue,FileIdentity.Virtual.Id);
        var entry=new InFile<string>(value,"test_value");
        Assert.Equal(value,entry.FileId);Assert.Equal("test_value",entry.Value);
    }
    [Theory,InlineData("[42]"),InlineData("-1"),InlineData("4294967296"),InlineData("1.5")]
    public void Invalid(string json) => Assert.Throws<JsonException>(()=>JsonSerializer.Deserialize<FileIdentity>(json));
    [Theory,InlineData("test.lua"),InlineData("中文 name.lua")]
    public void Document(string name)
    {
        var root=Path.GetFullPath("/core");var ws=new Workspace([root]);var path=Path.Combine(root,name);
        var file=ws.AddFile(path,"Hello\nWorld");
        Assert.Equal(new FileIdentity(0),file.Identity);Assert.Equal(name,file.FileName);
        Assert.Equal(Path.GetFullPath(path),Path.GetFullPath(FileUriCodec.ToPath(file.Uri)));
        Assert.Equal("Hello",file.Slice(new SourceRange(0,5)));
        Assert.Equal(((0,0),(2,0)),file.DocumentRange);
        var range=file.FromPositions((1,0),(1,5));
        Assert.Equal(new SourceRange(6,5),range);Assert.Equal(((1,0),(1,5)),file.ToPositions(range).Value);
    }
    [Theory,InlineData(1),InlineData(100),InlineData(1000)]
    public void Branches(int depth)
    {
        var root=new InferenceGuard();Assert.False(root.IsAllocated);Assert.True(root.TryEnter("A"));
        Assert.False(root.TryEnter("A"));var child=root;
        for(int i=0;i<depth;i++) { child=child.Fork();Assert.False(child.IsAllocated); }
        Assert.True(child.Contains("A"));Assert.False(child.TryEnter("A"));Assert.False(child.IsAllocated);
        Assert.True(child.TryEnter("B"));Assert.Equal(1,child.CurrentDepth);Assert.Equal(2,child.TotalDepth);
        Assert.False(root.Contains("B"));Assert.True(root.Fork().TryEnter("B"));
    }
    [Theory,InlineData(true),InlineData(false)]
    public void DeepTypes(bool template)
    {
        LuaType t=template?new NamedType("T"):LuaType.String;
        for(int i=0;i<20000;i++) t=new ArrayType(t);
        Assert.Equal(20001,t.WalkTypes().Count());Assert.Equal(template,t.ContainsTemplate(new HashSet<string>{"T"}));
    }
    [Fact] public void LinearAssignments()
    {
        var ws=new Workspace(["/stress"]);
        var source="local value ---@type integer\nvalue=1\n"+string.Concat(Enumerable.Range(0,2048).Select(i=>$"local alias_{i}=value\nvalue=alias_{i}\n"))+"after_assign=value";
        var file=ws.AddFile("/stress/main.lua",source);
        var query=ws.AddFile("/stress/query.lua","local t=after_assign");ws.Analyze();
        Assert.NotNull(file.Model);Assert.Equal(LuaType.Integer,query.Model.FindSymbol("t").Type);
    }
    [Fact] public void LargeArray()
    {
        var source="---@type integer\nlocal tile=({layers={{data={"+string.Join(",",Enumerable.Range(0,2048).Select(i=>i%3))+"}}}}).layers[1].data[1024]";
        var file=new Workspace(["/stress"]).AddFile("/stress/maxwellhome.lua",source);
        Assert.Equal(LuaType.Integer,file.Model.FindSymbol("tile").Type);
    }
    [Fact] public void UnionSlot()
    {
        var v=new VariadicType(LuaType.String);var type=LuaType.UnionOf(v,LuaType.Nil);
        Assert.Equal(LuaType.String,v.ResultSlot(0));Assert.IsType<UnionType>(type);
        Assert.Contains(type.WalkTypes(),x=>x is VariadicType);
        Assert.Equal(LuaType.UnionOf(LuaType.String,LuaType.Nil),type.ResultSlot(0));
    }
}
