using System.Text;
namespace LuaAnalyzer.Analysis;

public static class FileUriCodec
{
    private static readonly UTF8Encoding Strict = new(false,true);
    public static Uri FromPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        var full=Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return new Uri(full,UriKind.Absolute);
        return new Uri("file://"+string.Join('/',full.Split('/').Select(Uri.EscapeDataString)));
    }

    public static string ToPath(Uri uri)
    {
        if (uri is not {IsAbsoluteUri:true,IsFile:true}) return null;
        var escaped=uri.AbsolutePath;
        var bytes=new List<byte>(escaped.Length);
        for (int i=0;i<escaped.Length;i++)
        {
            if (escaped[i]=='%' && i+2<escaped.Length && Uri.IsHexDigit(escaped[i+1]) && Uri.IsHexDigit(escaped[i+2]))
            {
                bytes.Add((byte)(Uri.FromHex(escaped[i+1])*16+Uri.FromHex(escaped[i+2])));
                i+=2;
            }
            else if (escaped[i]<=127) bytes.Add((byte)escaped[i]);
            else return null;
        }
        string path;
        try { path=Strict.GetString(bytes.ToArray()); }
        catch (DecoderFallbackException) { return null; }
        if (path.Contains('\0')) return null;
        if (!OperatingSystem.IsWindows()) return path;
        path=path.Replace('/','\\');
        if (uri.Host.Length!=0 && !uri.IsLoopback) return @"\\"+uri.Host+path;
        var drive=path.TrimStart('\\');
        if (drive.Length>=2 && drive[1]==':' && char.IsAsciiLetter(drive[0]))
            return char.ToUpperInvariant(drive[0])+drive[1..];
        return path;
    }
}
