using EasyWhisperJav.Models;
using EasyWhisperJav.Services;

namespace EasyWhisperJav.Tests;

[TestClass]
public sealed class QueueRunnerTests
{
    [TestMethod]
    public async Task AwaitsEachFileContinuesPastFailureAndRetriesOnlyFailedItem()
    {
        QueueItem[] jobs = [new("first.wav", null), new("second.wav", null), new("third.wav", null)];
        var started = new List<string>();
        var finished = new List<int>();
        var active = 0;
        var preparations = 0;
        var failSecond = true;

        Task<Func<QueueItem, Task<(JobState, string)>>> Prepare()
        {
            preparations++;
            return Task.FromResult<Func<QueueItem, Task<(JobState, string)>>>(Execute);
        }

        async Task<(JobState, string)> Execute(QueueItem item)
        {
            Assert.AreEqual(1, ++active);
            Assert.IsNull(item.Elapsed);
            try
            {
                await Task.Yield();
                if (item == jobs[1] && failSecond) throw new InvalidOperationException("Simulated Ollama failure");
                return (JobState.Completed, "saved");
            }
            finally { active--; }
        }

        var settings = new AppSettings { SkipExisting = false };
        await QueueRunner.RunAsync(jobs, QueueRunner.Select(jobs, false), settings, Prepare,
            item => started.Add(item.Name), (_, count) => finished.Add(count), default);

        CollectionAssert.AreEqual(new[] { "first.wav", "second.wav", "third.wav" }, started);
        CollectionAssert.AreEqual(new[] { 1, 2, 3 }, finished);
        CollectionAssert.AreEqual(new[] { JobState.Completed, JobState.Failed, JobState.Completed },
            jobs.Select(item => item.State).ToArray());
        Assert.AreEqual(1, preparations);
        Assert.IsTrue(jobs.All(item => item.Elapsed is { } elapsed && elapsed > TimeSpan.Zero));

        failSecond = false;
        started.Clear();
        await QueueRunner.RunAsync(jobs, QueueRunner.Select(jobs, true), settings, Prepare,
            item => started.Add(item.Name), (_, _) => { }, default);
        CollectionAssert.AreEqual(new[] { "second.wav" }, started);
        Assert.AreEqual(JobState.Completed, jobs[1].State);
    }

    [TestMethod]
    public async Task CancelsCurrentFileAndLeavesPendingFilesWaiting()
    {
        using var cancellation = new CancellationTokenSource();
        QueueItem[] jobs = [new("first.wav", null), new("second.wav", null), new("third.wav", null)];
        var started = new List<string>();

        await Assert.ThrowsExceptionAsync<OperationCanceledException>(() =>
            QueueRunner.RunAsync(jobs, jobs, new AppSettings { SkipExisting = false },
                () => Task.FromResult<Func<QueueItem, Task<(JobState, string)>>>(item =>
                {
                    if (item == jobs[1]) { cancellation.Cancel(); cancellation.Token.ThrowIfCancellationRequested(); }
                    return Task.FromResult((JobState.Completed, "saved"));
                }),
                item => started.Add(item.Name), (_, _) => { }, cancellation.Token));

        CollectionAssert.AreEqual(new[] { "first.wav", "second.wav" }, started);
        CollectionAssert.AreEqual(new[] { JobState.Completed, JobState.Cancelled, JobState.Waiting },
            jobs.Select(item => item.State).ToArray());
        Assert.IsNotNull(jobs[1].Elapsed);
        Assert.IsNull(jobs[2].Elapsed);
        CollectionAssert.AreEqual(new[] { jobs[1], jobs[2] }, QueueRunner.Select(jobs, false));
    }

    [TestMethod]
    public async Task SkipsAnExistingSrtWithoutPreparingOllamaAndDoesNotReserveMissingSidecars()
    {
        var folder = Directory.CreateTempSubdirectory("easy-whisperjav-test-");
        try
        {
            var first = new QueueItem(Path.Combine(folder.FullName, "clip.wav"), null);
            var second = new QueueItem(Path.Combine(folder.FullName, "clip.ja.wav"), null);
            File.WriteAllText(Path.ChangeExtension(first.Path, ".srt"), "existing");
            var settings = new AppSettings();

            await QueueRunner.RunAsync([first], [first], settings,
                () => throw new AssertFailedException("Skipped files should not connect to Ollama."),
                _ => { }, (_, _) => { }, default);
            Assert.AreEqual(JobState.Skipped, first.State);
            Assert.IsNull(first.Elapsed);

            await QueueRunner.RunAsync([first, second], [first, second], settings,
                () => Task.FromResult<Func<QueueItem, Task<(JobState, string)>>>(item =>
                {
                    Assert.AreSame(second, item);
                    return Task.FromResult((JobState.Completed, "saved"));
                }), _ => { }, (_, _) => { }, default);
            Assert.AreEqual(JobState.Completed, second.State);
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public async Task ProtectsCompletedPrimarySubtitleFromAnotherJobsSidecar()
    {
        var folder = Directory.CreateTempSubdirectory("easy-whisperjav-test-");
        try
        {
            var first = new QueueItem(Path.Combine(folder.FullName, "clip.ja.wav"), null);
            var second = new QueueItem(Path.Combine(folder.FullName, "clip.wav"), null);
            first.SetState(JobState.Completed);
            var existing = Path.ChangeExtension(first.Path, ".srt");
            File.WriteAllText(existing, "existing");

            await QueueRunner.RunAsync([first, second], [second], new AppSettings { SkipExisting = false },
                () => throw new AssertFailedException("A conflict should prevent publishing."),
                _ => { }, (_, _) => { }, default);

            Assert.AreEqual(JobState.Failed, second.State);
            Assert.AreEqual("existing", File.ReadAllText(existing));
        }
        finally { folder.Delete(true); }
    }
}
