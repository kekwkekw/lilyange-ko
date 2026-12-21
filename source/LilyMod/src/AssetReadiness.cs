namespace LilyMod;

// All clocks are monotonic, all callers are on the Unity thread.
internal static class AssetReadiness
{
    internal const int BackgroundGraceMs=6000;
    internal static bool BackgroundOnly(long elapsed,int pending,bool current,bool populated)
        => elapsed>=BackgroundGraceMs && pending==1 && current && populated;

    internal static bool Portrait(string url)
    {
        if(string.IsNullOrEmpty(url))return false;
        ReadOnlySpan<char> path=url;
        int end=path.IndexOfAny('?','#');
        if(end>=0)path=path[..end];
        var file=path[(path.LastIndexOf('/')+1)..];
        if(file.EndsWith(".png",StringComparison.Ordinal))file=file[..^4];
        if(file.Length<11 || !file.StartsWith("chara",StringComparison.Ordinal) ||
           !(file.EndsWith("_icon",StringComparison.Ordinal) || file.EndsWith("_list",StringComparison.Ordinal)))return false;
        foreach(char c in file[5..^5])if(c<'0' || c>'9')return false;
        return true;
    }
}
