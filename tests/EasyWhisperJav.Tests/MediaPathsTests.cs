using EasyWhisperJav.Models;
using EasyWhisperJav.Services;

namespace EasyWhisperJav.Tests;

[TestClass]
public sealed class MediaPathsTests
{
    [DataTestMethod]
    [DataRow("clip.WAV", true)]
    [DataRow("clip.mp3", true)]
    [DataRow("clip.flac", true)]
    [DataRow("clip.m4a", true)]
    [DataRow("clip.ogg", true)]
    [DataRow("clip.mp4", true)]
    [DataRow("clip.mkv", true)]
    [DataRow("clip.avi", true)]
    [DataRow("clip.webm", true)]
    [DataRow("clip.wav.exe", false)]
    [DataRow("clip.srt", false)]
    public void FiltersExtensions(string name, bool expected) => Assert.AreEqual(expected, MediaPaths.IsSupported(name));

    [TestMethod]
    public void CalculatesAdjacentFlatAndStructuredPaths()
    {
        var root = Path.Combine(Path.GetTempPath(), "library");
        var wav = Path.Combine(root, "episode", "clip.mix.WAV");
        var output = Path.Combine(Path.GetTempPath(), "export");
        var item = new QueueItem(wav, root);
        Assert.AreEqual(Path.Combine(root, "episode", "clip.mix.srt"), MediaPaths.GetOutputPath(item, new()));
        Assert.AreEqual(Path.Combine(output, "clip.mix.srt"), MediaPaths.GetOutputPath(item, new() { OutputFolder = output }));
        var settings = new AppSettings { OutputFolder = output, PreserveFolders = true, GenerateLrc = true };
        var structured = Path.Combine(output, "library", "episode", "clip.mix.srt");
        CollectionAssert.AreEqual(new[] { structured, Path.ChangeExtension(structured, ".ja.srt"), Path.ChangeExtension(structured, ".lrc") },
            MediaPaths.OutputFiles(item, settings).ToArray());
    }

    [TestMethod]
    public void RecursionAndDuplicateDropsAreHandled()
    {
        var root = Directory.CreateTempSubdirectory("easy-whisperjav-test-");
        try
        {
            var top = Path.Combine(root.FullName, "top.wav");
            var nested = root.CreateSubdirectory("episode").FullName;
            File.WriteAllText(top, "");
            File.WriteAllText(Path.Combine(nested, "deep.mkv"), "");
            File.WriteAllText(Path.Combine(nested, "skip.txt"), "");
            Assert.AreEqual(1, MediaPaths.Scan([root.FullName, top], false).Count);
            Assert.AreEqual(2, MediaPaths.Scan([root.FullName, top], true).Count);
        }
        finally { root.Delete(true); }
    }
}
