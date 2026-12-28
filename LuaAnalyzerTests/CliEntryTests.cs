using LuaAnalyzer.Analysis;

namespace LuaAnalyzer.Tests;

public class CliEntryTests
{
    [Theory]
    [InlineData("--workspace", 2)]
    [InlineData("--workspace --dump-tree", 2)]
    [InlineData("--docs --html", 2)]
    [InlineData("--schema input.json -o", 2)]
    [InlineData("--schema input.json --invalid", 2)]
    [InlineData("--dump-tree a.lua b.lua", 2)]
    [InlineData("--dump-tree --workspace .", 2)]
    [InlineData("--docs --help", 0)]
    [InlineData("--schema -h", 0)]
    [InlineData("--lsp --help", 0)]
    public async Task ValidatesArgumentsBeforeReadingInput(string command, int expected)
    {
        var entry = typeof(CheckCommand).Assembly.EntryPoint!;
        var result = entry.Invoke(null, new object[] { command.Split(' ') });
        var status = result is Task<int> task ? await task : Assert.IsType<int>(result);
        Assert.Equal(expected, status);
    }
}
