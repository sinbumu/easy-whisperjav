namespace EasyWhisperJav.Models;

internal static class JobDuration
{
    public static string Format(TimeSpan? elapsed)
    {
        if (elapsed is not { } time) return "—";
        if (time < TimeSpan.FromSeconds(1)) return "< 1초";
        return FormattableString.Invariant($"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}");
    }
}
