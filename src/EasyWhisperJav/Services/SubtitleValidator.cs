using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using EasyWhisperJav.Models;

namespace EasyWhisperJav.Services;

public static partial class SubtitleValidator
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static IReadOnlyList<Cue> Read(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
        return Parse(StrictUtf8.GetString(bytes, offset, bytes.Length - offset));
    }

    public static IReadOnlyList<Cue> Parse(string text)
    {
        var cues = new List<Cue>();
        foreach (var block in BlankLine().Split(text.ReplaceLineEndings("\n").Trim()))
        {
            var fields = block.Split('\n', 3);
            if (fields.Length != 3 || !int.TryParse(fields[0].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out _)
                || string.IsNullOrWhiteSpace(fields[2]))
                throw new FormatException($"잘못된 SRT 블록 {cues.Count + 1}");
            var match = Timing().Match(fields[1].Trim());
            if (!match.Success)
                throw new FormatException($"잘못된 타임스탬프 (자막 {cues.Count + 1})");
            var start = ReadTime(match, 1);
            var end = ReadTime(match, 5);
            if (end <= start)
                throw new FormatException($"잘못된 시간 구간 (자막 {cues.Count + 1})");
            cues.Add(new(start, end, fields[2].Trim()));
        }
        return cues;
    }

    public static ValidationResult Validate(IReadOnlyList<Cue> source, IReadOnlyList<Cue> translated, string target)
    {
        if (source.Count != translated.Count || source.Where((cue, i) =>
                cue.Start != translated[i].Start || cue.End != translated[i].End).Any())
            throw new FormatException($"원본과 번역의 타임스탬프가 다릅니다 ({source.Count}/{translated.Count}).");

        var body = WebUtility.HtmlDecode(string.Join("\n", translated.Select(cue => cue.Text)))
            .Normalize(NormalizationForm.FormKC);
        var tags = Tag().Count(body);
        var plain = Tag().Replace(body, "");
        var han = 0;
        var kana = 0;
        foreach (var rune in plain.EnumerateRunes())
        {
            if (rune.Value is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or
                >= 0xF900 and <= 0xFAFF or >= 0x20000 and <= 0x323AF) han++;
            if (rune.Value is >= 0x3040 and <= 0x30FF or >= 0x31F0 and <= 0x31FF) kana++;
        }
        return new(translated.Count, target is "chinese" or "japanese" ? 0 : han, tags,
            target == "korean" ? Latin().Count(plain) : 0, target == "korean" ? kana : 0);
    }

    public static string WriteSrt(IReadOnlyList<Cue> cues) =>
        string.Join("\r\n\r\n", cues.Select((cue, i) =>
            FormattableString.Invariant($"{i + 1}\r\n{SrtTime(cue.Start)} --> {SrtTime(cue.End)}\r\n{cue.Text.ReplaceLineEndings("\r\n")}"))) + "\r\n";

    public static string ToLrc(IEnumerable<Cue> cues) =>
        string.Join("\r\n", cues.Select(cue =>
            FormattableString.Invariant($"[{(long)cue.Start.TotalMinutes:00}:{cue.Start.Seconds:00}.{cue.Start.Milliseconds / 10:00}]") +
            string.Join(" ", cue.Text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)))) + "\r\n";

    private static string SrtTime(TimeSpan t) =>
        FormattableString.Invariant($"{(long)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00},{t.Milliseconds:000}");

    private static TimeSpan ReadTime(Match match, int offset)
    {
        int Part(int index) => int.Parse(match.Groups[offset + index].Value, CultureInfo.InvariantCulture);
        return TimeSpan.FromHours(Part(0)) + new TimeSpan(0, 0, Part(1), Part(2), Part(3));
    }

    [GeneratedRegex(@"\n[ \t]*\n(?:[ \t]*\n)*")]
    private static partial Regex BlankLine();
    [GeneratedRegex(@"^([0-9]{2,}):([0-5][0-9]):([0-5][0-9]),([0-9]{3})\s+-->\s+([0-9]{2,}):([0-5][0-9]):([0-5][0-9]),([0-9]{3})$")]
    private static partial Regex Timing();
    [GeneratedRegex(@"<!--[\s\S]*?-->|<\s*/?\s*[A-Za-z][^<>]*>|<\?[^<>]*\?>|<![A-Za-z][^<>]*>")]
    private static partial Regex Tag();
    [GeneratedRegex(@"[A-Za-z]+(?:['’-][A-Za-z]+)*")]
    private static partial Regex Latin();
}
