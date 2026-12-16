using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using EasyWhisperJav.Models;
using EasyWhisperJav.Services;

namespace EasyWhisperJav.Tests;

[TestClass]
public sealed class OllamaRetryTests
{
    [TestMethod]
    public async Task SplitsOnlyFailedRangeAfterRepeatedServerErrors()
    {
        var requested = new List<int[]>();
        var completed = new List<int>();
        var handler = new OllamaHandler((numbers, _) =>
        {
            requested.Add(numbers);
            return numbers.Length == 2 && numbers[0] == 3
                ? Json(HttpStatusCode.InternalServerError, new { error = "chat response parse failed" })
                : Translation(numbers);
        });
        using var client = new HttpClient(handler);
        var cues = Enumerable.Range(0, 4)
            .Select(i => new Cue(TimeSpan.FromSeconds(i), TimeSpan.FromSeconds(i + 1), "こんにちは")).ToArray();
        var translated = await new OllamaTranslator(client).TranslateAsync(cues,
            new AppSettings { Model = "test-model", BatchSize = 2 }, "", _ => { }, default, completed.Add);

        CollectionAssert.AreEqual(new[] { "1,2", "3,4", "3,4", "3", "4" },
            requested.Select(numbers => string.Join(",", numbers)).ToArray());
        CollectionAssert.AreEqual(new[] { 2, 3, 4 }, completed);
        Assert.IsTrue(SubtitleValidator.Validate(cues, translated, "korean").IsClean);
        Assert.AreEqual(1, handler.UnloadCalls);
    }

    [TestMethod]
    public async Task StopsOnUnsupportedArchitectureInsteadOfSplitting()
    {
        var attempts = 0;
        using var client = new HttpClient(new OllamaHandler((_, _) =>
        {
            attempts++;
            return Json(HttpStatusCode.InternalServerError, new { error = "unknown model architecture" });
        }));
        var cues = new[] { new Cue(TimeSpan.Zero, TimeSpan.FromSeconds(1), "こんにちは") };

        await Assert.ThrowsExceptionAsync<HttpRequestException>(async () =>
            await new OllamaTranslator(client).TranslateAsync(cues, new AppSettings { Model = "test-model" }, "", _ => { }, default));
        Assert.AreEqual(1, attempts);
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RecoversSingleCueAfterTokenLimitOrLatinLeak(bool tokenLimit)
    {
        var attempts = 0;
        var handler = new OllamaHandler((numbers, body) =>
        {
            attempts++;
            if (attempts <= 2)
                return tokenLimit
                    ? Json(HttpStatusCode.OK, new { done_reason = "length", message = new { content = "partial" } })
                    : Json(HttpStatusCode.OK, new { message = new { content = "#1\nTranslation>\n이건 OK야." } });

            Assert.AreEqual("object", body.GetProperty("format").GetProperty("type").GetString());
            StringAssert.Contains(body.GetProperty("format").GetProperty("properties").GetProperty("text").GetProperty("pattern").GetString()!, "가-힣");
            Assert.AreEqual(0d, body.GetProperty("options").GetProperty("temperature").GetDouble());
            var content = attempts == 3 ? "{\"text\":\"이건 OK야.\"}" : "{\"text\":\"이건 괜찮아.\"}";
            return Json(HttpStatusCode.OK, new { message = new { content } });
        });
        using var client = new HttpClient(handler);
        var cue = new Cue(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), "これは大丈夫");
        var translated = await new OllamaTranslator(client).TranslateAsync([cue],
            new AppSettings { Model = "test-model" }, "", _ => { }, default);

        Assert.AreEqual(4, attempts);
        Assert.AreEqual(cue with { Text = "이건 괜찮아." }, translated[0]);
        Assert.IsTrue(SubtitleValidator.Validate([cue], translated, "korean").IsClean);
        Assert.AreEqual(1, handler.UnloadCalls);
    }

    [TestMethod]
    public async Task BoundsGenerationWhenBothSingleCueRecoveryRequestsHitTokenLimit()
    {
        var calls = 0;
        using var client = new HttpClient(new OllamaHandler((_, body) =>
        {
            calls++;
            if (calls < 5)
                return Json(HttpStatusCode.OK, new { done_reason = "length", message = new { content = "partial" } });

            var options = body.GetProperty("options");
            Assert.AreEqual(256, options.GetProperty("num_predict").GetInt32());
            Assert.AreEqual(1.22, options.GetProperty("repeat_penalty").GetDouble());
            Assert.AreEqual(17, options.GetProperty("seed").GetInt32());
            StringAssert.Contains(body.GetProperty("format").GetProperty("properties").GetProperty("text")
                .GetProperty("pattern").GetString()!, "{1,64}");
            return Json(HttpStatusCode.OK, new { done_reason = "stop", message = new { content = "{\"text\":\"괜찮아.\"}" } });
        }));
        var source = new Cue(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(12), "これは大丈夫");
        var output = await new OllamaTranslator(client).TranslateAsync([source],
            new AppSettings { Model = "test-model" }, "", _ => { }, default);
        Assert.AreEqual(5, calls);
        Assert.AreEqual(source with { Text = "괜찮아." }, output.Single());
    }

    private static HttpResponseMessage Translation(int[] numbers) => Json(HttpStatusCode.OK, new
    {
        message = new { content = string.Join("\n\n", numbers.Select(number => $"#{number}\nTranslation>\n안녕하세요.")) }
    });

    private static HttpResponseMessage Json(HttpStatusCode status, object value) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json") };

    private sealed class OllamaHandler(Func<int[], JsonElement, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int UnloadCalls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.AbsolutePath == "/api/generate")
            {
                UnloadCalls++;
                return Json(HttpStatusCode.OK, new { });
            }
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.IsFalse(body.RootElement.GetProperty("think").GetBoolean());
            var prompt = body.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
            var cues = Regex.Matches(prompt, @"(?m)^#([0-9]+)\nOriginal>")
                .Select(match => int.Parse(match.Groups[1].Value)).ToArray();
            return respond(cues, body.RootElement);
        }
    }
}
