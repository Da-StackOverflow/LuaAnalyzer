namespace LuaAnalyzer.Parser;

public sealed class LineIndex
{
    private readonly int[] _lineOffsets;
    private readonly bool[] _lineOnlyAscii;

    private LineIndex(int[] lineOffsets, bool[] lineOnlyAscii)
    {
        _lineOffsets = lineOffsets;
        _lineOnlyAscii = lineOnlyAscii;
    }

    public int LineCount => _lineOffsets.Length;

    public static LineIndex Parse(string text)
    {
        var offsets = new List<int> { 0 };
        var ascii = new List<bool>();
        var isAscii = true;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch is '\r' or '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                offsets.Add(i + 1);
                ascii.Add(isAscii);
                isAscii = true;
            }
            else if (ch > 0x7F)
            {
                isAscii = false;
            }
        }

        ascii.Add(isAscii);
        return new(offsets.ToArray(), ascii.ToArray());
    }

    public int? GetLineOffset(int line)
    {
        if ((uint)line >= (uint)_lineOffsets.Length)
        {
            return null;
        }

        return _lineOffsets[line];
    }

    public int? GetLine(int offset)
    {
        var line = _lineOffsets.AsSpan().BinarySearch(offset);
        if (line >= 0)
        {
            return line;
        }

        line = ~line;
        return line == 0 ? null : line - 1;
    }

    public (int Line, int StartOffset)? GetLineWithStartOffset(int offset)
    {
        var line = GetLine(offset);
        if (line is null)
        {
            return null;
        }

        return (line.Value, _lineOffsets[line.Value]);
    }

    public bool IsLineOnlyAscii(int line) =>
        (uint)line < (uint)_lineOnlyAscii.Length && _lineOnlyAscii[line];

    public int? GetCol(int offset, string sourceText)
    {
        var info = GetLineWithStartOffset(offset);
        if (info is null)
        {
            return null;
        }

        var (line, start) = info.Value;
        if (IsLineOnlyAscii(line))
        {
            return offset - start;
        }

        return sourceText[start..offset].Length; // UTF-16 code units; C# consumers typically want this
    }

    public (int Line, int Col)? GetLineCol(int offset, string sourceText)
    {
        var col = GetCol(offset, sourceText);
        var line = GetLine(offset);
        if (col is null || line is null)
        {
            return null;
        }

        return (line.Value, col.Value);
    }

    public int GetOffset(int line, int col, string sourceText)
    {
        if ((uint)line >= (uint)_lineOffsets.Length)
        {
            return sourceText.Length;
        }

        var start = _lineOffsets[line];
        var end = line + 1 < _lineOffsets.Length ? _lineOffsets[line + 1] : sourceText.Length;
        if (end > start && sourceText[end - 1] == '\n') end--;
        if (end > start && sourceText[end - 1] == '\r') end--;
        return start + Math.Clamp(col, 0, end - start);
    }
}

public static class TextEditUtil
{
    public static string ApplyIncrementalChange(string text, SourceRange range, string replacement)
    {
        var start = Math.Clamp(range.Start, 0, text.Length);
        var end = Math.Clamp(range.End, start, text.Length);
        return text[..start] + replacement + text[end..];
    }
}
