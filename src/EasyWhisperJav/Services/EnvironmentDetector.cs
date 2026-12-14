using System.Net.Http.Json;
using System.Text.Json;

namespace EasyWhisperJav.Services;

public sealed record WhisperTools(string Asr, string Translate);

public sealed class EnvironmentDetector(HttpClient client)
{
    public static WhisperTools? FindWhisper(string? selected)
    {
        if (!string.IsNullOrWhiteSpace(selected))
            return InDirectory(Directory.Exists(selected) ? selected : Path.GetDirectoryName(selected)!);

        var fromEnv = Environment.GetEnvironmentVariable("WHISPERJAV_HOME");
        if (!string.IsNullOrWhiteSpace(fromEnv) && InDirectory(fromEnv) is { } configured)
            return configured;
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (InDirectory(directory.Trim('"')) is { } found) return found;

        var locations = new[]
        {
            Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "tools", "WhisperJAV"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WhisperJAV"),
            AppContext.BaseDirectory
        };
        foreach (var path in locations)
            if (InDirectory(path) is { } found) return found;
        return null;
    }

    private static WhisperTools? InDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        foreach (var folder in new[] { path, Path.Combine(path, ".venv", "Scripts"), Path.Combine(path, "Scripts") })
        {
            var asr = Path.Combine(folder, "whisperjav.exe");
            var translate = Path.Combine(folder, "whisperjav-translate.exe");
            if (File.Exists(asr) && File.Exists(translate))
                return new(Path.GetFullPath(asr), Path.GetFullPath(translate));
        }
        return null;
    }

    public static Uri LocalEndpoint(string endpoint)
    {
        if (!Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri) ||
            !uri.IsLoopback || uri.Scheme is not ("http" or "https") ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0)
            throw new ArgumentException("Ollama 주소에 로컬 HTTP(S) 서버 주소와 포트만 입력하세요.");
        return uri;
    }

    public async Task<string[]> ListModelsAsync(string endpoint, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        var json = await client.GetFromJsonAsync<JsonElement>(new Uri(LocalEndpoint(endpoint), "api/tags"), timeout.Token);
        return json.GetProperty("models").EnumerateArray()
            .Select(model => model.GetProperty("name").GetString()!)
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
