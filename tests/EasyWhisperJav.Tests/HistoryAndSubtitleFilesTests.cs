using EasyWhisperJav.Models;
using EasyWhisperJav.Services;

namespace EasyWhisperJav.Tests;

[TestClass]
public sealed class HistoryAndSubtitleFilesTests
{
    [TestMethod]
    public void HistorySurvivesRestartAndOnlyDeletesSelectedRecord()
    {
        var folder = Directory.CreateTempSubdirectory("easy-whisperjav-test-");
        try
        {
            var fallback = Path.Combine(folder.FullName, "fallback");
            var firstStore = new ConfigStore(folder.FullName, fallback);
            var item = new QueueItem(Path.Combine(folder.FullName, "clip.wav"), null);
            var adjacent = MediaPaths.GetSubtitlePaths(item, new());
            var exported = MediaPaths.GetSubtitlePaths(item, new() { OutputFolder = folder.CreateSubdirectory("out").FullName });
            File.WriteAllText(adjacent.Translated, "first SRT");
            File.WriteAllText(adjacent.Source, "source SRT");
            File.WriteAllText(exported.Translated, "second SRT");
            var older = new HistoryEntry(item.Path, adjacent, DateTimeOffset.UtcNow.AddMinutes(-2));
            var latest = new HistoryEntry(item.Path, exported, DateTimeOffset.UtcNow.AddMinutes(-1),
                TimeSpan.FromHours(25) + TimeSpan.FromMinutes(4) + TimeSpan.FromSeconds(7));
            firstStore.SaveHistory(older);
            firstStore.SaveHistory(latest);

            var secondStore = new ConfigStore(folder.FullName, fallback);
            CollectionAssert.AreEqual(new[] { latest, older }, secondStore.LoadHistory().ToArray());
            CollectionAssert.AreEqual(new[] { "25:04:07", "—" },
                secondStore.LoadHistory().Select(entry => entry.ElapsedDisplay).ToArray());
            var updated = older with { CompletedAt = DateTimeOffset.UtcNow };
            secondStore.SaveHistory(updated);
            CollectionAssert.AreEqual(new[] { updated, latest }, secondStore.LoadHistory().ToArray());

            secondStore.RemoveHistory(updated);
            CollectionAssert.AreEqual(new[] { latest }, firstStore.LoadHistory().ToArray());
            Assert.AreEqual("first SRT", File.ReadAllText(adjacent.Translated));
            Assert.AreEqual("source SRT", File.ReadAllText(adjacent.Source));
            Assert.AreEqual("second SRT", File.ReadAllText(exported.Translated));
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void HistoryUsesFallbackWhenPortableLocationIsNotWritable()
    {
        var folder = Directory.CreateTempSubdirectory("easy-whisperjav-test-");
        try
        {
            var blocked = Path.Combine(folder.FullName, "portable");
            File.WriteAllText(blocked, "");
            var fallback = Path.Combine(folder.FullName, "fallback");
            var store = new ConfigStore(blocked, fallback);
            var item = new QueueItem(Path.Combine(folder.FullName, "clip.wav"), null);
            var entry = new HistoryEntry(item.Path, MediaPaths.GetSubtitlePaths(item, new()), DateTimeOffset.UtcNow);
            store.SaveHistory(entry);

            Assert.AreEqual(fallback, store.DirectoryPath);
            Assert.AreEqual(entry, new ConfigStore(blocked, fallback).LoadHistory().Single());
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void PortableHistoryMigratesOnceAndDeletionStaysDeletedAcrossFolders()
    {
        var folder = Directory.CreateTempSubdirectory("easy-whisperjav-test-");
        try
        {
            var first = folder.CreateSubdirectory("first");
            var second = folder.CreateSubdirectory("second");
            var data = Path.Combine(folder.FullName, "appdata");
            var item = new QueueItem(Path.Combine(folder.FullName, "clip.wav"), null);
            var entry = new HistoryEntry(item.Path, MediaPaths.GetSubtitlePaths(item, new()), DateTimeOffset.UtcNow.AddDays(-1));
            var legacy = first.CreateSubdirectory("history");
            File.WriteAllText(Path.Combine(legacy.FullName, "record.json"), System.Text.Json.JsonSerializer.Serialize(entry));

            var firstStore = new ConfigStore(first.FullName, data);
            Assert.AreEqual(entry, firstStore.LoadHistory().Single());
            var secondStore = new ConfigStore(second.FullName, data);
            Assert.AreEqual(entry, secondStore.LoadHistory().Single());
            secondStore.RemoveHistory(entry);
            Assert.AreEqual(0, firstStore.LoadHistory().Count);

            var reprocessed = entry with { CompletedAt = DateTimeOffset.UtcNow.AddSeconds(1) };
            secondStore.SaveHistory(reprocessed);
            Assert.AreEqual(reprocessed, firstStore.LoadHistory().Single());
        }
        finally { folder.Delete(true); }
    }

    [TestMethod]
    public void DeletionUsesRecordedOutputsAfterSettingsChangeAndProtectsOtherJobs()
    {
        var folder = Directory.CreateTempSubdirectory("easy-whisperjav-test-");
        try
        {
            var item = new QueueItem(Path.Combine(folder.FullName, "clip.wav"), null);
            var original = new AppSettings { OutputFolder = folder.CreateSubdirectory("old-output").FullName };
            item.Subtitles = MediaPaths.GetSubtitlePaths(item, original);
            File.WriteAllText(item.Subtitles.Translated, "");
            File.WriteAllText(item.Subtitles.Source, "");
            var changed = new AppSettings { OutputFolder = folder.CreateSubdirectory("new-output").FullName };
            var unrelated = MediaPaths.GetSubtitlePaths(item, changed);
            File.WriteAllText(unrelated.Translated, "");

            CollectionAssert.AreEqual(new[] { item.Subtitles.Translated, item.Subtitles.Source },
                SubtitleFiles.FindForDeletion(item, [item], changed));

            var other = new QueueItem(Path.Combine(folder.FullName, "clip.ja.wav"), null)
                { Subtitles = MediaPaths.GetSubtitlePaths(new QueueItem("clip.ja.wav", null), original) };
            Assert.ThrowsException<IOException>(() => SubtitleFiles.FindForDeletion(item, [item, other], changed));
        }
        finally { folder.Delete(true); }
    }
}
