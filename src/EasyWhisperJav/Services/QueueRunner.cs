using System.Diagnostics;
using EasyWhisperJav.Models;

namespace EasyWhisperJav.Services;

public static class QueueRunner
{
    public static QueueItem[] Select(IEnumerable<QueueItem> jobs, bool failedOnly) =>
        jobs.Where(item => failedOnly ? item.State == JobState.Failed :
            item.State is JobState.Waiting or JobState.Cancelled).ToArray();

    public static async Task RunAsync(IReadOnlyList<QueueItem> jobs, IReadOnlyList<QueueItem> selected,
        AppSettings settings,
        Func<Task<Func<QueueItem, Task<(JobState State, string Detail)>>>> prepare,
        Action<QueueItem> starting, Action<QueueItem, int> finished, CancellationToken token)
    {
        var skips = selected.Where(item => settings.SkipExisting && File.Exists(MediaPaths.GetOutputPath(item, settings)))
            .ToDictionary(item => item, item => MediaPaths.GetOutputPath(item, settings));
        var active = selected.Where(item => !skips.ContainsKey(item)).ToHashSet();

        // Skipped and previously finished items reserve files that already exist, not hypothetical sidecars.
        var owners = jobs.SelectMany(item => MediaPaths.OutputFiles(item, settings)
            .Where(path => active.Contains(item) || File.Exists(path)).Select(path => (path, item)));
        var conflicts = owners.GroupBy(entry => entry.path, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Select(entry => entry.item).Distinct().Skip(1).Any())
            .SelectMany(group => group.Select(entry => entry.item)).ToHashSet();

        Func<QueueItem, Task<(JobState State, string Detail)>>? run = null;
        var count = 0;
        foreach (var item in selected)
        {
            token.ThrowIfCancellationRequested();
            item.SetElapsed(null);
            if (skips.TryGetValue(item, out var existing))
            {
                item.Subtitles = MediaPaths.GetSubtitlePaths(item, settings);
                item.SetState(JobState.Skipped, existing);
            }
            else if (conflicts.Contains(item))
                item.SetState(JobState.Failed, "다른 큐 항목과 출력 경로가 같습니다. 출력 경로 또는 원본 자막 보관 설정을 확인하세요.");
            else
            {
                run ??= await prepare();
                token.ThrowIfCancellationRequested();
                starting(item);
                var started = Stopwatch.GetTimestamp();
                try
                {
                    var result = await run(item);
                    if (result.State is JobState.Completed or JobState.Skipped)
                        item.Subtitles = MediaPaths.GetSubtitlePaths(item, settings);
                    item.SetState(result.State, result.Detail);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    item.SetState(JobState.Cancelled, "사용자가 작업을 중단했습니다.");
                    throw;
                }
                catch (Exception ex) { item.SetState(JobState.Failed, ex.Message); }
                finally
                {
                    if (item.State != JobState.Skipped) item.SetElapsed(Stopwatch.GetElapsedTime(started));
                }
            }
            finished(item, ++count);
        }
    }
}
