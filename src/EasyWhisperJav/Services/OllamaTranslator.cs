using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using EasyWhisperJav.Models;

namespace EasyWhisperJav.Services;

public sealed partial class OllamaTranslator(HttpClient client)
{
    public async Task<IReadOnlyList<Cue>> TranslateAsync(IReadOnlyList<Cue> source, AppSettings settings,
        string instructions, Action<string> log, CancellationToken token, Action<int>? progress = null)
    {
        var url = new Uri(EnvironmentDetector.LocalEndpoint(settings.OllamaEndpoint), "api/chat");
        var (prompt, retryPrompt) = TranslationPrompt.Instructions(instructions);
        var output = new List<Cue>(source.Count);
        try
        {
            for (var start = 0; start < source.Count; start += settings.BatchSize)
                await TranslateRangeAsync(start, Math.Min(source.Count, start + settings.BatchSize)).ConfigureAwait(false);
            return output;
        }
        finally
        {
            // Release this model before the next file's ASR starts, including after cancellation.
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                using var response = await client.PostAsJsonAsync(
                    new Uri(url, "generate"), new { model = settings.Model, keep_alive = 0 }, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) log($"Ollama 모델 해제 요청 · HTTP {(int)response.StatusCode}");
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            { log("Ollama 모델 해제 여부를 확인하지 못했습니다."); }
        }

        async Task TranslateRangeAsync(int start, int end)
        {
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                log($"Ollama 번역 · 자막 {start + 1}–{end}/{source.Count}" + (attempt > 0 ? " · 재시도" : ""));
                var prior = string.Join("\n", output.Skip(Math.Max(0, start - 4)).Select(cue => cue.Text));
                var next = string.Join("\n", source.Skip(end).Take(2).Select(cue => cue.Text));
                var lines = string.Join("\n\n", Enumerable.Range(start, end - start).Select(i =>
                    $"#{i + 1}\nOriginal>\n{source[i].Text}"));
                var request = $"""
                    Source language: {settings.SourceLanguage}. Target language: {settings.TargetLanguage}.
                    {prompt}
                    Return exactly one block for every numbered cue, in order. Use a line with #number, then a line with Translation>, then only the translated subtitle. Do not echo Original>, any XML tags, or unnumbered remarks. Context notes below are not cues to translate.
                    {(attempt == 0 ? "" : $"Follow the numbered output format exactly. {retryPrompt}")}

                    Previous translated context:
                    {prior}

                    Following source context:
                    {next}

                    Cues to translate:
                    {lines}
                    """;
                try
                {
                    var temperature = attempt == 0 ? settings.Temperature : settings.Temperature / 2;
                    var answer = await ChatAsync(url, settings, request, temperature, token).ConfigureAwait(false);
                    var batch = ParseBatch(answer, source, start, end);
                    var result = SubtitleValidator.Validate(source.Skip(start).Take(end - start).ToArray(), batch, settings.TargetLanguage);
                    if (settings.ValidateQuality && !result.IsClean)
                        throw new FormatException(result.ToString());
                    output.AddRange(batch);
                    progress?.Invoke(output.Count);
                    return;
                }
                catch (Exception ex) when (ex is FormatException or RetryableOllamaException)
                {
                    log($"자막 {start + 1}–{end} 번역 실패 · {ex.Message}");
                    if (attempt == 0) continue;
                    if (end - start == 1)
                    {
                        await RecoverCueAsync(start, prior, next).ConfigureAwait(false);
                        return;
                    }
                    var middle = start + (end - start) / 2;
                    log($"자막 {start + 1}–{end} 구간을 나눠 재시도합니다.");
                    await TranslateRangeAsync(start, middle).ConfigureAwait(false);
                    await TranslateRangeAsync(middle, end).ConfigureAwait(false);
                    return;
                }
            }
        }

