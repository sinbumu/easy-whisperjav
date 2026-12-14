using System.Text.RegularExpressions;

namespace EasyWhisperJav.Services;

public static partial class TranslationPrompt
{
    public static string Template(string source, string target)
    {
        var rules = target == "korean"
            ? """
              자연스럽고 간결한 한국어 구어체 자막으로 번역하세요. 원문의 의미와 감정 강도를 유지하세요.
              앞뒤 장면과 인물 관계를 참고해 같은 상대에게 쓰는 반말·존댓말과 한글 호칭을 일관되게 유지하세요.
              의성어·감탄사·말줄임표는 한국어 대사처럼 자연스럽게 옮기고 번역투는 피하세요.
              자막 본문은 한국어, 필요한 숫자와 문장부호만 씁니다. 원문, 한자, 가나, 영어, XML·HTML, 해설은 본문에 쓰지 마세요.
              """
            : "Preserve the meaning, register, character names and style of the dialogue. Use the target language in subtitle text and avoid markup or commentary.";
        return $"""
            ### prompt
            Translate {source} subtitles into {target}.

            ### instructions
            {rules}

            ### retry_instructions
            Translate every requested cue separately and in order. Keep the established register. Check for untranslated text, stray markup and missing cues.
            """;
    }

    public static (string Main, string Retry) Instructions(string text)
    {
        var sections = SectionHeader().Matches(text);
        if (sections.Count == 0) return (text.Trim(), "");
        var main = new List<string>();
        var retry = "";
        for (var i = 0; i < sections.Count; i++)
        {
            var header = sections[i];
            var end = i + 1 < sections.Count ? sections[i + 1].Index : text.Length;
            var body = text[(header.Index + header.Length)..end].Trim();
            if (header.Groups[1].Value.Equals("retry_instructions", StringComparison.OrdinalIgnoreCase))
                retry = body;
            else if (header.Groups[1].Value.ToLowerInvariant() is "prompt" or "instructions")
                main.Add(body);
        }
        return (string.Join("\n\n", main), retry);
    }

    [GeneratedRegex(@"(?im)^###[ \t]+([a-z_]+)[ \t]*\r?$")]
    private static partial Regex SectionHeader();
}
