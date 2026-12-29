using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
using System.Text.Json.Nodes;
using static LuaAnalyzer.Analysis.SemanticTokenType;
namespace LuaAnalyzer.Tests;
public class EmbeddedContractTests
{
    public static IEnumerable<object[]> Examples()=>FrontendContractTests.Rows("EmbeddedExamples");
    [Theory,MemberData(nameof(Examples))]
    public void Lex(string suite,int index,string json)
    {
        Assert.Equal("EmbeddedExamples",suite);Assert.InRange(index,0,31);
        var r=JsonNode.Parse(json);string lang=(string)r[0],test=(string)r[1],s=(string)r[2];
        var tokens=ExampleLexer.Scan(s,lang).Select(t=>(t.Type,Text:s[t.Range.Start..t.Range.End])).ToArray();
        int N(SemanticTokenType t)=>tokens.Count(x=>x.Type==t);
        void Require(string chars){foreach(var c in chars)Assert.Single(tokens,t=>t.Text==c.ToString());}
        Assert.NotEmpty(tokens);
        if(lang=="sql")
        {
            var kinds=ExampleLexer.SqlTokens(s).Select(t=>t.Kind).ToArray();var expected=r[3].AsArray().Select(x=>(string)x).ToArray();
            Assert.Equal(expected,kinds.Take(expected.Length));
            if(test=="test_complex_sql")Assert.True(kinds.Length>10);
            if(test=="test_operators")Assert.Equal(new[]{"=","!=","<=",">=","<>","||","&&"},tokens.Select(t=>t.Text));
            return;
        }
        switch(test)
        {
            case "test_json_lexer_basic":Assert.True(N(SemanticTokenType.String)>0 && N(Number)>0 && N(Keyword)>0);Require("{}[]");break;
            case "test_json_lexer_keywords":Assert.Equal(3,N(Keyword));break;
            case "test_json_lexer_strings":Assert.Equal(4,N(SemanticTokenType.String));break;
            case "test_json_lexer_numbers":Assert.Equal(7,N(Number));break;
            case "test_json_lexer_structure":Require("{}[]:,");break;
            case "test_simple_message":Assert.True(N(Keyword)>=2);break;
            case "test_comments":Assert.Equal(2,N(Comment));break;
            case "test_numbers":Assert.Equal(3,N(Number));break;
            case "test_complex_protobuf":Assert.True(N(Keyword)>10 && N(Class)>5 && N(Variable)>15 && N(Number)>=8);Assert.Equal(2,N(SemanticTokenType.String));break;
            case "test_string_escaping":Assert.Equal(1,N(SemanticTokenType.String));break;
            case "test_shell_lexer_basic":Assert.True(N(Keyword)>0 && N(Function)>0 && N(SemanticTokenType.String)>0 && N(Comment)>0);break;
            case "test_shell_lexer_variables":Assert.True(N(Variable)>=5);break;
            case "test_shell_lexer_strings":Assert.Equal(new[]{'\'','"','`'},tokens.Where(t=>t.Type==SemanticTokenType.String).Select(t=>t.Text[0]));break;
            case "test_shell_lexer_operators":Assert.Equal(new[]{"|","&&","||",">","<",">>"},tokens.Where(t=>t.Type==Operator).Select(t=>t.Text));break;
            case "test_shell_lexer_keywords":Assert.True(N(Keyword)>=6);break;
            case "test_shell_lexer_comments":Assert.True(N(Comment)>=3);break;
            case "test_shell_lexer_numbers":Assert.True(N(Number)>=2);break;
            case "test_shell_lexer_brackets_and_braces":Require("[]{}()");break;
            case "test_shell_lexer_comprehensive_demo":Assert.True(N(Keyword)>5 && N(Function)>3 && N(Variable)>=3 && N(Comment)>3);break;
            case "test_vim_lexer_basic":Assert.True(N(Keyword)>0 && N(SemanticTokenType.String)>0 && N(Comment)>0 && N(Number)>0);break;
            case "test_vim_lexer_keywords":Assert.True(N(Keyword)>=5);break;
            default:Assert.Fail(test);break;
        }
    }
    [Theory]
    [InlineData("-- Desc","")][InlineData("----------\n-- Desc --\n----------","")]
    [InlineData("----------\n-- Desc --\n----------\n-- Desc --\n----------","")]
    [InlineData("--- Desc","Desc")][InlineData("--------\n--- Desc\n--------","Desc")]
    [InlineData("--------\n--- Desc\n--------\n--- Desc\n--------"," Desc|-----| Desc")]
    [InlineData("--- Desc\n---Desc 2"," Desc|Desc 2")][InlineData("---Desc\n--- Desc 2","Desc| Desc 2")]
    [InlineData("---  Desc\n---  Desc 2","Desc|Desc 2")][InlineData("--- @param x int Desc","Desc")]
    public void Lines(string code,string expected)=>Assert.Equal(expected.Length==0?Array.Empty<string>():expected.Split('|'),new DescriptionParser(code).ContentLines.Select(r=>code[r.Start..r.End]));
}
