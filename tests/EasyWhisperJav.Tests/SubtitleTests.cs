using EasyWhisperJav.Services;

namespace EasyWhisperJav.Tests;

[TestClass]
public sealed class SubtitleTests
{
    [TestMethod]
    public void ParsesMultilineSrtAndPreservesTimestamps()
    {
        var source = SubtitleValidator.Parse("1\r\n00:00:01,200 --> 00:00:02,300\r\nおはよう。\r\n\r\n2\r\n00:00:04,000 --> 00:00:05,450\r\nまたね。");
        var output = SubtitleValidator.Parse("1\n00:00:01,200 --> 00:00:02,300\n좋은 아침.\n안녕.\n\n2\n00:00:04,000 --> 00:00:05,450\n또 봐.");
        Assert.AreEqual("좋은 아침.\n안녕.", output[0].Text);
        Assert.IsTrue(SubtitleValidator.Validate(source, output, "korean").IsClean);
        Assert.AreEqual(2, SubtitleValidator.Parse(SubtitleValidator.WriteSrt(output)).Count);
        Assert.ThrowsException<FormatException>(() => SubtitleValidator.Validate(source, [output[0]], "korean"));
        Assert.ThrowsException<FormatException>(() => SubtitleValidator.Validate(source,
            [output[0] with { Start = TimeSpan.Zero }, output[1]], "korean"));
    }

    [TestMethod]
    public void DetectsLeakedCharactersAndMarkup()
    {
        var translated = SubtitleValidator.Parse("1\n00:00:01,000 --> 00:00:02,000\n&lt;translation&gt;한글 汉字 𠀀 hello カ&lt;/translation&gt;");
        var result = SubtitleValidator.Validate(translated, translated, "korean");
        Assert.AreEqual(3, result.HanCount);
        Assert.AreEqual(2, result.TagCount);
        Assert.AreEqual(1, result.LatinCount);
        Assert.AreEqual(1, result.KanaCount);
        Assert.IsFalse(result.IsClean);
        Assert.AreEqual(0, SubtitleValidator.Validate(translated, translated, "chinese").HanCount);
    }

    [TestMethod]
    public void RejectsInvalidTimeRangesAndNonUtf8()
    {
        Assert.ThrowsException<FormatException>(() =>
            SubtitleValidator.Parse("1\n00:00:02,000 --> 00:00:01,000\n안녕"));
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(file, [0xFF, 0xFE, 0, 0]);
            Assert.ThrowsException<System.Text.DecoderFallbackException>(() => SubtitleValidator.Read(file));
        }
        finally { File.Delete(file); }
    }

    [TestMethod]
    public void LrcUsesTotalMinutesCentisecondsAndOneLinePerCue()
    {
        var cues = SubtitleValidator.Parse("1\n01:02:03,456 --> 01:02:06,000\n첫 줄\n둘째 줄\n\n2\n01:02:07,005 --> 01:02:08,000\n끝");
        Assert.AreEqual("[62:03.45]첫 줄 둘째 줄\r\n[62:07.00]끝\r\n", SubtitleValidator.ToLrc(cues));
    }

    [TestMethod]
    public void OllamaParsingPreservesTimingAndRejectsWrongNumber()
    {
        var source = SubtitleValidator.Parse("1\n00:00:00,000 --> 00:00:02,000\nこんにちは");
        var cues = OllamaTranslator.ParseBatch("#1\nTranslation>\n안녕", source, 0, 1);
        Assert.AreEqual(source[0].End, cues[0].End);
        Assert.AreEqual("안녕", cues[0].Text);
        Assert.ThrowsException<FormatException>(() => OllamaTranslator.ParseBatch("#2\nTranslation>\n안녕", source, 0, 1));
    }
}
