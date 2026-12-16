using EasyWhisperJav.Models;
using EasyWhisperJav.Services;

namespace EasyWhisperJav.Tests;

[TestClass]
public sealed class VideoSubtitlesTests
{
    [TestMethod]
    public void SamplesBecomePositionedCuesAndAssUsesBottomAnchorAboveSource()
    {
        var cues = VideoSubtitles.ReadSamples([
            """{"index":0,"text":""}""",
            """{"index":1,"text":"第一行","center":330,"top":280}""",
            """{"index":2,"text":"第一行","center":331,"top":281}""",
            """{"index":3,"text":""}""",
            """{"index":4,"text":"第二行","center":290,"top":290}"""
        ]);
        Assert.AreEqual(2, cues.Length);
        Assert.AreEqual(TimeSpan.FromMilliseconds(250), cues[0].Cue.Start);
        Assert.AreEqual(TimeSpan.FromMilliseconds(750), cues[0].Cue.End);
        Assert.AreEqual(TimeSpan.FromMilliseconds(1250), cues[1].Cue.End);

        var translated = new[] { cues[0].Cue with { Text = "첫째 {줄}\n계속" }, cues[1].Cue with { Text = "둘째 줄" } };
        var ass = VideoSubtitles.WriteAss(new VideoRegion(640, 360, 0, 200, 640, 160), cues, translated);
        StringAssert.Contains(ass, @"0:00:00.25,0:00:00.75,Korean,,0,0,0,,{\an2\pos(330,278)}첫째 ｛줄｝\N계속");
        StringAssert.Contains(ass, @"{\an2\pos(290,288)}둘째 줄");
    }

    [TestMethod]
    public void SameTextMovingToAnotherLocationStartsANewPositionedCue()
    {
        var cues = VideoSubtitles.ReadSamples([
            """{"index":0,"text":"字幕","center":330,"top":280}""",
            """{"index":1,"text":"字幕","center":330,"top":220}"""
        ]);
        Assert.AreEqual(2, cues.Length);
        Assert.AreEqual(220, cues[1].Top);
        Assert.AreEqual(cues[0].Cue.End, cues[1].Cue.Start);
    }

    [TestMethod]
    public void OverlappingSpeechMovesAboveBothTheBurnedTextAndItsTranslation()
    {
        var region = new VideoRegion(640, 360, 0, 280, 640, 80);
        var screen = new Cue(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), "화면 문구");
        var speech = new[]
        {
            new Cue(TimeSpan.Zero, TimeSpan.FromSeconds(1), "먼저"),
            new Cue(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "동시에"),
            new Cue(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4), "나중에")
        };
        var ass = VideoSubtitles.WriteAss(region, [new PositionedCue(screen, 320, 292, 348)], [screen], speech);

        StringAssert.Contains(ass, @"{\an2\pos(320,290)}화면 문구");
        StringAssert.Contains(ass, @"{\an2\pos(320,348)}먼저");
        StringAssert.Contains(ass, @"{\an2\pos(320,264)}동시에");
        StringAssert.Contains(ass, @"{\an2\pos(320,348)}나중에");
    }

    [TestMethod]
    public void VideoAlwaysPlansOneCombinedAssAndSeparateSourceTracks()
    {
        var path = Path.Combine(Path.GetTempPath(), "video.mp4");
        var item = new QueueItem(path, null);
        var settings = new AppSettings { GenerateLrc = true };
        Assert.AreEqual(Path.ChangeExtension(path, ".ass"), MediaPaths.GetOutputPath(item, settings));

        item.SetOcrRegion(new VideoRegion(640, 360, 0, 200, 640, 160));
        CollectionAssert.AreEqual(new[] { Path.ChangeExtension(path, ".ass"),
            Path.ChangeExtension(path, ".asr.ja.srt"), Path.ChangeExtension(path, ".ocr.ja.srt") },
            MediaPaths.OutputFiles(item, settings).ToArray());
    }
}
