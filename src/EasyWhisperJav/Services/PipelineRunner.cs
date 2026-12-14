using EasyWhisperJav.Models;

namespace EasyWhisperJav.Services;

public sealed class PipelineRunner(OllamaTranslator translator)
{
    public async Task<(JobState State, string Detail)> RunAsync(QueueItem item, AppSettings settings, WhisperTools tools,
        string instructions, Action<JobState> state, Action<string> log, CancellationToken token)
    {
        var output = MediaPaths.GetOutputPath(item, settings);
        if (settings.SkipExisting && File.Exists(output)) return (JobState.Skipped, output);
        var scratch = Directory.CreateTempSubdirectory("easy-whisperjav-");
        try
        {
            state(JobState.Asr);
            var arguments = new List<string>
            {
                item.Path, "--mode", settings.AsrMode, "--language", settings.SourceLanguage,
                "--sensitivity", settings.Sensitivity, "--no-signature", "--no-asr-telemetry",
                "--output-format", "srt", "--output-dir", scratch.FullName
            };
            if (settings.AsrMode == "qwen") arguments.AddRange(["--qwen-generator", settings.Generator]);
            var exit = await ProcessRunner.RunAsync(tools.Asr, arguments, scratch.FullName, log, token).ConfigureAwait(false);
            if (exit != 0) throw new InvalidOperationException($"WhisperJAV ASR 종료 코드 {exit}. 로그를 확인하세요.");
            var sources = scratch.GetFiles("*.srt", SearchOption.TopDirectoryOnly);
            if (sources.Length != 1) throw new IOException($"WhisperJAV가 예상한 단일 SRT를 생성하지 않았습니다 ({sources.Length}개).");
            var original = SubtitleValidator.Read(sources[0].FullName);

            state(JobState.Translating);
            var translation = await translator.TranslateAsync(original, settings, instructions, log, token).ConfigureAwait(false);
            state(JobState.Validating);
            var folder = Path.GetDirectoryName(output)!;
            Directory.CreateDirectory(folder);
            using var publish = new OutputTransaction(folder);
            var korean = publish.Stage(output, SubtitleValidator.WriteSrt(translation));
            var result = SubtitleValidator.Validate(original, SubtitleValidator.Read(korean), settings.TargetLanguage);
            if (settings.ValidateQuality && !result.IsClean)
                throw new FormatException($"품질 검사 실패 · {result}");
            if (settings.KeepSource) publish.Stage(MediaPaths.SourceSubtitlePath(output, settings.SourceLanguage),
                File.ReadAllText(sources[0].FullName));
            if (settings.GenerateLrc) publish.Stage(Path.ChangeExtension(output, ".lrc"), SubtitleValidator.ToLrc(translation));
            token.ThrowIfCancellationRequested();
            return publish.Commit(output, settings.SkipExisting)
                ? (JobState.Completed, $"{result} · {output}")
                : (JobState.Skipped, output);
        }
        finally
        {
            try { scratch.Delete(recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { log($"임시 폴더를 정리하지 못했습니다 · {scratch.FullName}"); }
        }
    }
}
