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

    public IReadOnlyList<HistoryEntry> LoadHistory() =>
        HistoryFolders().Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.json"))
            .Select(path => JsonSerializer.Deserialize<HistoryEntry>(File.ReadAllText(path), JsonOptions))
            .OfType<HistoryEntry>().OrderByDescending(entry => entry.CompletedAt)
            .DistinctBy(entry => entry.RecordName).ToArray();

    public void SaveHistory(HistoryEntry entry) =>
        WriteWithFallback(() => Path.Combine(DirectoryPath, "history", entry.RecordName),
            JsonSerializer.Serialize(entry, JsonOptions));

    public void RemoveHistory(HistoryEntry entry)
    {
        foreach (var folder in HistoryFolders().Where(Directory.Exists))
            File.Delete(Path.Combine(folder, entry.RecordName));
    }

    private IEnumerable<string> HistoryFolders() => new[] { portable, fallback }
        .Select(folder => Path.GetFullPath(Path.Combine(folder, "history")))
        .Distinct(StringComparer.OrdinalIgnoreCase);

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
