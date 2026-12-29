namespace LuaAnalyzer.Analysis;

internal static class SitePublication
{
    // Windows scanners can briefly hold files in a freshly populated directory.
    internal static void Publish(string staging,string destination)
    {
        for(int attempt=0;;attempt++)
        {
            try { Directory.Move(staging,destination);return; }
            catch(Exception ex) when(OperatingSystem.IsWindows() && attempt<6 &&
                (ex is UnauthorizedAccessException || ex is IOException && (ex.HResult & 0xffff) is 5 or 32 or 33) &&
                Directory.Exists(staging) && !Directory.Exists(destination) && !File.Exists(destination))
            {
                Thread.Sleep(20 << attempt);
            }
        }
    }
}
