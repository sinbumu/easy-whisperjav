namespace EasyWhisperJav.Services;

internal sealed class OutputTransaction(string folder) : IDisposable
{
    private readonly Dictionary<string, string> staged = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> temporaryFiles = [];

    public string Stage(string destination, string text)
    {
        var temp = TemporaryPath();
        File.WriteAllText(temp, text);
        staged.Add(destination, temp);
        return temp;
    }

    public bool Commit(string primary, bool skipExisting)
    {
        if (skipExisting && File.Exists(primary)) return false;
        var changed = new Stack<(string Path, string? Backup)>();
        try
        {
            foreach (var destination in staged.Keys.Where(path => path != primary).Append(primary))
            {
                var backup = File.Exists(destination) ? TemporaryPath() : null;
                if (backup is not null)
                    File.Copy(destination, backup);
                File.Move(staged[destination], destination, destination != primary || !skipExisting);
                changed.Push((destination, backup));
            }
            return true;
        }
        catch
        {
            while (changed.TryPop(out var entry))
            {
                if (entry.Backup is null) File.Delete(entry.Path);
                else File.Move(entry.Backup, entry.Path, overwrite: true);
            }
            if (skipExisting && File.Exists(primary)) return false;
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var file in temporaryFiles)
        {
            try { File.Delete(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private string TemporaryPath()
    {
        var path = Path.Combine(folder, $".easy-whisperjav-{Guid.NewGuid():N}.tmp");
        temporaryFiles.Add(path);
        return path;
    }
}
