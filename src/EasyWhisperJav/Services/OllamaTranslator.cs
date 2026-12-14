using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using EasyWhisperJav.Models;

namespace EasyWhisperJav.Services;

public sealed partial class OllamaTranslator(HttpClient client)
{
    public async Task<IReadOnlyList<Cue>> TranslateAsync(IReadOnlyList<Cue> source, AppSettings settings,
        string instructions, Action<string> log, CancellationToken token)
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
            // A short, schema-constrained request drops the numbered batch framing that can cause repetition.
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                log($"자막 {index + 1} 단건 복구 · JSON 형식" + (attempt > 0 ? " · 문맥 최소화" : ""));
                var languageRule = settings.TargetLanguage == "korean"
                    ? "한글 대사와 필요한 숫자·문장부호만 사용하세요. 이름과 로마자 단어는 한글로 음역하거나 자연스러운 한국어로 옮기세요."
                    : $"Use only natural {settings.TargetLanguage} in subtitle text.";
                var korean = settings.TargetLanguage == "korean";
                var request = korean && attempt > 0
                    ? $"다음 {settings.SourceLanguage} 대사 한 줄을 자연스러운 한국어로 옮기세요. 고유명사, 영문 및 외래어는 한글로 음역하세요. 응답에는 완성된 한국어 대사 한 줄을 넣으세요.\n\n원문 대사:\n{source[index].Text}"
                    : $"""
                        Translate exactly one subtitle from {settings.SourceLanguage} into {settings.TargetLanguage}.
                        {languageRule}
                        Return one concise subtitle in the JSON text field. Use one line. Do not repeat the subtitle or include labels, XML, explanations, or untranslated words.
                        {(attempt == 0 ? $"Use the surrounding lines only for meaning and register.\nPrevious translations:\n{prior}\nFollowing source lines:\n{next}" : "Translate the source subtitle alone and keep the speaker's register.")}
                        Source subtitle:
                        {source[index].Text}
                        """;
                var schema = korean && settings.ValidateQuality ? KoreanSingleCueSchema : SingleCueSchema;
                try
                {
                    var answer = await ChatAsync(url, settings, request, 0, token, schema).ConfigureAwait(false);
                    var cue = source[index] with { Text = ReadSingleCue(answer) };
                    var result = SubtitleValidator.Validate([source[index]], [cue], settings.TargetLanguage);
                    if (settings.ValidateQuality && !result.IsClean) throw new FormatException(result.ToString());
                    output.Add(cue);
                    return;
                }
                catch (Exception ex) when (ex is FormatException or RetryableOllamaException)
                {
                    log($"자막 {index + 1} 단건 복구 실패 · {ex.Message}");
                    if (attempt > 0)
                        throw new InvalidOperationException($"자막 {index + 1} 번역 재시도 실패 · {ex.Message}", ex);
                }
            }
        }

    }

    private async Task<string> ChatAsync(Uri url, AppSettings settings, string prompt, double temperature, CancellationToken token, object? format = null)
    {
        var payload = new Dictionary<string, object>
        {
            ["model"] = settings.Model, ["stream"] = false,
            ["messages"] = new[] { new { role = "user", content = prompt } },
            ["options"] = new { num_ctx = settings.ContextTokens, num_predict = settings.MaxTokens, temperature }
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

    private static readonly object KoreanSingleCueSchema = new
    {
        type = "object",
        properties = new
        {
            text = new { type = "string", pattern = "^[가-힣0-9 .,!?'…“”‘’~·:;()–—-]+$", minLength = 1 }
        },
        required = new[] { "text" },
        additionalProperties = false
    };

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
