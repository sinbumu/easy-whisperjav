using EasyWhisperJav.Models;

namespace EasyWhisperJav.Services;

public sealed class PipelineRunner(OllamaTranslator translator)
{
    public async Task<(JobState State, string Detail)> RunAsync(QueueItem item, AppSettings settings, WhisperTools? tools,
        string instructions, Action<JobState> state, Action<string> log, CancellationToken token,
        Action<double?, string>? progress = null)
    {
        var paths = MediaPaths.GetSubtitlePaths(item, settings);
        if (settings.SkipExisting && File.Exists(paths.Translated)) return (JobState.Skipped, paths.Translated);
        var scratch = Directory.CreateTempSubdirectory("easy-whisperjav-");
        try
        {
            if (MediaPaths.IsVideo(item.Path))
                return await RunVideoAsync(item, paths, settings, tools, instructions, scratch.FullName, state, log, token, progress)
                    .ConfigureAwait(false);

            state(JobState.Asr);
            var source = await RecognizeSpeechAsync(item.Path, settings, tools, scratch.FullName, log, token)
                .ConfigureAwait(false);
            state(JobState.Translating);
            var translation = await translator.TranslateAsync(source.Cues, settings, instructions, log, token,
                TranslationProgress(source.Cues.Count, progress))
                .ConfigureAwait(false);
            state(JobState.Validating);

            var folder = Path.GetDirectoryName(paths.Translated)!;
            Directory.CreateDirectory(folder);
            using var publish = new OutputTransaction(folder);
            var staged = publish.Stage(paths.Translated, SubtitleValidator.WriteSrt(translation));
            var result = SubtitleValidator.Validate(source.Cues, SubtitleValidator.Read(staged), settings.TargetLanguage);
            CheckQuality(result, settings);
            if (settings.KeepSource) publish.Stage(paths.Source, File.ReadAllText(source.Path!));
            if (settings.GenerateLrc)
                publish.Stage(Path.ChangeExtension(paths.Translated, ".lrc"), SubtitleValidator.ToLrc(translation));
            token.ThrowIfCancellationRequested();
            return publish.Commit(paths.Translated, settings.SkipExisting)
                ? (JobState.Completed, $"{result} · {paths.Translated}")
                : (JobState.Skipped, paths.Translated);
        }
        finally
        {
            try { scratch.Delete(recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { log($"임시 폴더를 정리하지 못했습니다 · {scratch.FullName}"); }
        }
    }

    private async Task<(JobState State, string Detail)> RunVideoAsync(QueueItem item, SubtitlePaths paths,
        AppSettings settings, WhisperTools? tools, string instructions, string scratch,
        Action<JobState> state, Action<string> log, CancellationToken token, Action<double?, string>? progress)
    {
        var videoSettings = settings with { SourceLanguage = "japanese", TargetLanguage = "korean" };
        IReadOnlyList<Cue> speech = [];
        if (await VideoSubtitles.HasAudioAsync(item.Path, scratch, log, token).ConfigureAwait(false))
        {
            state(JobState.Asr);
            speech = (await RecognizeSpeechAsync(item.Path, videoSettings, tools, scratch, log, token, allowEmpty: true)
                .ConfigureAwait(false)).Cues;
        }

        state(JobState.Ocr);
        var region = item.OcrRegion ??
            await VideoSubtitles.GetFullRegionAsync(item.Path, scratch, log, token).ConfigureAwait(false);
        var positioned = await VideoSubtitles.ExtractAsync(item.Path, region, settings.OcrPythonPath, scratch, log, token, progress)
            .ConfigureAwait(false);
        if (speech.Count == 0 && positioned.Length == 0)
            throw new FormatException("영상에서 음성 대사나 화면 자막을 찾지 못했습니다.");

        state(JobState.Translating);
        var screen = positioned.Select(entry => entry.Cue).ToArray();
        var total = speech.Count + screen.Length;
        var spokenKorean = speech.Count == 0 ? [] :
            await translator.TranslateAsync(speech, videoSettings, instructions, log, token,
                TranslationProgress(total, progress)).ConfigureAwait(false);
        var screenKorean = screen.Length == 0 ? [] :
            await translator.TranslateAsync(screen, videoSettings, instructions, log, token,
                TranslationProgress(total, progress, speech.Count)).ConfigureAwait(false);

        state(JobState.Validating);
        CheckQuality(SubtitleValidator.Validate(speech, spokenKorean, "korean"), settings);
        CheckQuality(SubtitleValidator.Validate(screen, screenKorean, "korean"), settings);
        var folder = Path.GetDirectoryName(paths.Translated)!;
        Directory.CreateDirectory(folder);
        using var publish = new OutputTransaction(folder);
        publish.Stage(paths.Translated, VideoSubtitles.WriteAss(region, positioned, screenKorean, spokenKorean, log));
        if (settings.KeepSource)
        {
            if (speech.Count > 0) publish.Stage(paths.Source, SubtitleValidator.WriteSrt(speech));
            if (screen.Length > 0) publish.Stage(paths.ScreenSource!, SubtitleValidator.WriteSrt(screen));
        }
        token.ThrowIfCancellationRequested();
        return publish.Commit(paths.Translated, settings.SkipExisting)
            ? (JobState.Completed, $"음성 {speech.Count}개 · 화면 {screen.Length}개 · {paths.Translated}")
            : (JobState.Skipped, paths.Translated);
    }

    private static async Task<(IReadOnlyList<Cue> Cues, string? Path)> RecognizeSpeechAsync(string input,
        AppSettings settings, WhisperTools? tools, string scratch, Action<string> log, CancellationToken token,
        bool allowEmpty = false)
    {
        if (tools is null) throw new InvalidOperationException("WhisperJAV venv Scripts 폴더를 지정하세요.");
        var arguments = new List<string>
        {
            input, "--mode", settings.AsrMode, "--language", settings.SourceLanguage,
            "--sensitivity", settings.Sensitivity, "--no-signature", "--no-asr-telemetry",
            "--output-format", "srt", "--output-dir", scratch
        };
        if (settings.AsrMode == "qwen") arguments.AddRange(["--qwen-generator", settings.Generator]);
        var exit = await ProcessRunner.RunAsync(tools.Asr, arguments, scratch, log, token).ConfigureAwait(false);
        if (exit != 0) throw new InvalidOperationException($"WhisperJAV ASR 종료 코드 {exit}. 로그를 확인하세요.");
        var sources = Directory.GetFiles(scratch, "*.srt", SearchOption.TopDirectoryOnly);
        if (allowEmpty && (sources.Length == 0 || (sources.Length == 1 && string.IsNullOrWhiteSpace(File.ReadAllText(sources[0])))))
            return ([], null);
        if (sources.Length != 1) throw new IOException($"WhisperJAV가 예상한 단일 SRT를 생성하지 않았습니다 ({sources.Length}개).");
        return (SubtitleValidator.Read(sources[0]), sources[0]);
    }

    private static Action<int> TranslationProgress(int total, Action<double?, string>? report, int offset = 0)
    {
        void Update(int count)
        {
            var completed = offset + count;
            report?.Invoke(total > 0 ? (double)completed / total : null, $"번역 {completed}/{total}개");
        }
        Update(0);
        return Update;
    }

    private static void CheckQuality(ValidationResult result, AppSettings settings)
    {
        if (settings.ValidateQuality && !result.IsClean)
            throw new FormatException($"품질 검사 실패 · {result}");
    }
}