        async Task RecoverCueAsync(int index, string prior, string next)
        {
            var korean = settings.TargetLanguage == "korean";
            var koreanQuality = korean && settings.ValidateQuality;
            var sourceText = source[index].Text;
            var sourceLabel = settings.SourceLanguage == "japanese" ? "일본어" : settings.SourceLanguage;
            var characterLimit = Math.Clamp(sourceText.Length, 16, 128) * 4;
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                var bounded = attempt == 2;
                var mode = attempt switch { 0 => "JSON 형식", 1 => "문맥 최소화", _ => "길이 제한 및 반복 억제" };
                log($"자막 {index + 1} 단건 복구 · {mode}");
                var languageRule = korean
                    ? "한글 대사와 필요한 숫자·문장부호만 사용하세요. 이름과 로마자 단어는 한글로 음역하거나 자연스러운 한국어로 옮기세요."
                    : $"Use only natural {settings.TargetLanguage} in subtitle text.";
                var request = attempt switch
                {
                    2 => $"{sourceLabel} 문장을 한국어 구어체 자막 한 문장으로 번역하세요. 발화의 의미와 말투를 유지하고 한글로 적으세요.\n{sourceLabel}: {sourceText}\n한국어:",
                    1 when korean => $"다음 {settings.SourceLanguage} 대사 한 줄을 자연스러운 한국어로 옮기세요. 고유명사, 영문 및 외래어는 한글로 음역하세요. 응답에는 완성된 한국어 대사 한 줄을 넣으세요.\n\n원문 대사:\n{sourceText}",
                    _ => $"""
                        Translate exactly one subtitle from {settings.SourceLanguage} into {settings.TargetLanguage}.
                        {languageRule}
                        Return one concise subtitle in the JSON text field. Use one line. Do not repeat the subtitle or include labels, XML, explanations, or untranslated words.
                        {(attempt == 0 ? $"Use the surrounding lines only for meaning and register.\nPrevious translations:\n{prior}\nFollowing source lines:\n{next}" : "Translate the source subtitle alone and keep the speaker's register.")}
                        Source subtitle:
                        {sourceText}
                        """
                };
                var schema = bounded ? CreateKoreanCueSchema(characterLimit) : koreanQuality ? KoreanSingleCueSchema : SingleCueSchema;
                var sampling = bounded ? new RecoverySampling(Math.Max(256, characterLimit * 3), 1.22, 17) : null;
                try
                {
                    var answer = await ChatAsync(url, settings, request, bounded ? 0.45 : 0, token, schema, sampling)
                        .ConfigureAwait(false);
                    var cue = source[index] with { Text = ReadSingleCue(answer) };
                    if (bounded && cue.Text.Length > characterLimit)
                        throw new FormatException("단건 자막이 복구 길이 한도를 초과했습니다.");
                    var result = SubtitleValidator.Validate([source[index]], [cue], settings.TargetLanguage);
                    if (settings.ValidateQuality && !result.IsClean) throw new FormatException(result.ToString());
                    output.Add(cue);
                    progress?.Invoke(output.Count);
                    return;
                }
                catch (Exception ex) when (ex is FormatException or RetryableOllamaException)
                {
                    log($"자막 {index + 1} 단건 복구 실패 · {ex.Message}");
                    if (attempt >= (koreanQuality ? 2 : 1))
                        throw new InvalidOperationException($"자막 {index + 1} 번역 재시도 실패 · {ex.Message}", ex);
                }
            }
        }
    }

    private async Task<string> ChatAsync(Uri url, AppSettings settings, string prompt, double temperature, CancellationToken token, object? format = null, RecoverySampling? sampling = null)
    {
        var options = new Dictionary<string, object>
        {
            ["num_ctx"] = settings.ContextTokens,
            ["num_predict"] = sampling is null ? settings.MaxTokens : Math.Min(settings.MaxTokens, sampling.MaxTokens),
            ["temperature"] = temperature
        };
        if (sampling is not null)
        {
            options["repeat_penalty"] = sampling.RepeatPenalty;
            options["seed"] = sampling.Seed;
        }

        var payload = new Dictionary<string, object>
        {
            ["model"] = settings.Model, ["stream"] = false,
            ["messages"] = new[] { new { role = "user", content = prompt } },
            ["options"] = options
        };
        if (settings.DisableThinking) payload["think"] = false;
        if (format is not null) payload["format"] = format;
        using var response = await client.PostAsJsonAsync(url, payload, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            var messageText = $"Ollama HTTP {status} · {body[..Math.Min(body.Length, 400)]}";
            if ((status is 500 or 502 or 503 or 504) &&
                !body.Contains("unknown model architecture", StringComparison.OrdinalIgnoreCase) &&
                !body.Contains("requires a newer version", StringComparison.OrdinalIgnoreCase) &&
                !body.Contains("out of memory", StringComparison.OrdinalIgnoreCase))
                throw new RetryableOllamaException(messageText);
            throw new HttpRequestException(messageText, null, response.StatusCode);
        }
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: token).ConfigureAwait(false);
        if (data.TryGetProperty("done_reason", out var reason) && reason.GetString() == "length")
            throw new FormatException("Ollama 출력 토큰 한도에 도달했습니다.");
        var message = data.GetProperty("message");
        if (settings.DisableThinking && message.TryGetProperty("thinking", out var thinking) &&
            thinking.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(thinking.GetString()))
            throw new FormatException("Ollama가 think: false 요청에서 사고 응답을 반환했습니다.");
        return message.GetProperty("content").GetString() ?? "";
    }

    public static IReadOnlyList<Cue> ParseBatch(string response, IReadOnlyList<Cue> source, int start, int end)
    {
        response = response.ReplaceLineEndings("\n").Trim();
        var matches = NumberedCue().Matches(response);
        if (matches.Count != end - start || matches[0].Index != 0)
            throw new FormatException($"잘못된 번역 응답 · 자막 {matches.Count}/{end - start}개");
        var output = new List<Cue>(matches.Count);
        for (var i = 0; i < matches.Count; i++)
        {
            if (!int.TryParse(matches[i].Groups[1].Value, out var number) || number != start + i + 1)
                throw new FormatException("번역 자막 번호가 누락되거나 순서가 바뀌었습니다.");
            var value = matches[i].Groups[2].Value.Trim();
            if (string.IsNullOrWhiteSpace(value))
                throw new FormatException($"자막 {number}의 번역이 비어 있습니다.");
            output.Add(source[start + i] with { Text = value });
        }
        return output;
    }

    private static readonly object SingleCueSchema = new
    {
        type = "object",
        properties = new { text = new { type = "string" } },
        required = new[] { "text" },
        additionalProperties = false
    };

    private static readonly object KoreanSingleCueSchema = CreateKoreanCueSchema();
    private const string KoreanCueCharacters = "[가-힣0-9 .,!?'…“”‘’~·:;()–—-]";

    private static object CreateKoreanCueSchema(int? characterLimit = null) => new
    {
        type = "object",
        properties = new
        {
            text = new
            {
                type = "string",
                pattern = "^" + KoreanCueCharacters + (characterLimit is int limit ? $"{{1,{limit}}}" : "+") + "$",
                minLength = 1
            }
        },
        required = new[] { "text" },
        additionalProperties = false
    };

    private sealed record RecoverySampling(int MaxTokens, double RepeatPenalty, int Seed);

    private static string ReadSingleCue(string response)
    {
        try
        {
            using var document = JsonDocument.Parse(response);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String &&
                text.GetString() is { } subtitle && !string.IsNullOrWhiteSpace(subtitle))
                return string.Join(" ", subtitle.ReplaceLineEndings("\n").Split('\n',
                    StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        }
        catch (JsonException ex) { throw new FormatException("단건 자막 JSON이 잘못되었습니다.", ex); }

        throw new FormatException("단건 자막의 번역 본문이 비어 있습니다.");
    }

    private sealed class RetryableOllamaException(string message) : Exception(message);

    [GeneratedRegex(@"(?ms)^#([0-9]+)[ \t]*\n[ \t]*Translation>[ \t]*\n(.*?)(?=^#[0-9]+[ \t]*\n|\z)")]
    private static partial Regex NumberedCue();
}
