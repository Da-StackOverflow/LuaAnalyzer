using LuaAnalyzer.Lsp;
using System.Text.Json.Nodes;
using System.Text;

namespace LuaAnalyzer.Tests;

public partial class RequestPumpTests : IDisposable
{
    readonly LspServer server=new();
    readonly DirectoryInfo root=Directory.CreateTempSubdirectory();
    public void Dispose()=>root.Delete(true);

    [Theory]
    [InlineData("keep", "Pl", "PlayerData")]
    [InlineData("snake-case", "pl", "player_data")]
    [InlineData("camel-case", "pl", "playerData")]
    [InlineData("pascal-case", "pl", "PlayerData")]
    [InlineData("keep", "ru", "runTask")]
    public async Task ImportFromCompletion(string style, string prefix, string label)
    {
        File.WriteAllText(Path.Combine(root.FullName,"PlayerData.lua"), "return {runTask=function() end}");
        var settings = new {completion=new {autoRequireNamingConvention=style}};
        var text = "return " + prefix;
        var replies = await Send(Init(), Message("workspace/didChangeConfiguration",null,new {settings}), OpenMain(text),
            Message("textDocument/completion",2,new {textDocument=new {uri=MainUri},position=new {line=0,character=text.Length}}));
        var candidate = Assert.Single(replies[^1]["result"]["items"].AsArray(), i => (string)i["command"]?["command"] == "emmy.auto.require");
        Assert.Equal(label, (string)candidate["label"]);
        var applied = await Send(Message("workspace/executeCommand",3,candidate["command"].DeepClone()));
        var edit = Assert.Single(applied[^1]["result"]["changes"][MainUri].AsArray());
        Assert.Equal($"local {label} = require(\"PlayerData\")" + (prefix == "ru" ? ".runTask" : "") + "\n", (string)edit["newText"]);
    }

    [Theory]
    [InlineData("return Pl",false,true)]
    [InlineData("return Pl",true,false)]
    [InlineData("return x.Pl",true,true)]
    [InlineData("-- Pl",true,true)]
    [InlineData("local p=require('PlayerData')\nreturn Pl",true,true)]
    [InlineData("local PlayerData={}\nreturn Pl",true,true)]
    public async Task SuppressImport(string text, bool enable, bool autoRequire)
    {
        File.WriteAllText(Path.Combine(root.FullName,"PlayerData.lua"), "return {}");
        var settings = new {completion=new {enable,autoRequire}};
        var replies = await Send(Init(), Message("workspace/didChangeConfiguration",null,new {settings}), OpenMain(text),
            Message("textDocument/completion",2,new {textDocument=new {uri=MainUri},position=new {line=text.Count(c=>c=='\n'),character=text.Split('\n').Last().Length}}));
        var items = replies[^1]["result"]["items"].AsArray();
        if (!enable) Assert.Empty(items);
        Assert.DoesNotContain(items,i => (string)i["command"]?["command"] == "emmy.auto.require");
    }

    [Theory]
    [InlineData("---@meta no-require\nreturn {}")]
    [InlineData("local x=1")]
    public async Task ExcludeUnavailableImports(string module)
    {
        File.WriteAllText(Path.Combine(root.FullName,"PrivateData.lua"),module);
        var replies = await Send(Init(), OpenMain("return Pri"), Message("textDocument/completion",2,
            new {textDocument=new {uri=MainUri},position=new {line=0,character=10}}));
        Assert.DoesNotContain(replies[^1]["result"]["items"].AsArray(), i => (string)i["label"] == "PrivateData");
    }

