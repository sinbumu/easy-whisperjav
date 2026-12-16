using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EasyWhisperJav.Models;

namespace EasyWhisperJav.Services;

public sealed class ConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string portable;
    private readonly string fallback;

    public ConfigStore() : this(AppContext.BaseDirectory, Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "easy-whisperjav")) { }

    public ConfigStore(string portable, string fallback)
    {
        this.portable = portable;
        this.fallback = fallback;
        DirectoryPath = CanWrite(portable) ? portable : fallback;
    }
    public string DirectoryPath { get; private set; }
    private string ConfigPath => Path.Combine(DirectoryPath, "config.json");
    public string DefaultPromptPath => Path.Combine(DirectoryPath, "prompts", "instructions.txt");

    public AppSettings Load()
    {
        var path = File.Exists(ConfigPath) ? ConfigPath
            : Path.Combine(DirectoryPath == portable ? fallback : portable, "config.json");
        return File.Exists(path)
            ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), JsonOptions) ?? new()
            : new();
    }

    public void Save(AppSettings settings) =>
        WriteWithFallback(() => ConfigPath, JsonSerializer.Serialize(settings, JsonOptions));

    public string SaveDefaultPrompt(string value)
    {
        WriteWithFallback(() => DefaultPromptPath, value);
        return DefaultPromptPath;
    }

    private string HistoryFolder => Path.GetFullPath(Path.Combine(fallback, "history"));

    public IReadOnlyList<HistoryEntry> LoadHistory()
    {
        var legacy = Path.GetFullPath(Path.Combine(portable, "history"));
        return WithHistoryLock(() =>
        {
            if (!legacy.Equals(HistoryFolder, StringComparison.OrdinalIgnoreCase) && Directory.Exists(legacy))
                foreach (var entry in ReadEntries(legacy))
                    MergeHistoryEntry(entry);

            return Directory.Exists(HistoryFolder)
                ? ReadEntries(HistoryFolder).Where(entry => entry.CompletedAt > DeletedAt(entry))
                    .OrderByDescending(entry => entry.CompletedAt).ToArray()
                : [];
        });
    }

    public void SaveHistory(HistoryEntry entry) => WithHistoryLock(() => MergeHistoryEntry(entry));

    public void RemoveHistory(HistoryEntry entry) => WithHistoryLock(() =>
    {
        var now = DateTimeOffset.UtcNow;
        var deleted = entry.CompletedAt > now ? entry.CompletedAt : now;
        WriteAtomic(Path.Combine(HistoryFolder, entry.RecordName + ".deleted"),
            deleted.ToString("O", CultureInfo.InvariantCulture));
        File.Delete(Path.Combine(HistoryFolder, entry.RecordName));
        return true;
    });

    private bool MergeHistoryEntry(HistoryEntry entry)
    {
        if (entry.CompletedAt <= DeletedAt(entry)) return false;
        var path = Path.Combine(HistoryFolder, entry.RecordName);
        if (ReadEntry(path) is { } current && current.CompletedAt >= entry.CompletedAt) return false;
        WriteAtomic(path, JsonSerializer.Serialize(entry, JsonOptions));
        return true;
    }

    private DateTimeOffset DeletedAt(HistoryEntry entry)
    {
        var path = Path.Combine(HistoryFolder, entry.RecordName + ".deleted");
        return File.Exists(path) && DateTimeOffset.TryParse(File.ReadAllText(path), CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind, out var deleted) ? deleted : DateTimeOffset.MinValue;
    }

    private static IEnumerable<HistoryEntry> ReadEntries(string folder) =>
        Directory.EnumerateFiles(folder, "*.json").Select(ReadEntry).OfType<HistoryEntry>();

    private static HistoryEntry? ReadEntry(string path)
    {
        try
        {
            var entry = JsonSerializer.Deserialize<HistoryEntry>(File.ReadAllText(path), JsonOptions);
            return entry is { InputPath.Length: > 0, Subtitles.Translated.Length: > 0 } ? entry : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or JsonException) { return null; }
    }

    private T WithHistoryLock<T>(Func<T> operation)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(HistoryFolder.ToUpperInvariant())));
        using var mutex = new Mutex(false, "Local\\easy-whisperjav-history-" + key);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(5)))
                throw new IOException("다른 앱 창에서 작업 히스토리를 저장 중입니다.");
        }
        catch (AbandonedMutexException) { }
        try { return operation(); }
        finally { mutex.ReleaseMutex(); }
    }

    private void WriteWithFallback(Func<string> path, string value)
    {
        try { WriteAtomic(path(), value); }
        catch (Exception ex) when (DirectoryPath == portable && ex is UnauthorizedAccessException or IOException)
        {
            DirectoryPath = fallback;
            WriteAtomic(path(), value);
        }
    }

    public static void WriteAtomic(string path, string text)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var temp = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(temp, text);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    private static bool CanWrite(string folder)
    {
        try
        {
            using var probe = new FileStream(Path.Combine(folder, $".{Guid.NewGuid():N}.tmp"),
                FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
