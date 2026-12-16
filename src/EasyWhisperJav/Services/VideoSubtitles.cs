using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Windows.Media.Imaging;
using EasyWhisperJav.Models;

namespace EasyWhisperJav.Services;

public sealed record PositionedCue(Cue Cue, int Center, int Top, int Bottom = 0);

public static class VideoSubtitles
{
    private static string OcrHome => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "easy-whisperjav", "ocr");

    public static string DefaultPython => Path.Combine(OcrHome, ".venv", "Scripts", "python.exe");

    public static async Task<PositionedCue[]> ExtractAsync(string media, VideoRegion region, string python,
        string scratch, Action<string> log, CancellationToken token, Action<double?, string>? progress = null)
    {
        if (string.IsNullOrWhiteSpace(python)) python = DefaultPython;

        var script = Path.Combine(scratch, "video_ocr.py");
        using (var resource = typeof(VideoSubtitles).Assembly.GetManifestResourceStream("video_ocr.py")
            ?? throw new InvalidOperationException("OCR 작업 파일을 찾을 수 없습니다."))
        await using (var output = File.Create(script))
            await resource.CopyToAsync(output, token).ConfigureAwait(false);

        var gpuPython = Path.Combine(OcrHome, ".venv-gpu", "Scripts", "python.exe");
        if (File.Exists(gpuPython))
        {
            try
            {
                return await RunOcrAsync(gpuPython, "gpu:0", Path.Combine(scratch, "samples-gpu.jsonl"),
                    script, media, region, scratch, log, token, progress).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or Win32Exception or JsonException or FormatException)
            {
                token.ThrowIfCancellationRequested();
                log($"GPU OCR 실패 · {ex.Message} · CPU로 처음부터 다시 실행합니다.");
                progress?.Invoke(0, "OCR CPU 재시도");
            }
        }

        if (!File.Exists(python))
            throw new FileNotFoundException("OCR용 Python을 찾을 수 없습니다. README의 설치 방법과 환경 설정을 확인하세요.");
        return await RunOcrAsync(python, "cpu", Path.Combine(scratch, "samples-cpu.jsonl"), script,
            media, region, scratch, log, token, progress).ConfigureAwait(false);
    }

    private static async Task<PositionedCue[]> RunOcrAsync(string python, string device, string samples,
        string script, string media, VideoRegion region, string scratch, Action<string> log,
        CancellationToken token, Action<double?, string>? progress)
    {
        var arguments = new[] { script, media, samples, device }.Concat(
            new[] { region.X, region.Y, region.CropWidth, region.CropHeight }.Select(value =>
                value.ToString(CultureInfo.InvariantCulture)));
        string? lastError = null;
        var exit = await ProcessRunner.RunAsync(python, arguments, scratch, line =>
        {
            if (line.StartsWith("OCR_PROGRESS ", StringComparison.Ordinal))
            {
                var values = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (values.Length == 3 &&
                    double.TryParse(values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var elapsed) &&
                    double.TryParse(values[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var duration))
                {
                    var knownDuration = duration > 0 && double.IsFinite(duration);
                    var displayedTime = knownDuration ? Math.Min(elapsed, duration) : elapsed;
                    progress?.Invoke(knownDuration ? displayedTime / duration : null,
                        knownDuration ? $"OCR {Clock(displayedTime)} / {Clock(duration)}" : $"OCR {Clock(displayedTime)} 처리");
                }
                return;
            }
            log(line);
            lastError = line;
        }, token).ConfigureAwait(false);
        if (exit != 0) throw new IOException($"영상 OCR 실패 · {lastError ?? $"종료 코드 {exit}"}");

        return ReadSamples(File.ReadLines(samples), token);
    }

    private static string Clock(double seconds)
    {
        var time = TimeSpan.FromSeconds(Math.Floor(seconds));
        return time.TotalHours >= 1
            ? FormattableString.Invariant($"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}")
            : FormattableString.Invariant($"{time.Minutes:00}:{time.Seconds:00}");
    }

    public static PositionedCue[] ReadSamples(IEnumerable<string> lines, CancellationToken token = default)
    {
        var output = new List<PositionedCue>();
        Sample? previous = null;
        var expectedIndex = 0;
        foreach (var line in lines)
        {
            token.ThrowIfCancellationRequested();
            var sample = JsonSerializer.Deserialize<Sample>(line, JsonOptions);
            if (sample?.Text is null) throw new FormatException("영상 OCR 프레임 정보가 비어 있습니다.");
            if (sample.Index != expectedIndex++) throw new FormatException("영상 OCR 프레임 순서가 잘못되었습니다.");

            var text = sample.Text.Trim().Normalize(NormalizationForm.FormKC);
            if (previous is { } prior && prior.Text == text &&
                Math.Abs(prior.Center - sample.Center) <= 12 && Math.Abs(prior.Top - sample.Top) <= 12 && Math.Abs(prior.Bottom - sample.Bottom) <= 12) continue;
            Flush(sample.Index);
            previous = text.Length == 0 ? null : sample with { Text = text };
        }
        Flush(expectedIndex);
        return output.ToArray();

        void Flush(int end)
        {
            if (previous is not { } start) return;
            var position = new Cue(TimeSpan.FromMilliseconds(start.Index * 250L),
                TimeSpan.FromMilliseconds(end * 250L), start.Text);
            output.Add(new(position, start.Center, start.Top, start.Bottom));
        }
    }

    public static string WriteAss(VideoRegion region, IReadOnlyList<PositionedCue> original, IReadOnlyList<Cue> translation,
        IReadOnlyList<Cue>? speech = null, Action<string>? log = null) =>
        AssCaptionLayout.Render(region, original, translation, speech ?? [], log);

    public static async Task<VideoRegion> GetFullRegionAsync(string media, string scratch,
        Action<string> log, CancellationToken token)
    {
        var preview = Path.Combine(scratch, "geometry.png");
        var exit = await ProcessRunner.RunAsync("ffmpeg",
            ["-nostdin", "-v", "error", "-i", media, "-map", "0:v:0", "-frames:v", "1", "-update", "1", preview],
            scratch, log, token).ConfigureAwait(false);
        if (exit != 0 || !File.Exists(preview)) throw new IOException("영상 프레임 크기를 확인할 수 없습니다.");
        using var stream = File.OpenRead(preview);
        var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
        return new VideoRegion(frame.PixelWidth, frame.PixelHeight, 0, 0, frame.PixelWidth, frame.PixelHeight);
    }

    public static async Task<bool> HasAudioAsync(string media, string scratch,
        Action<string> log, CancellationToken token)
    {
        var hasAudio = false;
        var exit = await ProcessRunner.RunAsync("ffprobe",
            ["-v", "error", "-select_streams", "a:0", "-show_entries", "stream=index", "-of", "csv=p=0", media],
            scratch, line => { if (int.TryParse(line, out _)) hasAudio = true; else log(line); }, token).ConfigureAwait(false);
        if (exit != 0) throw new IOException("영상의 음성 트랙을 확인할 수 없습니다.");
        return hasAudio;
    }

    private sealed record Sample(int Index, string Text, int Center, int Top, int Bottom);

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
}
