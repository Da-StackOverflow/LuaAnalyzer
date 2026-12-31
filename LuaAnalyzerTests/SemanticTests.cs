using LuaAnalyzer.Analysis;

namespace LuaAnalyzer.Tests;

public class SemanticTests
{
    [Fact]
    public void LocalTypeFromLiteral()
    {
        var model = SemanticModel.Analyze("local a = 1\nlocal b = 'x'\nlocal c = true");
        Assert.Equal("integer", model.FindSymbol("a")!.Type.DisplayName);
        Assert.Equal("string", model.FindSymbol("b")!.Type.DisplayName);
        Assert.Equal("true", model.FindSymbol("c")!.Type.DisplayName);
    }

    [Fact]
    public void LocalFunctionAndParamDoc()
    {
        const string code = """
            ---@param a string
            ---@return integer
            local function foo(a)
                return 1
            end
            """;

        var model = SemanticModel.Analyze(code);
        var foo = model.FindSymbol("foo");
        Assert.NotNull(foo);
        Assert.Contains("fun(a: string): integer", foo!.Type.DisplayName);
    }

    [Fact]
    public void ClassAndFieldLookup()
    {
        const string code = """
            ---@class Point
            ---@field x number
            ---@field y number
            local Point = {}
            """;

        var model = SemanticModel.Analyze(code);
        var cls = model.FindClass("Point");
        Assert.NotNull(cls);
        Assert.Equal(2, cls!.Fields.Count);
        Assert.Equal("number", cls.Fields[0].Type.DisplayName);
    }

    [Fact]
    public void AliasUnion()
    {
        const string code = "---@alias Id string | integer";
        var model = SemanticModel.Analyze(code);
        var alias = model.Aliases.Single();
        Assert.Equal("Id", alias.Name);
        Assert.Equal("string | integer", alias.Type.DisplayName);
    }

    [Fact]
    public void TypeTagOnLocal()
    {
        const string code = """
            ---@type string
            local a
            """;

        var model = SemanticModel.Analyze(code);
        Assert.Equal("string", model.FindSymbol("a")!.Type.DisplayName);
    }

    [Fact]
    public void NameRefResolvesLocal()
    {
        const string code = """
            local a = 1
            print(a)
            """;

        var model = SemanticModel.Analyze(code);
        var printCall = code.IndexOf("print(a)", StringComparison.Ordinal);
        var aUse = code.IndexOf('a', printCall);
        var symbol = model.ResolveNameAt(aUse);
        Assert.NotNull(symbol);
        Assert.Equal(SymbolKind.Local, symbol!.Kind);
        Assert.Equal("integer", symbol.Type.DisplayName);
    }

    [Fact]
    public void UndefinedGlobalDiagnostic()
    {
        var emmyrc = new AnalyzerConfig { DisabledDiagnostics = new HashSet<string>() };
        var model = SemanticModel.Analyze("print(notDefined)", analyzerConfig: emmyrc);
        Assert.Contains(model.Diagnostics, d => d.Code == "undefined-global" && d.Message.Contains("notDefined"));
    }

    [Fact]
    public void DefaultEmmyrcSuppressesUndefinedGlobal()
    {
        var model = SemanticModel.Analyze("print(notDefined)");
        Assert.DoesNotContain(model.Diagnostics, d => d.Code == "undefined-global");
    }

    [Fact]
    public void CsAndTypeofAreGlobals()
    {
        var model = SemanticModel.Analyze("local a = CS.UnityEngine.GameObject");
        Assert.DoesNotContain(model.Diagnostics, d => d.Message.Contains("'CS'"));
    }

    [Fact]
    public void NestedScopeHidesOuter()
    {
        const string code = """
            local a = 1
            do
                local a = "x"
            end
            """;

        var model = SemanticModel.Analyze(code);
        var innerA = code.LastIndexOf("a =", StringComparison.Ordinal);
        var scope = model.RootScope.InnermostAt(innerA);
        Assert.Equal("string", scope.Lookup("a")!.Type.DisplayName);
    }

    [Fact]
    public void FunTypeFromDoc()
    {
        const string code = "---@type fun(a: string, b?: integer): boolean";
        var model = SemanticModel.Analyze(code);
        var dump = code;
        Assert.NotNull(dump);
        var typeNode = model.SyntaxTree.Root.DescendantsAndSelf()
            .First(n => n.SyntaxKind == Parser.LuaSyntaxKind.TypeFun);
        var bound = DocTypeBinder.Bind(typeNode);
        Assert.Equal("fun(a: string, b?: integer): boolean", bound.DisplayName);
    }
}
