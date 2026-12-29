using LuaAnalyzer.Analysis;
namespace LuaAnalyzer.Tests;
public class CoreBuiltinAttributeTests
{
    [Fact] public void ConstructorDefaults() => Assert.Equal(new ConstructorOptions("__init",null,true,ConstructorReturnMode.Default),new BuiltinAttributeUse("constructor",new Dictionary<string,LuaType>{{"name",new LiteralType("__init")}}).Constructor);
    [Fact] public void ConstructorMode()
    {
        var args=new Dictionary<string,LuaType>{{"name",new LiteralType("__init")},{"return_mode",new LiteralType("doc")}};
        Assert.Equal(ConstructorReturnMode.Doc,new BuiltinAttributeUse("constructor",args).Constructor.ReturnMode);
        args["return_mode"]=new LiteralType("invalid");
        Assert.Null(new BuiltinAttributeUse("constructor",args).Constructor);
    }
    [Fact] public void AccessorDefaults() => Assert.Equal(new AccessorOptions(AccessorConvention.CamelCase,null,null),new BuiltinAttributeUse("field_accessor",new Dictionary<string,LuaType>()).Accessor);
    [Theory]
    [InlineData("delayed_definition",OptimizationCode.DelayedDefinition)]
    [InlineData("skip_table_fields_check",OptimizationCode.SkipTableFieldsCheck)]
    [InlineData("check_table_field",OptimizationCode.SkipTableFieldsCheck)]
    public void Optimization(string code,OptimizationCode expected) => Assert.Equal(expected,new BuiltinAttributeUse("lsp_optimization",new Dictionary<string,LuaType>{{"code",new LiteralType(code)}}).Optimization);
}
