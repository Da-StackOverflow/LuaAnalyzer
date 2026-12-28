using LuaAnalyzer.Analysis;
using LuaAnalyzer.Parser;
namespace LuaAnalyzer.Tests;
public class DocColumnTests
{
    [Theory]
    [InlineData("---@param short string desc\n---@param much_longer integer longer desc","---@param short       string  desc\n---@param much_longer integer longer desc")]
    [InlineData("---@param x? string desc\n--- next\n---@param long integer text","---@param x?   string  desc\n--- next\n---@param long integer text")]
    [InlineData("---@param x fun(a: string, b: number): table<string, number>\n---@version >5.3\n---@param longer integer","---@param x      fun(a: string, b: number): table<string, number>\n---@version >5.3\n---@param longer integer")]
    [InlineData("--- @class Position1\n--- @field x integer\n--- @field yafafa integer","---@class Position1\n---@field x      integer\n---@field yafafa integer")]
    [InlineData("---@field x string desc\n---@field longer_name integer another desc","---@field x           string  desc\n---@field longer_name integer another desc")]
    [InlineData("---@return number ok success\n---@return string, integer err failure","---@return number ok           success\n---@return string, integer err failure")]
    [InlineData("--- @return string  |   boolean |integer","---@return string | boolean | integer")]
    [InlineData("---@type 'a|b' | string","---@type 'a|b'|string","compact_type_or=true")]
    [InlineData("---@param x string | number # a | b","---@param x string|number # a | b","compact_type_or=true")]
    [InlineData("---@class Short short desc\n---@class LongerName<T> longer desc","---@class Short         short desc\n---@class LongerName<T> longer desc")]
    [InlineData("---@alias Id integer identifier\n---@alias DisplayName string user facing name","---@alias Id integer         identifier\n---@alias DisplayName string user facing name")]
    [InlineData("---@alias Id   integer|nil identifier","---@alias Id   integer|nil identifier","align_tag_columns=false")]
    [InlineData("---@alias Id\n---| 'a' # A\n---| 'bbb' # B","---@alias Id\n--- | 'a'   # A\n--- | 'bbb' # B")]
    [InlineData("---@alias Id\n---| 'a' # A\n---| 'bbb' # B","---@alias Id\n---| 'a' # A\n---| 'bbb' # B","align_multiline_alias_descriptions=false")]
    [InlineData("---@param x string\n---@param long integer","---@param x string\n---@param long integer","align_reference_tags=false")]
    [InlineData("---@class A a\n---@class Longer b","---@class A a\n---@class Longer b","align_declaration_tags=false")]
    [InlineData("---@param x string","--- @param x string","space_between_tag_columns=true")]
    [InlineData("-- fmt: off\n--- @param x string\n-- fmt: on\n--- @param y number","-- fmt: off\n--- @param x string\n-- fmt: on\n---@param y number")]
    [InlineData("--- ```lua\n--- @param a number\n--- ```","--- ```lua\n--- @param a number\n--- ```")]
    [InlineData("---@param x integer\n\n---@param longer string","---@param x integer\n\n---@param longer string")]
    public void Columns(string input,string expected,string option="")
    {
        var settings=FormatterSettings.Parse("[emmy_doc]\n"+option);
        Assert.Equal(settings,FormatterSettings.Parse(settings.ToToml()));
        var result=LuaFormatter.Format(input,layout:settings.Layout);
        Assert.Equal(expected,result);
        Assert.Empty(LuaFormatter.Edits(result,layout:settings.Layout));
        Assert.Equal(LuaParser.Parse(input).Errors.Count,LuaParser.Parse(result).Errors.Count);
    }
}
