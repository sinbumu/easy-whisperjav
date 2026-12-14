using EasyWhisperJav.Models;

namespace EasyWhisperJav.Services;

public static class MediaPaths
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".wav", ".mp3", ".flac", ".m4a", ".ogg", ".mp4", ".mkv", ".avi", ".webm" };

    public static bool IsSupported(string path) => Extensions.Contains(Path.GetExtension(path));

    public static IReadOnlyList<QueueItem> Scan(IEnumerable<string> paths, bool recursive)
    {
        var items = new Dictionary<string, QueueItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in paths)
        {
            var path = Path.GetFullPath(input);
            if (Directory.Exists(path))
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = recursive, IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                foreach (var file in Directory.EnumerateFiles(path, "*", options).Where(IsSupported)
                    .OrderBy(file => file, StringComparer.OrdinalIgnoreCase))
                    items.TryAdd(file, new(file, path));
            }
            else if (File.Exists(path) && IsSupported(path))
                items.TryAdd(path, new(path, null));
        }
        return items.Values.ToArray();
    }

    public static string GetOutputPath(QueueItem item, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.OutputFolder))
            return Path.ChangeExtension(item.Path, ".srt");

        var folder = Path.GetFullPath(settings.OutputFolder.Trim());
        if (settings.PreserveFolders && item.ScanRoot is not null)
        {
            var relative = Path.GetRelativePath(item.ScanRoot, Path.GetDirectoryName(item.Path)!);
            if (!Path.IsPathRooted(relative) && relative != ".." &&
                !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                folder = Path.Combine(folder, Path.GetFileName(Path.TrimEndingDirectorySeparator(item.ScanRoot)), relative);
        }
        return Path.GetFullPath(Path.Combine(folder, Path.ChangeExtension(item.Name, ".srt")));
    }

    public static SubtitlePaths GetSubtitlePaths(QueueItem item, AppSettings settings)
    {
        var translated = GetOutputPath(item, settings);
        return new(translated, SourceSubtitlePath(translated, settings.SourceLanguage));
    }

    public static IEnumerable<string> OutputFiles(QueueItem item, AppSettings settings)
    {
        var path = GetOutputPath(item, settings);
        yield return path;
        if (settings.KeepSource) yield return SourceSubtitlePath(path, settings.SourceLanguage);
        if (settings.GenerateLrc) yield return Path.ChangeExtension(path, ".lrc");
    }

    public static string SourceSubtitlePath(string path, string language)
    {
        var code = language switch { "japanese" => "ja", "korean" => "ko", "chinese" => "zh", _ => "en" };
        return Path.ChangeExtension(path, $".{code}.srt");
    }
}
