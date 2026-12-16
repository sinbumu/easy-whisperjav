namespace EasyWhisperJav.Models;

public sealed record SubtitlePaths(string Translated, string Source, string? ScreenSource = null)
{
    public IEnumerable<string> All()
    {
        yield return Translated;
        yield return Source;
        if (ScreenSource is not null) yield return ScreenSource;
    }
}
