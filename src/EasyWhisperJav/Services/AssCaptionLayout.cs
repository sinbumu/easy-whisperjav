using System.Globalization;
using System.Text;
using EasyWhisperJav.Models;

namespace EasyWhisperJav.Services;

internal static class AssCaptionLayout
{
    internal static string Render(VideoRegion region, IReadOnlyList<PositionedCue> original,
        IReadOnlyList<Cue> screen, IReadOnlyList<Cue> speech, Action<string>? log)
    {
        var size = Math.Max(12, (int)(region.Height * 0.037));
        var gap = Math.Max(2, size / 5);
        var margin = Math.Max(gap, (int)(region.Height * 0.035));
        var events = new List<(Cue Cue, string Text, bool Spoken, int X, int Y, int Font)>();
        var occupied = new List<Band>();
        var crowded = false;

        for (var i = 0; i < screen.Count; i++)
        {
            var cue = screen[i];
            var position = original[i];
            var x = Math.Clamp(position.Center, region.Width / 8, 7 * region.Width / 8);
            var availableWidth = Math.Max(size * 4, 2 * Math.Min(x, region.Width - x) - gap);
            var (text, height) = Wrap(cue.Text, availableWidth, size);
            var sourceTop = Math.Clamp(position.Top, 0, region.Height);
            var sourceBottom = Math.Clamp(Math.Max(position.Bottom, position.Top + size), sourceTop, region.Height);
            var y = sourceTop - gap;
            if (y - height < 0)
                y = sourceBottom + gap + height;
            if (y > region.Height || y < height)
            {
                crowded = true;
                y = Math.Clamp(y, Math.Min(height, region.Height), region.Height);
            }

            events.Add((cue, text, false, x, y, size));
            occupied.Add(new(cue, Math.Min(sourceTop, y - height), Math.Max(sourceBottom, y)));
        }

        foreach (var cue in speech.OrderBy(cue => cue.Start))
        {
            var nearby = occupied.Where(band => cue.Start < band.Cue.End && band.Cue.Start < cue.End)
                .OrderByDescending(band => band.Top).ToArray();
            var font = size;
            var minimum = Math.Max(8, size * 2 / 3);
            string text;
            int height;
            int y;
            while (true)
            {
                (text, height) = Wrap(cue.Text, region.Width - 2 * margin, font);
                y = region.Height - margin;
                foreach (var band in nearby)
                    if (y > band.Top - gap && y - height < band.Bottom + gap)
                        y = band.Top - gap;
                if (y - height >= margin || font == minimum) break;
                font--;
            }
            if (y - height < margin)
            {
                crowded = true;
                y = Math.Min(height + margin, region.Height);
            }
            events.Add((cue, text, true, region.Width / 2, y, font));
            occupied.Add(new(cue, y - height, y));
        }

        if (crowded)
            log?.Invoke("일부 구간은 화면 공간이 부족해 자막이 겹칠 수 있습니다. ASS에서 위치를 확인하세요.");

        var output = new StringBuilder(FormattableString.Invariant($"""
            [Script Info]
            ScriptType: v4.00+
            PlayResX: {region.Width}
            PlayResY: {region.Height}
            WrapStyle: 2
            ScaledBorderAndShadow: yes

            [V4+ Styles]
            Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding
            Style: Korean,Malgun Gothic,{size},&H00FFFFFF,&H00FFFFFF,&H000E1016,&H80000000,0,0,0,0,100,100,0,0,1,2,0,2,20,20,10,1
            Style: Speech,Malgun Gothic,{size},&H00D3F5FF,&H00D3F5FF,&H000E1016,&H80000000,0,0,0,0,100,100,0,0,1,2,0,2,20,20,10,1

            [Events]
            Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
            """));
        output.AppendLine();
        foreach (var item in events.OrderBy(entry => entry.Cue.Start).ThenBy(entry => entry.Spoken))
        {
            var style = item.Spoken ? "Speech" : "Korean";
            var layer = item.Spoken ? 0 : 1;
            var fontTag = item.Font == size ? "" : FormattableString.Invariant($"\\fs{item.Font}");
            output.AppendLine(FormattableString.Invariant(
                $"Dialogue: {layer},{AssTime(item.Cue.Start)},{AssTime(item.Cue.End)},{style},,0,0,0,,{{\\an2\\pos({item.X},{item.Y}){fontTag}}}{item.Text}"));
        }
        return output.ToString();
    }

    internal static (string Text, int Height) Wrap(string text, int width, int size)
    {
        // Reserve a little extra width and height for font metrics and the ASS outline.
        var limit = Math.Max(1, (int)(width / (size * 1.1)));
        var lines = new List<string>();
        foreach (var raw in text.ReplaceLineEndings("\n").Split('\n'))
        {
            var characters = StringInfo.ParseCombiningCharacters(raw);
            if (characters.Length == 0) { lines.Add(""); continue; }
            for (var start = 0; start < characters.Length;)
            {
                var end = Math.Min(start + limit, characters.Length);
                if (end < characters.Length)
                {
                    for (var split = end; split > start + limit / 2; split--)
                    {
                        if (!char.IsWhiteSpace(raw[characters[split]])) continue;
                        end = split;
                        break;
                    }
                }
                var endIndex = end == characters.Length ? raw.Length : characters[end];
                lines.Add(raw[characters[start]..endIndex].Trim());
                start = end;
                while (start < characters.Length && char.IsWhiteSpace(raw[characters[start]])) start++;
            }
        }
        return (string.Join(@"\N", lines.Select(line => line.Replace("\\", "＼").Replace("{", "｛").Replace("}", "｝"))),
            (int)Math.Ceiling(size * 1.5 * lines.Count) + 4);
    }

    private static string AssTime(TimeSpan time) => FormattableString.Invariant(
        $"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds / 10:00}");

    private sealed record Band(Cue Cue, int Top, int Bottom);
}
