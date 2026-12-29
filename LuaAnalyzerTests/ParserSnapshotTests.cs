using LuaAnalyzer.Parser;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace LuaAnalyzer.Tests;

public class ParserSnapshotTests
{
    public static IEnumerable<object[]> Cases()
    {
        var path = Path.Combine(AppContext.BaseDirectory,"ParserSnapshots.json");
        foreach (var pair in JsonSerializer.Deserialize<Dictionary<string,string[]>>(File.ReadAllText(path)))
            yield return [pair.Key,pair.Value[0],pair.Value[1]];
    }

    [Theory]
    [MemberData(nameof(Cases),DisableDiscoveryEnumeration=true)]
    public void OriginalTree(string name,string code,string expected)
    {
        CompareTree(name,code,expected,ParserConfig.Default);
    }

    public static IEnumerable<object[]> Dialects()=>JsonSerializer.Deserialize<string[][]>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"DialectSnapshots.json")));
    [Theory,MemberData(nameof(Dialects))]
    public void DialectTree(string name,string code,string expected,string level)=>CompareTree(name,code,expected,new ParserConfig(Enum.Parse<LuaLanguageLevel>(level)));

    static void CompareTree(string name,string code,string expected,ParserConfig config)
    {
        var tree=LuaParser.Parse(code,config);
        var lines=expected.Trim().Split('\n');
        int index=0;
        var text=new StringBuilder();
        void Visit(SyntaxElement element,int depth)
        {
            var kind=element is SyntaxNode node ? $"Syntax({node.SyntaxKind})" : $"Token({((SyntaxToken)element).TokenKind})";
            int ByteOffset(int offset)=>Encoding.UTF8.GetByteCount(code.AsSpan(0,offset));
            var actual=$"{new string(' ',depth*2)}{kind}@{ByteOffset(element.Start)}..{ByteOffset(element.End)}";
            var wanted=index<lines.Length ? Regex.Match(lines[index],@"^ *\w+\(\w+\)@\d+\.\.\d+").Value : "<end>";
            wanted=wanted.Replace("Token(TK","Token(Tk").Replace("Token(TkLanguage)","Token(TkTagLanguage)");
            Assert.True(wanted==actual,$"{name}:{index+1} expected {wanted}, actual {actual}");
            index++;
            if (element is SyntaxNode parent)
                foreach (var child in parent.Children) Visit(child,depth+1);
            else text.Append(((SyntaxToken)element).Text);
        }
        Visit(tree.Root,0);
        Assert.Equal(lines.Length,index);
        Assert.Equal(code,text.ToString());
    }
}
