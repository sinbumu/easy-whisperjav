using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace EasyWhisperJav.Models;

public sealed record HistoryEntry(string InputPath, SubtitlePaths Subtitles, DateTimeOffset CompletedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TimeSpan? Elapsed = null)
{
    [JsonIgnore]
    public string Name => Path.GetFileName(InputPath);

    [JsonIgnore]
    public string ElapsedDisplay => JobDuration.Format(Elapsed);

    [JsonIgnore]
    internal string RecordName =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{InputPath.ToUpperInvariant()}\0{Subtitles.Translated.ToUpperInvariant()}"))) + ".json";
}
