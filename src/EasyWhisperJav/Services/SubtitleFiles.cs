using EasyWhisperJav.Models;
using Microsoft.VisualBasic.FileIO;

namespace EasyWhisperJav.Services;

public static class SubtitleFiles
{
    public static string[] FindForDeletion(QueueItem item, IEnumerable<QueueItem> jobs, AppSettings settings)
    {
        var subtitles = item.Subtitles ?? MediaPaths.GetSubtitlePaths(item, settings);
        var candidates = new[] { subtitles.Translated, subtitles.Source }
            .Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        foreach (var other in jobs.Where(other => other != item))
        {
            var otherSubtitles = other.Subtitles ?? MediaPaths.GetSubtitlePaths(other, settings);
            if (candidates.Contains(otherSubtitles.Translated, StringComparer.OrdinalIgnoreCase) ||
                candidates.Contains(otherSubtitles.Source, StringComparer.OrdinalIgnoreCase))
                throw new IOException("다른 작업의 자막 경로와 겹쳐 삭제할 수 없습니다. 큐와 출력 설정을 확인하세요.");
        }
        return candidates;
    }

    public static void Recycle(string path) =>
        FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
}
