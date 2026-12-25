using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class FieldNavigationTests
{
    readonly LanguageService service = new(new Workspace());
    const string Src="local name=1\nlocal a={}\na.name='Tom'\nlocal b=a\nprint(b.name)\nb['name']=42\nprint(a.name)\nb={}\nb.name=false";
    [Theory]
    [InlineData("print(b.name)","string")]
    [InlineData("print(a.name)","integer")]
    public void Hover(string occurrence,string type)
    {
        var hover=service.HoverInText(Src,Src.IndexOf(occurrence)+9);
        Assert.Equal("field",hover.Kind);
        Assert.Equal(type,hover.Type.DisplayName);
        Assert.Equal(Src.IndexOf("a.name")+2,hover.Location.Range.Start);
    }
    [Fact]
    public void References()
    {
        var refs=service.FindReferencesInText(Src,Src.IndexOf("b.name")+2);
        Assert.Equal(4,refs.Count);
        Assert.All(refs,r=>Assert.Equal("name",Src.Substring(r.Range.Start,r.Range.Length)));
    }
    [Fact]
    public void Rename()
    {
        var edit=service.RenameInText(Src,Src.IndexOf("a.name")+2,"title");
        var text=Src;
        foreach(var change in Assert.Single(edit.Changes).Value)
            text=text.Remove(change.Range.Start,change.Range.Length).Insert(change.Range.Start,change.NewText);
        Assert.Equal("local name=1\nlocal a={}\na.title='Tom'\nlocal b=a\nprint(b.title)\nb['title']=42\nprint(a.title)\nb={}\nb.name=false",text);
    }
    const string Raw = "local a={} local b=a rawset(a,'name',42) print(rawget(b,'name'),a.name,b['name'])";

    [Theory]
    [InlineData("rawset")]
    [InlineData("rawget")]
    [InlineData("b['name']")]
    public void RawHover(string anchor)
    {
        var offset = Raw.IndexOf("name", Raw.IndexOf(anchor)) + 1;
        var hover = service.HoverInText(Raw, offset);
        Assert.Equal("integer", hover.Type.DisplayName);
        Assert.Equal(Raw.IndexOf("name"), hover.Location.Range.Start);
        Assert.Equal(4, service.FindReferencesInText(Raw, offset).Count);
    }

    [Fact]
    public void RenameSkipsShadowedRawAccessAndVariables()
    {
        const string tail = " local name='name' rawget(a,name) local function rawget(t,k) end rawget(a,'name')";
        var edit = service.RenameInText(Raw + tail, Raw.IndexOf("name"), "title");
        var text = Raw + tail;
        foreach (var change in Assert.Single(edit.Changes).Value)
            text = text.Remove(change.Range.Start, change.Range.Length).Insert(change.Range.Start, change.NewText);
        Assert.Equal(Raw.Replace("name", "title") + tail, text);
    }

    [Fact]
    public void Initializer()
    {
        const string src="local a={name='x'}\nlocal b=a\nprint(b.name)";
        Assert.Equal(src.IndexOf("name"),service.GotoDefinitionInText(src,src.LastIndexOf("name")).Range.Start);
    }
}
