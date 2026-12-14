namespace EasyWhisperJav.Models;

public sealed record Cue(TimeSpan Start, TimeSpan End, string Text);
public sealed record ValidationResult(int CueCount, int HanCount, int TagCount, int LatinCount, int KanaCount)
{
    public bool IsClean => HanCount == 0 && TagCount == 0 && LatinCount == 0 && KanaCount == 0;
    public override string ToString() =>
        $"자막 {CueCount}개 · 한자 {HanCount} · 태그 {TagCount} · 로마자 {LatinCount} · 가나 {KanaCount}";
}