    [Theory]
    [InlineData("local function fetch(a,b) end\nfe|", "fetch", true,true,"fetch(${1:a}, ${2:b})")]
    [InlineData("local function fetch() end\nfe|", "fetch", true,true,"fetch()")]
    [InlineData("local function fetch(a,...) end\nfe|", "fetch", true,true,"fetch(${1:a}, ${2:...})")]
    [InlineData("local function fetch(a) end\nfe|()", "fetch", true,true,null)]
    [InlineData("local function fetch(a) end\nfe|", "fetch", false,true,null)]
    [InlineData("local function fetch(a) end\nfe|", "fetch", true,false,null)]
    [InlineData("local t={fetch=function(self,key) end}\nt:fe|", "fetch", true,true,"fetch(${1:key})")]
    [InlineData("local t={fetch=function(self,key) end}\nt.fe|", "fetch", true,true,"fetch(${1:self}, ${2:key})")]
    [InlineData("fun|", "function", true,true,"function ${1:name}(${2:})\n\t${0}\nend")]
    [InlineData("fun|", "function", true,false,"function (${1:})\n\t${0}\nend")]
    [InlineData("local f = fun|", "function", true,true,"function (${1:})\n\t${0}\nend")]
    public async Task CompletionSnippet(string input,string label,bool support,bool enabled,string expected)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=System.Text.Json.JsonSerializer.SerializeToNode(new {completion=new {completionItem=new {snippetSupport=support}}});
        var lines=input[..input.IndexOf('|')].Split('\n');
        var settings=new {completion=new {callSnippet=enabled,baseFunctionIncludesName=enabled}};
        var replies=await Send(init,Message("workspace/didChangeConfiguration",null,new {settings}),OpenMain(input.Replace("|","")),
            Message("textDocument/completion",2,new {textDocument=new {uri=MainUri},position=new {line=lines.Length-1,character=lines[^1].Length}}));
        var item=Assert.Single(replies[^1]["result"]["items"].AsArray(), i=>(string)i["label"]==label);
        Assert.Equal(expected ?? label,(string)item["insertText"]);
        Assert.Equal(expected!=null,(int?)item["insertTextFormat"]==2);
    }

    [Theory]
    [InlineData("x@", "@", "++", "x = x + 1")]
    [InlineData("x@", "@", "--", "x = x - 1")]
    [InlineData("x@", "@", "+n", "x = x + $1")]
    [InlineData("x@", "@", "-n", "x = x - $1")]
    [InlineData("x@", "@", "remove", "table.remove(x, ${1:index})")]
    [InlineData("x@", "@", "ifn", "if not x then\n\t$0\nend")]
    [InlineData("x@", "@", "while", "while x do\n\t$0\nend")]
    [InlineData("x@", "@", "fori", "for ${1:i} = 1, x do\n\t$0\nend")]
    [InlineData("x@", "@", "forp", "for ${1:k}, ${2:v} in pairs(x) do\n\t$0\nend")]
    [InlineData("x@", "@", "local", "local ${1:x} = x")]
    [InlineData("a[1]@", "@", "++", "a[1] = a[1] + 1")]
    [InlineData("get('$x')@", "@", "if", "if get('\\$x') then\n\t$0\nend")]
    [InlineData("obj.field@", "@", "function", "function obj.field(${1:...})\n\t$0\nend")]
    [InlineData("x.", ".", "if", "if x then\n\t$0\nend")]
    [InlineData("x:", ":", "forip", "for ${1:i}, ${2:v} in ipairs(x) do\n\t$0\nend")]
    [InlineData("get()@", "@", "local", "local ${1:} = get()")]
    [InlineData("get()@", "@", "++", null)]
    [InlineData("a[1]@", "@", "function", null)]
    [InlineData("x@", "", "if", null)]
    [InlineData("x@", ".", "if", null)]
    [InlineData("-- x@", "@", "if", null)]
    [InlineData("x@", "@", "insert", "table.insert(x, ${1:value})")]
    public async Task Postfix(string expression,string postfix,string label,string expected)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=JsonNode.Parse("""{"completion":{"completionItem":{"snippetSupport":true}}}""");
        var settings=new {completion=new {postfix}};
        var replies=await Send(init,Message("workspace/didChangeConfiguration",null,new {settings}),OpenMain("  "+expression),
            Message("textDocument/completion",2,new {textDocument=new {uri=MainUri},position=new {line=0,character=expression.Length+2}}));
        var item=replies[^1]["result"]["items"].AsArray().SingleOrDefault(i=>(string)i["label"]==label && i["textEdit"]!=null);
        if(expected==null) { Assert.Null(item); return; }
        Assert.NotNull(item);
        Assert.Equal(expected,(string)item["textEdit"]["newText"]);
        Assert.Equal(2,(int)item["textEdit"]["range"]["start"]["character"]);
        Assert.Equal(expression.Length+2,(int)item["textEdit"]["range"]["end"]["character"]);
    }

    [Theory]
    [InlineData("gbk",936)]
    [InlineData("gb18030",54936)]
    [InlineData("utf-16",1200)]
    [InlineData("unknown-charset",65001)]
    [InlineData("gbk",65001)]
    public void SourceEncoding(string name,int page)
    {
        var config=LuaAnalyzer.Analysis.ProjectConfig.Parse("{\"workspace.encoding\":\""+name+"\"}");
        var ws=new LuaAnalyzer.Analysis.Workspace(analyzerConfig:config);
        const string text="-- 中文注释\nreturn '你好'";
        var encoding=page==65001 ? new UTF8Encoding(name=="gbk") : page==1200 ? new UnicodeEncoding(false,false) : CodePagesEncodingProvider.Instance.GetEncoding(page);
        var path=Path.Combine(root.FullName,"encoded.lua");
        File.WriteAllText(path,text,encoding);
        ws.AddDirectory(root.FullName);
        Assert.Equal(text, Assert.Single(ws.Files).Text);
        const string refreshed="return '更新'";
        File.WriteAllText(path,refreshed,encoding);
        Assert.Equal(refreshed,ws.AddFileFromDisk(path).Text);
    }

    private async Task<JsonNode> BeginEdit()
    {
        var init=Init(); init.Params["capabilities"]["workspace"]["applyEdit"]=true;
        var replies=await Send(init,OpenMain("x=1"),Execute("emmy.fix.format",MainUri));
        return Assert.Single(replies,r=>(string)r["method"]=="workspace/applyEdit");
    }

    [Theory]
    [InlineData(false)][InlineData(true)]
    public async Task CancelOutstandingEdit(bool shutdown)
    {
        var edit=await BeginEdit();
        Assert.Empty(await Send(Cancel("2")));
        var r=await Send(shutdown ? new RpcMessage {Method="shutdown",Id=3} : Cancel(2));
        Assert.Equal("$/cancelRequest",(string)r[0]["method"]);
        Assert.Equal((string)edit["id"],(string)r[0]["params"]["id"]);
        Assert.Equal(-32800,(int)r[1]["error"]["code"]);
        Assert.Equal(2,(int)r[1]["id"]);
        if (shutdown) Assert.Equal(3,(int)r[2]["id"]);
        Assert.Empty(await Send(Ack(edit),Cancel(2)));
    }

    [Fact]
    public async Task DuplicateDuringEdit()
    {
        var edit=await BeginEdit();
        Assert.Equal(-32600,(int)Assert.Single(await Send(Query(2)))["error"]["code"]);
        var ack=Ack(edit); ack.Result=new JsonObject { ["applied"]=true };
        Assert.Null(Assert.Single(await Send(ack))["error"]);
        Assert.Null(Assert.Single(await Send(Query(2)))["error"]);
    }

    [Fact]
    public async Task ExitDiscardsEdit()
    {
        var edit=await BeginEdit();
        Assert.Empty(await Send(new RpcMessage {Method="exit"}));
        Assert.Empty(await Send(Ack(edit)));
    }

    [Theory]
    [InlineData("[api](./dep.lua)","./dep.lua","/dep.lua")]
    [InlineData("[api](<dep.lua#L2>)","dep.lua#L2","/dep.lua#L2")]
    [InlineData("[api](./dep.lua \"title\")","./dep.lua","/dep.lua")]
    [InlineData("[outer [nested]](https://example.org/a(b))","https://example.org/a(b)","https://example.org/a(b)")]
    [InlineData("[here](#section)","#section","/main.lua#section")]
    [InlineData("`[api](./dep.lua)`",null,null)]
    [InlineData("\\[api](./dep.lua)",null,null)]
    [InlineData("[api](missing.lua)",null,null)]
    [InlineData("[api](command:other)",null,null)]
    [InlineData("[api](file:///other.lua)",null,null)]
    [InlineData("[api](./dep.lua",null,null)]
    [InlineData("<https://example.org/doc?q=1#api>","https://example.org/doc?q=1#api","/doc?q=1#api")]
    [InlineData("<HTTP://example.org/a(b)>","HTTP://example.org/a(b)","/a(b)")]
    [InlineData("<https://user@example.org/a>",null,null)]
    [InlineData("<https://example.org/a b>",null,null)]
    [InlineData("`<https://example.org>`",null,null)]
    [InlineData("\\<https://example.org>",null,null)]
    [InlineData("<file:///dep.lua>",null,null)]
    public async Task MarkdownNavigation(string body,string destination,string suffix)
    {
        File.WriteAllText(Path.Combine(root.FullName,"dep.lua"),"return {}");
        var text="--- 中文𐐀 "+body+"\nlocal a=1";
        var r=await Send(Init(),OpenMain(text),Message("textDocument/documentLink",2,new {textDocument=new {uri=MainUri}}));
        var items=r[^1]["result"].AsArray();
        if(destination==null) { Assert.Empty(items); return; }
        var item=Assert.Single(items);
        Assert.EndsWith(suffix,(string)item["target"]);
        var range=item["range"];
        Assert.Equal(destination,text[(int)range["start"]["character"]..(int)range["end"]["character"]]);
        var changed=Message("textDocument/didChange",null,new {textDocument=new {uri=MainUri,version=2},contentChanges=new[]{new {text="--- gone"}}});
        var result=await Send(changed,Message("documentLink/resolve",3,item.DeepClone()));
        Assert.Null(result[^1]["result"]["target"]);
    }

    [Theory]
    [InlineData("markdown",false)] [InlineData("plaintext",false)]
    [InlineData("markdown",true)] [InlineData("plaintext",true)]
    public async Task DeclarationDocs(string format,bool completion)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=System.Text.Json.JsonSerializer.SerializeToNode(new {hover=new {contentFormat=new[]{format}},completion=new {completionItem=new {documentationFormat=new[]{format}}}});
        var text="--- 不应出现\r\n\r\n--- 查询 **用户**\r\n--- 第二行\r\n---@param id integer\r\nlocal function fetch(id) end\r\n"+(completion?"fe":"fetch(1)");
        var r=await Send(init,OpenMain(text),Message(completion?"textDocument/completion":"textDocument/hover",2,new {textDocument=new {uri=MainUri},position=new {line=6,character=2}}));
        var result=r[^1]["result"];
        if(completion)
        {
            var candidate=Assert.Single(result["items"].AsArray(),x=>(string)x["label"]=="fetch");
            result=(await Send(Message("completionItem/resolve",3,candidate.DeepClone())))[^1]["result"];
        }
        var doc=result[completion?"documentation":"contents"];
        Assert.Equal(format,(string)doc["kind"]);
        var body=(string)doc["value"];
        Assert.EndsWith((format=="markdown"?"查询 **用户**":"查询 用户")+"\n第二行",body);
        Assert.DoesNotContain("不应出现",body);
        Assert.DoesNotContain("@param",body);
    }

    [Theory]
    [InlineData("```lua\n**保持**\n```\n后文\n~~~\n*代码*\n~~~")]
    [InlineData(".. code:: lua\n  **代码**")]
    [InlineData("    **缩进**")]
    public async Task DeclarationDocsCode(string example)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=JsonNode.Parse("""{"hover":{"contentFormat":["plaintext"]}}""");
        var block="中文𐐀 **说明**\n"+example+"\n*尾部*";
        var text="--- "+block.Replace("\n","\n--- ")+"\nlocal function fetch() end\nfetch()";
        var r=await Send(init,OpenMain(text),Message("textDocument/hover",2,new {textDocument=new {uri=MainUri},position=new {line=text.Count(c=>c=='\n'),character=2}}));
        Assert.EndsWith("中文𐐀 说明\n"+example+"\n尾部",(string)r[^1]["result"]["contents"]["value"]);
    }

    [Theory]
    [InlineData("markdown",false)]
    [InlineData("plaintext",false)]
    [InlineData("markdown",true)]
    [InlineData("plaintext",true)]
    public async Task SignatureDocs(string format,bool imported)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=System.Text.Json.JsonSerializer.SerializeToNode(new {signatureHelp=new {signatureInformation=new {documentationFormat=new[]{format}}}});
        var source="--- 查询 **用户**\n---@param id integer # **编号**\n---@param key string # 字段\nlocal function fetch(id,key) end\n";
        if(imported) File.WriteAllText(Path.Combine(root.FullName,"dep.lua"),source+"return {fetch=fetch}");
        var text=(imported?"local fetch=require('dep').fetch\n":source)+"fetch(1, 'a')";
        var r=await Send(init,OpenMain(text),Message("textDocument/signatureHelp",2,new {textDocument=new {uri=MainUri},position=new {line=text.Count(c=>c=='\n'),character=9}}));
        var result=r[^1]["result"];
        Assert.Equal(1,(int)result["activeParameter"]);
        var sig=result["signatures"][0];
        Assert.Equal(format,(string)sig["documentation"]["kind"]);
        Assert.Equal(format=="markdown"?"查询 **用户**":"查询 用户",(string)sig["documentation"]["value"]);
        Assert.Equal(format=="markdown"?"**编号**":"编号",(string)sig["parameters"][0]["documentation"]["value"]);
        Assert.Equal("字段",(string)sig["parameters"][1]["documentation"]["value"]);
    }

    [Theory]
    [InlineData("markdown")]
    [InlineData("plaintext")]
    public async Task SignatureDocsMethod(string format)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=System.Text.Json.JsonSerializer.SerializeToNode(new {signatureHelp=new {signatureInformation=new {documentationFormat=new[]{format}}}});
        var text="local t={}\n--- 查询\n---@param id integer # 编号\n---@return string name # **名称**\n---@return integer # 等级\nfunction t:fetch(id) return 'x',1 end\nt:fetch(1)";
        var r=await Send(init,OpenMain(text),Message("textDocument/signatureHelp",2,new {textDocument=new {uri=MainUri},position=new {line=6,character=8}}));
        var sig=r[^1]["result"]["signatures"][0];
        var param=Assert.Single(sig["parameters"].AsArray());
        Assert.Equal("编号",(string)param["documentation"]["value"]);
        Assert.Equal("查询\n\n@return name — "+(format=="markdown"?"**名称**":"名称")+"\n\n@return — 等级",(string)sig["documentation"]["value"]);
    }

    [Theory]
    [InlineData("'abc'",0)]
    [InlineData("true",1)]
    [InlineData("42",2)]
    public async Task SignatureDocsOverload(string arg,int active)
    {
        var text="--- 通用\n---@overload fun(x:string):string # **文本**\n---@overload fun(x:boolean):boolean\n---@overload fun(x:integer):integer # 整数\nlocal function convert(x) return x end\nconvert("+arg+")";
        var r=await Send(Init(),OpenMain(text),Message("textDocument/signatureHelp",2,new {textDocument=new {uri=MainUri},position=new {line=5,character=8}}));
        var result=r[^1]["result"];
        Assert.Equal(new[]{"文本","通用","整数","通用"},result["signatures"].AsArray().Select(s=>(string)s["documentation"]["value"]).ToArray());
        Assert.Equal(active,(int)result["activeSignature"]);
    }

    [Theory]
    [InlineData("---@generic T\n---@param value T # 泛型值","value","泛型值")]
    [InlineData("---@param ... string # 附加值","...","附加值")]
    public async Task SignatureDocsParameter(string docs,string param,string expected)
    {
        var text=docs+"\nlocal function run("+param+") end\nrun('abc')";
        var r=await Send(Init(),OpenMain(text),Message("textDocument/signatureHelp",2,new {textDocument=new {uri=MainUri},position=new {line=text.Count(c=>c=='\n'),character=4}}));
        Assert.Equal(expected,(string)r[^1]["result"]["signatures"][0]["parameters"][0]["documentation"]["value"]);
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(true,true,true)]
    [InlineData(true,false,true)]
    public async Task ExportDocs(bool completion,bool unsaved,bool empty=false)
    {
        var path=Path.Combine(root.FullName,"dep.lua");
        var source="--- 磁盘说明\nlocal function lookup(id) return id end\nreturn {fetch=lookup}";
        File.WriteAllText(path,source);
        var text="local dep=require('dep')\ndep."+(empty?"":completion?"fe":"fetch(1)");
        await Send(Init(),OpenMain(text));
        if(unsaved) await Send(Message("textDocument/didOpen",null,new {textDocument=new {uri=new Uri(path).AbsoluteUri,languageId="lua",version=1,text=source.Replace("磁盘说明","未保存说明")}}));
        var r=await Send(Message(completion?"textDocument/completion":"textDocument/hover",2,new {textDocument=new {uri=MainUri},position=new {line=1,character=empty?4:6}}));
        var result=r[^1]["result"];
        if(completion)
        {
            var item=Assert.Single(result["items"].AsArray(),x=>(string)x["label"]=="fetch");
            result=(await Send(Message("completionItem/resolve",3,item.DeepClone())))[^1]["result"];
        }
        Assert.EndsWith(unsaved?"未保存说明":"磁盘说明",(string)result[completion?"documentation":"contents"]["value"]);
    }

    [Theory]
    [InlineData("markdown",true)]
    [InlineData("plaintext",true)]
    [InlineData("markdown",false)]
    [InlineData("plaintext",false)]
    public async Task ImportDocs(string format,bool member)
    {
        foreach(var name in new[]{"AlphaApi","BetaApi"})
            File.WriteAllText(Path.Combine(root.FullName,name+".lua"),"--- **"+name+"**\nlocal function original(id) return id end\nreturn "+(member?"{fetchUser=original}":"original"));
        var init=Init();
        init.Params["capabilities"]["textDocument"]=System.Text.Json.JsonSerializer.SerializeToNode(new {completion=new {completionItem=new {documentationFormat=new[]{format}}}});
        var text="return "+(member?"fet":"Alp");
        var r=await Send(init,OpenMain(text),Message("textDocument/completion",2,new {textDocument=new {uri=MainUri},position=new {line=0,character=text.Length}}));
        var items=r[^1]["result"]["items"].AsArray().Where(c=>c["command"]!=null).ToList();
        Assert.Equal(member?2:1,items.Count);
        foreach(var item in items)
        {
            var module=(string)item["detail"];
            var resolved=(await Send(Message("completionItem/resolve",3,item.DeepClone())))[^1]["result"];
            Assert.True(JsonNode.DeepEquals(item["command"],resolved["command"]));
            Assert.Equal(format,(string)resolved["documentation"]["kind"]);
            var body=(string)resolved["documentation"]["value"];
            Assert.Contains("fun(",body);
            Assert.EndsWith(format=="markdown"?"**"+module+"**":module,body);
            resolved["data"]["target"]="file:///wrong.lua";
            var stale=(await Send(Message("completionItem/resolve",4,resolved.DeepClone())))[^1]["result"];
            Assert.Null(stale["documentation"]);
            Assert.Null(stale["command"]);
        }
    }

    [Theory]
    [InlineData("[说明][API]","API")]
    [InlineData("[Api][]","Api")]
    [InlineData("[api]","api")]
    [InlineData("![图片][api]","api")]
    [InlineData("`[api]`",null)]
    [InlineData("\\[api]",null)]
    [InlineData("[missing]",null)]
    [InlineData("[api][missing]",null)]
    [InlineData("[api](missing.lua)",null)]
    public async Task ReferenceDocs(string body,string span)
    {
        File.WriteAllText(Path.Combine(root.FullName,"dep.lua"),"return {}");
        var first="--- 中文𐐀 "+body;
        var text=first+"\r\n--- [api]: <./dep.lua#L2> \"说明\"\r\n--- [API]: #wrong\r\nlocal a=1";
        var r=await Send(Init(),OpenMain(text),Message("textDocument/documentLink",2,new {textDocument=new {uri=MainUri}}));
        var links=r[^1]["result"].AsArray();
        if(span==null) { Assert.Empty(links); return; }
        var link=Assert.Single(links);
        Assert.EndsWith("dep.lua#L2",(string)link["target"]);
        var range=link["range"];
        Assert.Equal(0,(int)range["start"]["line"]);
        Assert.Equal(span,first[(int)range["start"]["character"]..(int)range["end"]["character"]]);
    }

    [Theory]
    [InlineData("[My   API]: https://example.org/api",true)]
    [InlineData("[my api]: #section",true)]
    [InlineData("[my api]: command:bad",false)]
    [InlineData("[my api]: file:///a.lua",false)]
    [InlineData("[my api]: https://example.org/x bad title",false)]
    [InlineData("```\n--- [my api]: #hidden\n--- ```",false)]
    [InlineData("    [my api]: #hidden",false)]
    public async Task ReferenceDefinition(string definition,bool expected)
    {
        var text="--- "+definition+"\n--- [详情][my api]\nlocal a=1";
        var r=await Send(Init(),OpenMain(text),Message("textDocument/documentLink",2,new {textDocument=new {uri=MainUri}}));
        var links=r[^1]["result"].AsArray();
        if(!expected) { Assert.Empty(links); return; }
        var link=Assert.Single(links);
        Assert.Equal(1,(int)link["range"]["start"]["line"]);
        var change=Message("textDocument/didChange",null,new {textDocument=new {uri=MainUri,version=2},contentChanges=new[]{new {text="--- [my api]: #new\n--- [详情][my api]\nlocal a=1"}}});
        var resolved=await Send(change,Message("documentLink/resolve",3,link.DeepClone()));
        Assert.Null(resolved[^1]["result"]["target"]);
    }

    [Theory]
    [InlineData("查看 [**接口**](./dep.lua \"标题\")","查看 接口")]
    [InlineData("[one](a(b)) 和 [two](<x y>)","one 和 two")]
    [InlineData("`[code](x)` [正文](y)","`[code](x)` 正文")]
    [InlineData("<https://example.org/api>","https://example.org/api")]
    [InlineData("[不完整](a","[不完整](a")]
    [InlineData("\\[保留](a)","\\[保留](a)")]
    [InlineData("中文𐐀 [标签](dir/**x**.lua)","中文𐐀 标签")]
    [InlineData("## **标题** ##","标题")]
    [InlineData("###### 中文𐐀","中文𐐀")]
    [InlineData("####### 普通文本","####### 普通文本")]
    [InlineData("#无空格","#无空格")]
    [InlineData("# C#","C#")]
    [InlineData("    # **代码**","    # **代码**")]
    [InlineData("> ## 引用标题","> 引用标题")]
    [InlineData("1. ## 列表标题","1. 列表标题")]
    public async Task PlainLinkDocs(string input,string expected)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=JsonNode.Parse("""{"hover":{"contentFormat":["plaintext"]}}""");
        var text="--- "+input+"\nlocal function fetch() end\nfetch()";
        var r=await Send(init,OpenMain(text),Message("textDocument/hover",2,new {textDocument=new {uri=MainUri},position=new {line=2,character=2}}));
        Assert.EndsWith("\n\n"+expected,(string)r[^1]["result"]["contents"]["value"]);
    }

    [Theory]
    [InlineData("**第一行\n第二行**","第一行\n第二行")]
    [InlineData("*开头\n**中间**\n末尾*","开头\n中间\n末尾")]
    [InlineData("> *开头\n> 末尾*","> 开头\n> 末尾")]
    [InlineData("- *第一项\n- 第二项*","- *第一项\n- 第二项*")]
    [InlineData("*前段\n\n后段*","*前段\n\n后段*")]
    [InlineData("查看 [**接口**][api]\n[API]: ./dep.lua","查看 接口")]
    [InlineData("[api]: <./a.lua>\n[api][] 和 [api]","api 和 api")]
    [InlineData("[x][missing]\n[x]: a.lua","[x][missing]")]
    [InlineData("`[x]` [x]\n[x]: a.lua\n结束","`[x]` x\n结束")]
    [InlineData("[x]\n```\n[x]: a.lua\n```","[x]\n```\n[x]: a.lua\n```")]
    [InlineData("[a] [b]\n[a]: a.lua\n[b]: b.lua","a b")]
    public async Task ParagraphDocs(string input,string expected)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=JsonNode.Parse("""{"hover":{"contentFormat":["plaintext"]}}""");
        var text="--- "+input.Replace("\n","\r\n--- ")+"\r\nlocal function fetch() end\r\nfetch()";
        var r=await Send(init,OpenMain(text),Message("textDocument/hover",2,new {textDocument=new {uri=MainUri},position=new {line=text.Count(c=>c=='\n'),character=2}}));
        Assert.EndsWith("\n\n"+expected,(string)r[^1]["result"]["contents"]["value"]);
    }

    [Theory]
    [InlineData("```lua","","```",true)]
    [InlineData("~~~LuaJIT","","~~~",true)]
    [InlineData("```{code-block} lua","","```",true)]
    [InlineData(".. code-block:: lua","    ","结束",true)]
    [InlineData(".. sourcecode:: lua","  ","结束",true)]
    [InlineData("> ```lua","> ","> ```",true)]
    [InlineData("- ```lua","  ","  ```",true)]
    [InlineData("```python","","```",false)]
    [InlineData("```luaX","","```",false)]
    [InlineData("```lua","","```",false,false)]
    public async Task ExampleTokens(string open,string pad,string close,bool highlight,bool enabled=true)
    {
        var lines=new[]{"--- "+open,"--- "+pad+"local x = '中文𐐀'; print(42) -- note","--- "+pad+"local s = [[first","--- "+pad+"last]]","--- "+close,"local real=3"};
        var settings=new {semanticTokens=new {renderDocumentationMarkup=enabled}};
        var r=await Send(Init(),Message("workspace/didChangeConfiguration",null,new {settings}),OpenMain(string.Join("\r\n",lines)),Message("textDocument/semanticTokens/full",2,new {textDocument=new {uri=MainUri}}));
        var data=r[^1]["result"]["data"].AsArray().Select(x=>(int)x).ToArray();
        int row=0,col=0,end=0;
        var tokens=new List<(int,string,int)>();
        for(int i=0;i<data.Length;i+=5)
        {
            row+=data[i];
            if(data[i]!=0) col=end=0;
            col+=data[i+1];
            Assert.True(col>=end);
            end=col+data[i+2];
            tokens.Add((row,lines[row][col..end],data[i+3]));
        }
        Assert.Contains((5,"local",9),tokens);
        Assert.Equal(highlight,tokens.Contains((1,"local",9)));
        if(!highlight) return;
        Assert.Contains((1,"x",6),tokens);
        Assert.Contains((1,"=",13),tokens);
        Assert.Contains((1,"'中文𐐀'",11),tokens);
        Assert.Contains((1,"print",8),tokens);
        Assert.Contains((1,"42",12),tokens);
        Assert.Contains((1,"-- note",10),tokens);
        Assert.Contains((2,"[[first",11),tokens);
        Assert.Contains((3,"last]]",11),tokens);
    }

    [Theory]
    [InlineData("\n",false)]
    [InlineData("\r\n",false)]
    [InlineData("\n",true)]
    [InlineData("\r\n",true)]
    public async Task MultilineTokens(string newline,bool rangeOnly)
    {
        var text=string.Join(newline,"local s=[[中文","𐐀abc","","end]]");
        var range=new {start=new {line=1,character=2},end=new {line=3,character=3}};
        var r=await Send(Init(),OpenMain(text),Message("textDocument/semanticTokens/"+(rangeOnly?"range":"full"),2,new {textDocument=new {uri=MainUri},range}));
        var data=r[^1]["result"]["data"].AsArray().Select(x=>(int)x).ToArray();
        if(rangeOnly) Assert.Equal(new[]{1,2,3,11,0,2,0,3,11,0},data);
        else
        {
            int row=0,column=0;
            var parts=new List<(int,int,int)>();
            foreach(var t in data.Chunk(5))
            {
                row+=t[0]; column=t[0]==0?column+t[1]:t[1];
                if(t[3]==11) parts.Add((row,column,t[2]));
            }
            Assert.Equal(new[]{(0,8,4),(1,0,5),(3,0,5)},parts);
        }
    }

    [Theory]
    [InlineData(-1,2)]
    [InlineData(3,1)]
    [InlineData(1,-1)]
    [InlineData(2,2)]
    public async Task SemanticRangeBounds(int a,int b)
    {
        var range=new {start=new {line=0,character=a},end=new {line=0,character=b}};
        var replies=await Send(Init(),OpenMain("local x=1"),Message("textDocument/semanticTokens/range",2,new {textDocument=new {uri=MainUri},range}));
        if(a==b) Assert.Empty(replies[^1]["result"]["data"].AsArray());
        else Assert.Equal(-32602,(int)replies[^1]["error"]["code"]);
    }

    private RpcMessage DeltaInit()
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=JsonNode.Parse("""{"semanticTokens":{"requests":{"full":{"delta":true}}}}""");
        return init;
    }

    [Theory]
    [InlineData("local x=1","local x=1")]
    [InlineData("local x=1","local x='abc'")]
    [InlineData("local x=1","")]
    [InlineData("","local x=1")]
    [InlineData("local x=1\nlocal y=2","-- 中文𐐀\r\nlocal x=1\r\nlocal y=2")]
    [InlineData("--- ```lua\n--- return 42\n--- ```","--- ```lua\n--- return 'x'\n--- ```")]
    public async Task TokenDelta(string before,string after)
    {
        var doc=new {uri=MainUri};
        RpcMessage Full(int id)=>Message("textDocument/semanticTokens/full",id,new {textDocument=doc});
        var r=await Send(DeltaInit(),OpenMain(before),Full(2));
        Assert.True((bool)r[0]["result"]["capabilities"]["semanticTokensProvider"]["full"]["delta"]);
        var previous=r[^1]["result"];
        var data=previous["data"].AsArray().Select(x=>(int)x).ToList();
        var change=Message("textDocument/didChange",null,new {textDocument=new {uri=MainUri,version=2},contentChanges=new[]{new {text=after}}});
        var delta=Message("textDocument/semanticTokens/full/delta",3,new {textDocument=doc,previousResultId=(string)previous["resultId"]});
        var updated=(await Send(change,delta))[^1]["result"];
        Assert.NotNull(updated["resultId"]);
        var edits=updated["edits"].AsArray();
        if(before==after) Assert.Empty(edits); else Assert.Single(edits);
        foreach(var edit in edits)
        {
            int start=(int)edit["start"];
            data.RemoveRange(start,(int)edit["deleteCount"]);
            if(edit["data"] is JsonArray insert) data.InsertRange(start,insert.Select(x=>(int)x));
        }
        var actual=(await Send(Full(4)))[^1]["result"]["data"].AsArray();
        Assert.Equal(actual.Select(x=>(int)x),data);
    }

    [Theory]
    [InlineData("range")]
    [InlineData("close")]
    [InlineData("unknown")]
    [InlineData("other")]
    [InlineData("invalid")]
    [InlineData("stale")]
    public async Task TokenDeltaSnapshot(string action)
    {
        var doc=new {uri=MainUri};
        var full=Message("textDocument/semanticTokens/full",2,new {textDocument=doc});
        var r=await Send(DeltaInit(),OpenMain("local n=42"),full);
        var original=r[^1]["result"];
        object previous=(string)original["resultId"];
        if(action=="range")
        {
            var range=new {start=new {line=0,character=0},end=new {line=0,character=5}};
            var partial=await Send(Message("textDocument/semanticTokens/range",3,new {textDocument=doc,range}));
            Assert.Null(partial[^1]["result"]["resultId"]);
        }
        if(action=="close") await Send(Message("textDocument/didClose",null,new {textDocument=doc}),OpenMain("local n=42"));
        if(action=="unknown") previous="not-a-snapshot";
        if(action=="invalid") previous=123;
        if(action=="stale") await Send(full);
        if(action=="other")
        {
            doc=new {uri=new Uri(Path.Combine(root.FullName,"other.lua")).AbsoluteUri};
            await Send(Message("textDocument/didOpen",null,new {textDocument=new {uri=doc.uri,text="local n=42",languageId="lua",version=1}}));
        }
        var reply=(await Send(Message("textDocument/semanticTokens/full/delta",4,new {textDocument=doc,previousResultId=previous})))[^1];
        if(action=="invalid") { Assert.Equal(-32602,(int)reply["error"]["code"]); return; }
        var result=reply["result"];
        if(action=="range") Assert.Empty(result["edits"].AsArray());
        else Assert.True(JsonNode.DeepEquals(original["data"],result["data"]));
        var next=(await Send(Message("textDocument/semanticTokens/full/delta",5,new {textDocument=doc,previousResultId=(string)result["resultId"]})))[^1]["result"];
        Assert.Empty(next["edits"].AsArray());
    }

    [Theory]
    [InlineData("json","{\"ok\":true}","true",9)]
    [InlineData("Json","[null,-1.25e+3]","-1.25e+3",12)]
    [InlineData("json","{\"中文𐐀\":\"a\\\"b\"}","\"a\\\"b\"",11)]
    [InlineData("sql","select COUNT(*) FROM users","COUNT",8)]
    [InlineData("Sql","SELECT 'it''s' AS title","'it''s'",11)]
    [InlineData("sql","CREATE TABLE x (id INTEGER)","INTEGER",1)]
    [InlineData("sql","SELECT :name -- note",":name",6)]
    [InlineData("sql","/* first\nsecond */ SELECT 1","second */",10)]
    [InlineData("protobuf","message User { string id = 1; }","string",1)]
    [InlineData("Protobuf","repeated int32 ids = 2;","repeated",9)]
    [InlineData("protobuf","// example","// example",10)]
    [InlineData("Shell","echo ${HOME}","${HOME}",6)]
    [InlineData("shell","if true; then echo ok; fi","echo",8)]
    [InlineData("shell","echo 'ok' # comment","# comment",10)]
    [InlineData("vim","let g:name = 'abc'","g:name",6)]
    [InlineData("vimscript","call MyFunc(1)","MyFunc",8)]
    [InlineData("vim","\" description","\" description",10)]
    [InlineData("sql","COUNT SUM AVG","AVG",8)]
    [InlineData("sql","select cOuNt","cOuNt",8)]
    [InlineData("sql","SELECT 0xFF, 1.23e-4","1.23e-4",12)]
    [InlineData("sql","SELECT @param1, :param2","@param1",6)]
    [InlineData("sql","SELECT a::integer","::",13)]
    [InlineData("sql","SELECT $$a -- b$$","$$a -- b$$",11)]
    [InlineData("sql","SELECT $tag$a\n'b'$tag$","'b'$tag$",11)]
    [InlineData("sql","SELECT $1","$1",6)]
    [InlineData("protobuf","option x=-0xFF;","-0xFF",12)]
    [InlineData("protobuf","option x=1.5e-10;","1.5e-10",12)]
    [InlineData("vim","function! s:Run()","s:Run",8)]
    [InlineData("vim","let x = &l:number","&l:number",6)]
    [InlineData("vim","echo $HOME","$HOME",6)]
    [InlineData("vim","if a:name =~# 'test'","=~#",13)]
    [InlineData("shell","echo $?","$?",6)]
    [InlineData("shell","echo $@","$@",6)]
    [InlineData("shell","echo ${name:-${fallback}}","${name:-${fallback}}",6)]
    [InlineData("shell","cat <<EOF\n# text\nEOF\necho ok","# text",11)]
    [InlineData("shell","cat <<'END'\n$HOME\nEND\necho ok","$HOME",11)]
    [InlineData("shell","cat <<-EOF\n\ttext\n\tEOF\necho ok","echo",8)]
    [InlineData("shell","cat <<EOF\nEOF_extra\nEOF","EOF_extra",11)]
    [InlineData("shell","cat <<A <<B\none\nA\ntwo\nB","two",11)]
    [InlineData("shell","cat <<EOF\nnot closed","not closed",11)]
    [InlineData("shell","cat <<< $HOME","$HOME",6)]
    public async Task ForeignExample(string lang,string code,string expected,int kind)
    {
        var text="--- ```"+lang+"\n--- "+code.Replace("\n","\n--- ")+"\n--- ```\nlocal n=0";
        var lines=text.Split('\n');
        var r=await Send(Init(),OpenMain(text),Message("textDocument/semanticTokens/full",2,new {textDocument=new {uri=MainUri}}));
        var data=r[^1]["result"]["data"].AsArray().Select(n=>(int)n);
        var matches=new List<(string,int)>();
        int row=0,col=0;
        foreach(var t in data.Chunk(5))
        {
            row+=t[0]; col=t[0]==0?col+t[1]:t[1];
            if(row>0 && row<lines.Length-2) matches.Add((lines[row].Substring(col,t[2]),t[3]));
        }
        Assert.Contains((expected,kind),matches);
    }

    [Theory]
    [InlineData(".. code-block:: lua","   :linenos:\n   :caption: 示例\n\n   ::retry::\n   return 1","retry",6)]
    [InlineData(".. code:: sql","   :name: query\n\n   :user_id"," :user_id",6)]
    [InlineData(".. sourcecode:: lua","   :caption: test\n      extended\n\n   local n=1","local",9)]
    [InlineData("```{code-block} lua",":linenos:\n:caption: text\n\nlocal x=1","local",9)]
    [InlineData("~~~{code} sql",":name: example\n\nSELECT 1","SELECT",9)]
    [InlineData("```{code-block} lua","---\ncaption: hello\nlinenos: true\n---\nreturn 1","return",9)]
    [InlineData("```{code} lua",":linenos:\n\n::again::","again",6)]
    [InlineData(".. code-block:: sql","   :param"," :param",6)]
    [InlineData(":::{code-block} lua",":linenos:\n\nlocal x=1","local",9)]
    [InlineData(":::{code} sql","SELECT :uid",":uid",6)]
    [InlineData(":::{code-block} json","{\"key\":true}","true",9)]
    public async Task DirectiveTokens(string open,string body,string expected,int kind)
    {
        var close=open.StartsWith("..")?"正文":open[..3];
        var lines=(open+"\n"+body+"\n"+close).Split('\n').Select(s=>"--- "+s).ToArray();
        var r=await Send(Init(),OpenMain(string.Join("\r\n",lines)+"\r\nlocal actual=0"),Message("textDocument/semanticTokens/full",2,new {textDocument=new {uri=MainUri}}));
        int row=0,col=0;
        var found=new List<(string,int)>();
        foreach(var t in r[^1]["result"]["data"].AsArray().Select(n=>(int)n).Chunk(5))
        {
            row+=t[0]; col=t[0]==0?col+t[1]:t[1];
            if(row>0 && row<lines.Length-1 && t[3]!=10) found.Add((lines[row].Substring(col,t[2]),t[3]));
        }
        Assert.DoesNotContain(found,x=>x.Item1 is "name" or "caption" or "linenos" or "extended");
        Assert.Contains((expected.Trim(),kind),found);
    }

    [Fact]
    public async Task ReloadLoaderLinks()
    {
        var path = Path.Combine(root.FullName, "dep.lua");
        File.WriteAllText(path, "return {}");
        RpcMessage Links(int id) => Message("textDocument/documentLink", id, new {textDocument=new {uri=MainUri}});
        RpcMessage Loaders(params string[] names) => Message("workspace/didChangeConfiguration", null,
            new {settings=new {runtime=new {requireLikeFunction=names}}});
        var replies = await Send(Init(), OpenMain("local d=import('dep')"), Links(2), Loaders("import"), Links(3), Loaders(), Links(4));
        JsonArray Result(int id) => replies.Single(r => r["id"]?.ToString()==id.ToString())["result"].AsArray();
        Assert.Empty(Result(2));
        Assert.Equal(new Uri(path).AbsoluteUri, (string)Assert.Single(Result(3))["target"]);
        Assert.Empty(Result(4));
    }

    [Fact]
    public async Task ConfiguredAutoRequire()
    {
        File.WriteAllText(Path.Combine(root.FullName,".emmyrc.json"),
            """{"runtime.requireLikeFunction":["import"],"completion":{"autoRequireFunction":"import","autoRequireSeparator":"/"}}""");
        var path=Path.Combine(root.CreateSubdirectory("game").FullName,"dep.lua");
        File.WriteAllText(path,"return {run=function() end}");
        var r=await Send(Init(),OpenMain("local old=import('old')\r\nprint(1)"),Execute("emmy.auto.require",MainUri,new Uri(path).AbsoluteUri,new {line=1,character=2},"dep","run"));
        var edit=Assert.Single(r[^1]["result"]["changes"][MainUri].AsArray());
        Assert.Equal("local run = import(\"game/dep\").run\r\n",(string)edit["newText"]);
        Assert.Equal(1,(int)edit["range"]["start"]["line"]);
    }
    sealed class IdleInput(Task release) : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {
            var count=await base.ReadAsync(buffer,ct);
            if(count==0) await release.WaitAsync(ct);
            return count;
        }
    }
    sealed class DeadlineOutput(TaskCompletionSource release, string signal="-32803") : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default)
        {
            await base.WriteAsync(buffer,ct);
            if(Encoding.UTF8.GetString(ToArray()).Contains(signal)) release.TrySetResult();
        }
    }
    [Fact]
    public async Task WatchTimeoutReplacesRegistration()
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var input=new IdleInput(release.Task);
        using var output=new DeadlineOutput(release,"client/unregisterCapability");
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        foreach(var msg in new[]{Init(),Ready()}) await LspIo.WriteMessageAsync(input,msg,limit.Token);
        input.Position=0;
        var host=new LspServer {WatchReplyTimeout=TimeSpan.FromMilliseconds(100)};
        await host.RunAsync(input,output,limit.Token);
        output.Position=0;
        var replies=new List<JsonNode>();
        while(await LspIo.ReadMessageAsync(output,limit.Token) is string raw) replies.Add(JsonNode.Parse(raw));
        var registrations=replies.Where(r=>(string)r["method"]=="client/registerCapability").ToList();
        Assert.Equal(2,registrations.Count);
        Assert.NotEqual((string)registrations[0]["id"],(string)registrations[1]["id"]);
        var retire=Assert.Single(replies,r=>(string)r["method"]=="client/unregisterCapability");
        Assert.Equal((string)registrations[0]["id"],(string)retire["params"]["unregisterations"][0]["id"]);
    }

    [Fact]
    public async Task TimeoutWithIdleClient()
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var input=new IdleInput(release.Task);
        using var output=new DeadlineOutput(release);
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var init=Init(); init.Params["capabilities"]["workspace"]["applyEdit"]=true;
        foreach(var msg in new[]{init,OpenMain("x=1"),Execute("emmy.fix.format",MainUri),Query(4)})
            await LspIo.WriteMessageAsync(input,msg,limit.Token);
        input.Position=0;
        var host=new LspServer {EditReplyTimeout=TimeSpan.FromMilliseconds(50)};
        await host.RunAsync(input,output,limit.Token);
        output.Position=0;
        var replies=new List<JsonNode>();
        while(await LspIo.ReadMessageAsync(output,limit.Token) is string raw) replies.Add(JsonNode.Parse(raw));
        var apply=Assert.Single(replies,r=>(string)r["method"]=="workspace/applyEdit");
        var cancel=Assert.Single(replies,r=>(string)r["method"]=="$/cancelRequest");
        Assert.Equal((string)apply["id"],(string)cancel["params"]["id"]);
        Assert.Equal(-32803,(int)Assert.Single(replies,r=>r["id"]?.ToString()=="2")["error"]["code"]);
        Assert.Null(Assert.Single(replies,r=>r["id"]?.ToString()=="4")["error"]);
    }

    sealed class Input : MemoryStream
    {
        public TaskCompletionSource Drained=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {
            var n=await base.ReadAsync(buffer,ct);
            if(n==0) Drained.TrySetResult();
            return n;
        }
    }
    sealed class Output(Task ready) : MemoryStream
    {
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken ct=default)
        {
            await ready.WaitAsync(TimeSpan.FromSeconds(5),ct);
            await base.WriteAsync(buffer,ct);
        }
    }
    async Task<List<JsonNode>> Send(params RpcMessage[] messages)
    {
        using var input=new Input(); using var output=new Output(input.Drained.Task);
        foreach(var msg in messages) await LspIo.WriteMessageAsync(input,msg,default);
        input.Position=0; await server.RunAsync(input,output); output.Position=0;
        var replies=new List<JsonNode>();
        while(await LspIo.ReadMessageAsync(output,default) is string raw) replies.Add(JsonNode.Parse(raw));
        return replies;
    }
    RpcMessage Init()=>new(){Id=1,Method="initialize",Params=new JsonObject {
        ["rootUri"]=new Uri(root.FullName).AbsoluteUri,
        ["capabilities"]=JsonNode.Parse("""{"workspace":{"didChangeWatchedFiles":{"dynamicRegistration":true}}}""")}};
    static RpcMessage Ready()=>new(){Method="initialized"};
    static RpcMessage Configure(string ext)=>new(){Method="workspace/didChangeConfiguration",Params=System.Text.Json.JsonSerializer.SerializeToNode(new {settings=new {runtime=new {extensions=new[]{ext}}}})};
    static RpcMessage Ack(JsonNode request,bool fail=false)=>new(){Id=request["id"].DeepClone(),Error=fail?new RpcError{Code=-32603,Message="denied"}:null};
    static RpcMessage Query(JsonNode id)=>new(){Id=id,Method="emmy/gutter/detail",Params=new JsonObject{["data"]="Missing"}};
    static RpcMessage Cancel(JsonNode id)=>new(){Method="$/cancelRequest",Params=new JsonObject{["id"]=id}};
    [Theory][InlineData(true)][InlineData(false)]
    public async Task CancelOnlyMatchingId(bool numeric)
    {
        JsonNode id=numeric?JsonValue.Create(2):JsonValue.Create("2");
        var r=await Send(Init(),Query(2),Query("2"),Cancel(id),Cancel(id.DeepClone()));
        Assert.Equal(3,r.Count); var cancelled=r[numeric?1:2];
        Assert.True(JsonNode.DeepEquals(id,cancelled["id"])); Assert.Equal(-32800,(int)cancelled["error"]["code"]);
        Assert.True(r[numeric?2:1].AsObject().ContainsKey("result"));
        Assert.True(Assert.Single(await Send(Query(id.DeepClone()))).AsObject().ContainsKey("result"));
    }
    [Fact] public async Task EarlyCancellationDoesNotPoisonFutureRequest()
    {
        var r=await Send(Init(),Cancel(4),Query(4)); Assert.Equal(2,r.Count); Assert.True(r[1].AsObject().ContainsKey("result"));
    }
    [Fact] public async Task ReplaceAfterAck()
    {
        var old=(await Send(Init(),Ready()))[1]; Assert.Empty(await Send(Configure("luau")));
        var next=Assert.Single(await Send(Ack(old)));
        Assert.Contains("**/*.luau",next.ToJsonString()); Assert.Empty(await Send(Ack(old)));
        var remove=Assert.Single(await Send(Ack(next)));
        Assert.Equal("client/unregisterCapability",(string)remove["method"]);
        Assert.Equal((string)old["params"]["registrations"][0]["id"],(string)remove["params"]["unregisterations"][0]["id"]);
        Assert.Empty(await Send(Ack(remove),Configure("luau")));
        var shorter=Assert.Single(await Send(Configure("lua"))); Assert.DoesNotContain("luau",shorter.ToJsonString());
    }
    [Fact] public async Task FailedRegistrationCanRetry()
    {
        var old=(await Send(Init(),Ready()))[1]; Assert.Empty(await Send(Ack(old,true)));
        var retry=Assert.Single(await Send(Ready())); Assert.NotEqual((string)old["id"],(string)retry["id"]);
        Assert.Empty(await Send(Ack(retry),Ready()));
    }
    [Fact] public async Task FailedRetirementRetriesSameRegistration()
    {
        var old=(await Send(Init(),Ready()))[1]; var next=Assert.Single(await Send(Ack(old),Configure("luau")));
        var retire=Assert.Single(await Send(Ack(next))); var retry=Assert.Single(await Send(Ack(retire,true),Ready()));
        Assert.True(JsonNode.DeepEquals(retire["params"],retry["params"])); Assert.NotEqual((string)retire["id"],(string)retry["id"]);
        Assert.Empty(await Send(Ack(retry),Ready()));
    }
    [Theory]
    [InlineData("plaintext","markdown")]
    [InlineData("markdown","plaintext")]
    [InlineData("plaintext","plaintext")]
    [InlineData("markdown","markdown")]
    public async Task IndependentDocumentationPreferences(string hover,string completion)
    {
        var init=Init();
        string[] Formats(string first)=>["other",first,first=="markdown"?"plaintext":"markdown"];
        init.Params["capabilities"]["textDocument"]=System.Text.Json.JsonSerializer.SerializeToNode(new {
            hover=new {contentFormat=Formats(hover)},completion=new {completionItem=new {documentationFormat=Formats(completion)}}});
        var uri=new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
        const string text="local value=1\nmath.ra";
        RpcMessage Msg(string method,JsonNode id,object args)=>new(){Method=method,Id=id,Params=System.Text.Json.JsonSerializer.SerializeToNode(args)};
        var r=await Send(init,Msg("textDocument/didOpen",null,new {textDocument=new {uri,version=1,text,languageId="lua"}}),
            Msg("textDocument/hover",2,new {textDocument=new {uri},position=new {line=0,character=7}}),
            Msg("completionItem/resolve",3,new {label="random",data=new {uri,offset=text.Length}}));
        void Check(JsonNode data,string kind,string name)
        {
            Assert.Equal(kind,(string)data["kind"]); var value=(string)data["value"];
            Assert.Contains(name,value); Assert.Equal(kind=="markdown",value.StartsWith("```lua\n",StringComparison.Ordinal));
            Assert.Equal(kind=="markdown",value.EndsWith("\n```",StringComparison.Ordinal));
        }
        Check(r[^2]["result"]["contents"],hover,"value"); Check(r[^1]["result"]["documentation"],completion,"random");
    }
    static RpcMessage Message(string method,int? id,object args)=>new(){Method=method,Id=id.HasValue?JsonValue.Create(id.Value):null,Params=System.Text.Json.JsonSerializer.SerializeToNode(args)};
    [Theory][InlineData(true,true)][InlineData(true,false)][InlineData(false,true)][InlineData(false,false)]
    public async Task ResolveCurrentNavigation(bool lens,bool renamed)
    {
        File.WriteAllText(Path.Combine(root.FullName,"dep.lua"),"return {}");
        File.WriteAllText(Path.Combine(root.FullName,"alt.lua"),"return {}");
        var uri=new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
        var text=lens?"local function foo() end\nfoo()":"require('dep')";
        var kind=lens?"codeLens":"documentLink"; var field=lens?"command":"target";
        var r=await Send(Init(),Message("textDocument/didOpen",null,new {textDocument=new {uri,text,version=1,languageId="lua"}}),Message("textDocument/"+kind,2,new {textDocument=new {uri}}));
        var item=Assert.Single(r[^1]["result"].AsArray()).AsObject(); Assert.True(item.Remove(field));
        var changed=renamed?text.Replace("foo","bar").Replace("dep","alt"):text+(lens?"\nfoo()":"\n-- note");
        var replies=await Send(Message("textDocument/didChange",null,new {textDocument=new {uri,version=2},contentChanges=new[]{new {text=changed}}}),Message(kind+"/resolve",3,item));
        var result=replies[^1]["result"]; Assert.NotNull(result);
        if(renamed) Assert.Null(result[field]);
        else if(lens) Assert.Equal("2 references",(string)result[field]["title"]);
        else Assert.EndsWith("/dep.lua",(string)result[field]);
    }
    [Theory][InlineData(false)][InlineData(true)]
    public async Task UnchangedDiagnostics(bool workspace)
    {
        var uri=new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
        var r=await Send(Init(),Message("textDocument/didOpen",null,new {textDocument=new {uri,text="return require('missing')",version=1,languageId="lua"}}),Message("textDocument/diagnostic",2,new {textDocument=new {uri}}));
        var id=(string)r[^1]["result"]["resultId"];
        var reply=Assert.Single(await Send(workspace?Message("workspace/diagnostic",3,new {previousResultIds=new[]{new {uri,value=id}}}):Message("textDocument/diagnostic",3,new {textDocument=new {uri},previousResultId=id})));
        var report=workspace?Assert.Single(reply["result"]["items"].AsArray()):reply["result"];
        Assert.Equal("unchanged",(string)report["kind"]); Assert.Equal(id,(string)report["resultId"]); Assert.Null(report["items"]);
    }
    [Theory][InlineData(true,true,2)][InlineData(true,false,1)][InlineData(false,true,1)][InlineData(false,false,0)]
    public async Task ScopedHints(bool localHint,bool paramHint,int count)
    {
        var uri=new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
        const string text="local function f(value) end\ndo\nlocal x=1\nf(2)\nend";
        var range=new {start=new {line=2,character=0},end=new {line=4,character=0}};
        var replies=await Send(Init(),Message("workspace/didChangeConfiguration",null,new {settings=new {hint=new {localHint,paramHint}}}),
            Message("textDocument/didOpen",null,new {textDocument=new {uri,text,version=1,languageId="lua"}}),Message("textDocument/inlayHint",2,new {textDocument=new {uri},range}));
        var hints=replies[^1]["result"].AsArray(); Assert.Equal(count,hints.Count);
        foreach(var hint in hints)
        {
            var resolved=Assert.Single(await Send(Message("inlayHint/resolve",3,hint)))["result"];
            Assert.Contains((int)hint["kind"]==1?"x:":"value:",(string)resolved["tooltip"]);
        }
    }
    [Fact] public async Task DisableHintsAfterRequest()
    {
        var uri=new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
        var replies=await Send(Init(),Message("textDocument/didOpen",null,new {textDocument=new {uri,text="local x=1",version=1,languageId="lua"}}),Message("textDocument/inlayHint",2,new {textDocument=new {uri}}));
        var hint=Assert.Single(replies[^1]["result"].AsArray());
        var changed=await Send(Message("workspace/didChangeConfiguration",null,new {settings=new {hint=new {enable=false}}}),Message("inlayHint/resolve",3,hint),Message("textDocument/inlayHint",4,new {textDocument=new {uri}}));
        Assert.Null(changed[^2]["result"]["tooltip"]); Assert.Empty(changed[^1]["result"].AsArray());
    }
    string MainUri=>new Uri(Path.Combine(root.FullName,"main.lua")).AbsoluteUri;
    RpcMessage OpenMain(string text)=>Message("textDocument/didOpen",null,new {textDocument=new {uri=MainUri,text,languageId="lua",version=1}});
    static RpcMessage Execute(string command,params object[] arguments)=>Message("workspace/executeCommand",2,new {command,arguments});
    [Theory][InlineData("line",1,"  ---@diagnostic disable-next-line: undefined-global\r\n")][InlineData("file",0,"---@diagnostic disable: undefined-global\r\n")]
    public async Task DisableDirective(string action,int line,string expected)
    {
        var r=await Send(Init(),OpenMain("do\r\n  print(missing)\r\nend"),Execute("emmy.disable.code",action,MainUri,new {start=new {line=1,character=3}},"undefined-global"));
        var edit=Assert.Single(r[^1]["result"]["changes"][MainUri].AsArray());
        Assert.Equal(line,(int)edit["range"]["start"]["line"]); Assert.Equal(expected,(string)edit["newText"]);
    }
    [Theory][InlineData("","local dep = require(\"dep\")\n")][InlineData("run","local run = require(\"dep\").run\n")]
    public async Task AutoRequire(string member,string expected)
    {
        var path=Path.Combine(root.FullName,"dep.lua"); File.WriteAllText(path,"return {run=function() end}");
        var r=await Send(Init(),OpenMain("local old=require('old')\nprint(1)"),Execute("emmy.auto.require",MainUri,new Uri(path).AbsoluteUri,new {line=1,character=2},"dep",member));
        var edit=Assert.Single(r[^1]["result"]["changes"][MainUri].AsArray()); Assert.Equal(expected,(string)edit["newText"]);
        Assert.Equal(1,(int)edit["range"]["start"]["line"]);
    }
    [Theory][InlineData("{}")][InlineData("{\"doc\":{}}")][InlineData("{\"doc.knownTags\":[\"prior\"]}")][InlineData("{/* 中文 */\"doc\":{\"knownTags\":[\"prior\",],},}")]
    public async Task ConfigInsert(string text)
    {
        var path=Path.Combine(root.FullName,".emmyrc.jsonc"); File.WriteAllText(path,text);
        var r=await Send(Init(),Execute("emmy.add.doctag","custom"));
        var edit=Assert.Single(r[^1]["result"]["changes"][new Uri(path).AbsoluteUri].AsArray());
        var updated=text.Insert((int)edit["range"]["start"]["character"],(string)edit["newText"]);
        var config=LuaAnalyzer.Analysis.ProjectConfig.Parse(updated); Assert.Contains("custom",config.KnownTags);
        if(text.Contains("prior")) Assert.Contains("prior",config.KnownTags);
        Assert.Equal(text,File.ReadAllText(path)); File.WriteAllText(path,updated);
        Assert.Empty(Assert.Single(await Send(Execute("emmy.add.doctag","custom")))["result"].AsObject());
    }
    [Fact] public async Task NewProjectConfig()
    {
        var r=await Send(Init(),Execute("emmy.disable.code","project",0,new {},"undefined-global"));
        var ops=r[^1]["result"]["documentChanges"].AsArray(); Assert.Equal("create",(string)ops[0]["kind"]);
        var json=(string)ops[1]["edits"][0]["newText"]; Assert.Contains("undefined-global",LuaAnalyzer.Analysis.ProjectConfig.Parse(json).DisabledDiagnostics);
        Assert.False(File.Exists(Path.Combine(root.FullName,".emmyrc.json")));
    }
    [Theory][InlineData("success")][InlineData("refused")][InlineData("error")][InlineData("malformed")]
    public async Task ApplyFormatting(string outcome)
    {
        var init=Init(); init.Params["capabilities"]["workspace"]["applyEdit"]=true;
        var r=await Send(init,OpenMain("x=1"),Execute("emmy.fix.format",MainUri));
        var apply=r[^1]; Assert.Equal("workspace/applyEdit",(string)apply["method"]);
        Assert.Equal(2,apply["params"]["edit"]["changes"][MainUri].AsArray().Count);
        Assert.DoesNotContain(r,x=>x["id"]?.ToString()=="2");
        var ack=Ack(apply,outcome=="error");
        if(outcome!="malformed") ack.Result=new JsonObject { ["applied"]=outcome=="success",["failureReason"]="declined" };
        var response=Assert.Single(await Send(ack,ack)); Assert.Equal(2,(int)response["id"]);
        if(outcome=="success") { Assert.True(response.AsObject().ContainsKey("result")); Assert.Null(response["result"]); }
        else
        {
            Assert.Equal(-32803,(int)response["error"]["code"]);
            Assert.Equal(outcome switch {"refused"=>"declined","error"=>"denied",_=>"Workspace edit not applied"},(string)response["error"]["message"]);
        }
    }
    [Theory][InlineData("emmy.add.doctag","a\nb")][InlineData("other","bad")][InlineData("emmy.fix.format","file:///outside.lua")]
    public async Task InvalidCommand(string command,string arg)
    {
        var r=await Send(Init(),Execute(command,arg)); Assert.Equal(-32602,(int)r[^1]["error"]["code"]);
    }
    async Task<JsonArray> Advanced(string text,bool enabled=true)
    {
        var settings=new {hint=new {localHint=false,paramHint=false,indexHint=enabled,metaCallHint=enabled,enumParamHint=enabled}};
        var r=await Send(Init(),Message("workspace/didChangeConfiguration",null,new {settings}),OpenMain(text),Message("textDocument/inlayHint",2,new {textDocument=new {uri=MainUri}}));
        return r[^1]["result"].AsArray();
    }
    [Theory][InlineData("1","Level.Info")][InlineData("2","Level.Error")][InlineData("3",null)][InlineData("'warn'","Level.Warn")][InlineData("Level.Info",null)]
    public async Task EnumLiteral(string arg,string expected)
    {
        var hints=await Advanced("---@enum Level\nlocal Level={Info=1,Error=2,Warn='warn'}\n---@param level Level\nlocal function log(level) end\nlog("+arg+")");
        if(expected==null) {Assert.Empty(hints);return;}
        var h=Assert.Single(hints); Assert.Equal(expected,(string)h["label"]); Assert.Equal(4+arg.Length,(int)h["position"]["character"]); Assert.True((bool)h["paddingLeft"]);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public async Task NamedIndex(bool trailing)
    {
        const string tag="---@[index_alias(\"nameX\")]";
        var field=trailing?"[1]=1, "+tag:tag+"\n[1]=1,";
        var text="local a={\n"+field+"\n}\nlocal b={[1]=2}\nlocal c=a\nprint(c[1],b[1],a[2],a['1'])";
        var h=Assert.Single(await Advanced(text)); Assert.Equal(": nameX",(string)h["label"]); Assert.Equal(9,(int)h["position"]["character"]);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public async Task MetaHint(bool enabled)
    {
        var hints=await Advanced("local t=setmetatable({}, {__call=function(self,x) return x end})\nlocal n=t(5)",enabled);
        if(!enabled) {Assert.Empty(hints);return;}
        var h=Assert.Single(hints); Assert.Equal(":call",(string)h["label"]); Assert.Equal(9,(int)h["position"]["character"]);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public async Task AsyncCallHint(bool asyncCall)
    {
        var hints=await Advanced((asyncCall?"---@async\n":"")+"local function fetch() end\nlocal x=fetch()",false);
        if(!asyncCall) { Assert.Empty(hints); return; }
        var hint=Assert.Single(hints); Assert.Equal("await",(string)hint["label"]); Assert.True((bool)hint["paddingRight"]);
        Assert.Equal(8,(int)hint["position"]["character"]);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public async Task OverrideHint(bool enabled)
    {
        var path=Path.Combine(root.FullName,"base.lua"); File.WriteAllText(path,"---@class Base\n---@field run fun()\nlocal B={}");
        var settings=new {hint=new {localHint=false,paramHint=false,overrideHint=enabled}};
        var r=await Send(Init(),Message("workspace/didChangeConfiguration",null,new {settings}),OpenMain("---@class Child: Base\nlocal C={}\nfunction C:run() end"),Message("textDocument/inlayHint",2,new {textDocument=new {uri=MainUri}}));
        var items=r[^1]["result"].AsArray(); if(!enabled) { Assert.Empty(items); return; }
        var hint=Assert.Single(items); var part=hint["label"][0]; Assert.Equal("override",(string)part["value"]);
        Assert.Equal(16,(int)hint["position"]["character"]); Assert.Equal(new Uri(path).AbsoluteUri,(string)part["location"]["uri"]);
        Assert.Equal(1,(int)part["location"]["range"]["start"]["line"]);
        var resolved=Assert.Single(await Send(Message("inlayHint/resolve",3,hint)))["result"];
        Assert.Contains("Child.run",(string)resolved["tooltip"]);
    }
    [Theory]
    [InlineData("local function f(a,b) end\nlocal a=1\nf(a,2)","b:")]
    [InlineData("local function f(a,...) end\nf(1,2,3,4)","a: var0: var1: var2:")]
    [InlineData("local function f(...) end\nf(1,2)","var0: var1:")]
    [InlineData("local t={}\nfunction t:run(value) end\nt:run(3)","value:")]
    public async Task ArgumentLabels(string text,string expected)
    {
        var r=await Send(Init(),OpenMain(text),Message("textDocument/inlayHint",2,new {textDocument=new {uri=MainUri}}));
        var args=r[^1]["result"].AsArray().Where(h=>(int)h["kind"]==2);
        Assert.Equal(expected,string.Join(" ",args.Select(h=>(string)h["label"])));
    }
    RpcMessage ChangeMain(int version, params object[] contentChanges) => Message("textDocument/didChange",null,
        new {textDocument=new {uri=MainUri,version},contentChanges});
    RpcMessage MainSymbols() => Message("textDocument/documentSymbol",72,new {textDocument=new {uri=MainUri}});
    [Theory]
    [InlineData(1)] [InlineData(4)] [InlineData(5)]
    public async Task StaleDocument(int version)
    {
        await Send(Init(), OpenMain("local initial=1"), ChangeMain(5,new {text="local newest=2"}));
        var reply=Assert.Single(await Send(ChangeMain(version,new {text="local stale=0"}),MainSymbols()));
        Assert.Equal("newest",(string)reply["result"][0]["name"]);
    }
    [Theory]
    [InlineData(-1,2)] [InlineData(5,2)] [InlineData(3,3)]
    public async Task AtomicDocumentBatch(int start,int end)
    {
        await Send(Init(),OpenMain("local original=1"));
        var bad=ChangeMain(3,new {text="--𐐀\nlocal broken=2"},new {range=new {start=new {line=0,character=start},end=new {line=0,character=end}},text="x"});
        var reply=Assert.Single(await Send(bad,MainSymbols()));
        Assert.Equal("original",(string)reply["result"][0]["name"]);
        var retry=await Send(ChangeMain(3,new {text="local corrected=3"}),MainSymbols());
        Assert.Equal("corrected",(string)retry[^1]["result"][0]["name"]);
    }
    [Theory]
    [InlineData("\r\n")] [InlineData("\n")] [InlineData("\r")]
    public async Task SequentialDocumentBatch(string newline)
    {
        await Send(Init(),OpenMain("local old=0"));
        var batch=ChangeMain(7,new {text="local x"+newline+"local y=2"},new {range=new {start=new {line=0,character=6},end=new {line=0,character=999}},text="first=1"},new {range=new {start=new {line=1,character=6},end=new {line=1,character=7}},text="second"});
        var replies=await Send(batch,MainSymbols());
        Assert.Equal(new[]{"first","second"},replies[^1]["result"].AsArray().Select(x=>(string)x["name"]));
    }
    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task VersionedDiagnostics(bool supported)
    {
        var init=Init();
        init.Params["capabilities"]["textDocument"]=new JsonObject { ["publishDiagnostics"]=new JsonObject { ["versionSupport"]=supported } };
        var replies=await Send(init,OpenMain("local a=1"),ChangeMain(8,new {text="local b=2"}));
        var versions=replies.Where(x=>(string)x["method"]=="textDocument/publishDiagnostics").Select(x=>(int?)x["params"]["version"]).ToArray();
        Assert.Equal(supported ? new int?[]{1,8} : new int?[]{null,null},versions);
        await Send(Message("textDocument/didClose",null,new {textDocument=new {uri=MainUri}}));
        Assert.Empty(await Send(ChangeMain(9,new {text="local ghost=1"})));
        var reopened=await Send(OpenMain("local fresh=1"),ChangeMain(2,new {text="local edited=1"}),MainSymbols());
        Assert.Equal("edited",(string)reopened[^1]["result"][0]["name"]);
    }
    [Theory] [InlineData("success")] [InlineData("error")] [InlineData("stale")] [InlineData("invalid")]
    public async Task ClientConfiguration(string mode)
    {
        var init=Init();
        init.Params["capabilities"]["workspace"]=new JsonObject { ["configuration"]=true };
        var startup=await Send(init,Ready(),OpenMain("local x=1\nreturn x"));
        var request=Assert.Single(startup,x=>(string)x["method"]=="workspace/configuration");
        var item=Assert.Single(request["params"]["items"].AsArray());
        Assert.Equal("emmylua",(string)item["section"]);
        Assert.Equal(new Uri(root.FullName).AbsoluteUri.TrimEnd('/'),((string)item["scopeUri"]).TrimEnd('/'));
        if(mode=="stale") await Send(Message("workspace/didChangeConfiguration",null,new {settings=new {hint=new {localHint=true}}}));
        var response=Ack(request,mode=="error");
        if(mode!="error") response.Result=JsonNode.Parse(mode=="invalid" ? "[42]" : "[{\"hint\":{\"localHint\":false}}]");
        var result=await Send(response,Message("textDocument/inlayHint",3,new {textDocument=new {uri=MainUri}}));
        Assert.Equal(mode=="success",result[^1]["result"].AsArray().Count==0);
        Assert.Empty(await Send(response));
    }
    [Fact]
    public async Task ScopedConfigurationRefresh()
    {
        var folders=new[]{"one","two"}.Select(n=>new {name=n,uri=new Uri(root.CreateSubdirectory(n).FullName).AbsoluteUri}).ToArray();
        var init=Message("initialize",1,new {workspaceFolders=folders,capabilities=new {workspace=new {configuration=true}}});
        var startup=await Send(init,Ready());
        var first=Assert.Single(startup,r=>(string)r["method"]=="workspace/configuration");
        var next=Assert.Single(await Send(Message("workspace/didChangeConfiguration",null,new {settings=new {}})));
        Assert.NotEqual((string)first["id"],(string)next["id"]);
        var reply=Ack(next);
        reply.Result=System.Text.Json.JsonSerializer.SerializeToNode(next["params"]["items"].AsArray().Select(i=>new {hint=new {localHint=((string)i["scopeUri"]).TrimEnd('/').EndsWith("two")}}));
        await Send(reply);
        var old=Ack(first); old.Result=JsonNode.Parse("[{},{}]");
        Assert.Empty(await Send(old));
        foreach(var folder in folders)
        {
            var uri=folder.uri.TrimEnd('/')+"/main.lua";
            var replies=await Send(Message("textDocument/didOpen",null,new {textDocument=new {uri,version=1,text="local x=1\nreturn x",languageId="lua"}}),
                Message("textDocument/inlayHint",4,new {textDocument=new {uri}}));
            Assert.Equal(folder.name=="two",replies[^1]["result"].AsArray().Count>0);
        }
    }
    [Fact] public async Task LastRootRemoved()
    {
        var old=(await Send(Init(),Ready()))[1];
        var removed=new[]{new {uri=new Uri(root.FullName).AbsoluteUri}};
        var change=new RpcMessage{Method="workspace/didChangeWorkspaceFolders",Params=System.Text.Json.JsonSerializer.SerializeToNode(new {@event=new {removed}})};
        var retire=Assert.Single(await Send(Ack(old),change)); Assert.Equal("client/unregisterCapability",(string)retire["method"]);
        Assert.Empty(await Send(Ack(retire),Ready()));
    }
}
