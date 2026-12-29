using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using LuaAnalyzer.Parser;
using LuaAnalyzer.Analysis;
using Xunit;
namespace LuaAnalyzer.Tests;

public class FrontendContractTests
{
    [Fact] public void IntegerBoundaries()
    {
        Assert.Equal(-1L,Assert.IsType<long>(LuaTokenValues.IntegerValue("0xffff_ffff_ffff_ffff")));
        Assert.Equal(ulong.MaxValue,Assert.IsType<ulong>(LuaTokenValues.IntegerValue("0xffffffffffffffffULL")));
        Assert.Equal(ulong.MaxValue,Assert.IsType<ulong>(LuaTokenValues.IntegerValue("18446744073709551615ULL")));
        Assert.Equal(1L,Assert.IsType<long>(LuaTokenValues.IntegerValue("0b1ULL")));
        Assert.Equal(Math.ScaleB(1,64),Assert.IsType<double>(LuaTokenValues.IntegerValue("0x10000000000000000")));
        Assert.Equal(Math.ScaleB(1,63),Assert.IsType<double>(LuaTokenValues.IntegerValue("9223372036854775808")));
        Assert.Null(LuaTokenValues.IntegerValue("18446744073709551616ULL"));
        Assert.Null(LuaTokenValues.IntegerValue("0b102"));
    }
    static JsonArray Cases(string name)=>JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,name+".json"))).AsArray();
    public static IEnumerable<object[]> Rows(string name)=>Cases(name).Select((row,i)=>new object[]{name,i,row.ToJsonString()});
    [Theory,MemberData(nameof(Rows),"MarkupExamples"),MemberData(nameof(Rows),"ReferencePaths"),MemberData(nameof(Rows),"TokenValues"),MemberData(nameof(Rows),"LexerSnapshots")]
    public void Original(string suite,int index,string json)
    {
        var row=JsonNode.Parse(json).AsArray();
        string name=(string)row[0];
        if(suite=="TokenValues")
        {
            string input=(string)row[2],expected=(string)row[3];
            switch((string)row[1])
            {
                case "int_":Assert.Equal(long.Parse(expected,CultureInfo.InvariantCulture),LuaTokenValues.Integer(input));break;
                case "float_":Assert.Equal(double.Parse(expected,CultureInfo.InvariantCulture),LuaTokenValues.Float(input));break;
                case "string":Assert.Equal(expected,SemanticModel.UnquoteLuaString(input));break;
                default:Assert.Fail(name);break;
            }
            return;
        }
        if(suite=="LexerSnapshots")
        {
            var features=LuaFeaturesSet.Empty;
            foreach(var f in row[1].AsArray()) features=features.With(Enum.Parse<LuaFeatures>((string)f));
            var actual=new LuaLexer(name,new LexerConfig(LuaLanguageLevel.Lua55,features)).Tokenize();
            var expected=row[2].AsArray();Assert.Equal(index==0?991:117,expected.Count);Assert.Equal(expected.Count,actual.Count);
            int Bytes(int i)=>Encoding.UTF8.GetByteCount(name.AsSpan(0,i));
            for(int i=0;i<actual.Count;i++)
            {
                var t=actual[i];var e=expected[i];
                Assert.Equal(((string)e[0],(int)e[1],(int)e[2]),(t.Kind.ToString(),Bytes(t.Range.Start),Bytes(t.Range.End)-Bytes(t.Range.Start)));
            }
            return;
        }
        string code=(string)row[1];
        if(suite=="ReferencePaths")
        {
            var parts=ReferencePath.Parse(code,new(0,code.Length),(int)row[2]);Assert.NotNull(parts);
            Assert.Equal(row[3].AsArray().Select(e=>((string)e[0],(string)e[1],(int)e[2],(int)e[3])),parts.Select(p=>(p.Kind.ToString(),p.Value,p.Range.Start,p.Range.Length)));
            return;
        }
        var syntax=name.Contains("rst")?DescriptionSyntax.Rst:name.Contains("myst")?DescriptionSyntax.Myst:DescriptionSyntax.Markdown;
        Assert.Equal((string)row[2],new DescriptionParser(code,syntax,(bool)row[4],(bool)row[5],(int?)row[3]).Render().Trim());
    }
}
