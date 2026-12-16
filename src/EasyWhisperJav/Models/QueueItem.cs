using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace EasyWhisperJav.Models;

public enum JobState { Waiting, Asr, Ocr, Translating, Validating, Completed, Skipped, Failed, Cancelled }

public sealed class QueueItem(string path, string? scanRoot) : INotifyPropertyChanged
{
    public string Path { get; } = path;
    public string? ScanRoot { get; } = scanRoot;
    public string Name => System.IO.Path.GetFileName(Path);

    public JobState State { get; private set; } = JobState.Waiting;
    public string Detail { get; private set; } = "";
    public TimeSpan? Elapsed { get; private set; }
    public string ElapsedDisplay => JobDuration.Format(Elapsed);
    public SubtitlePaths? Subtitles { get; set; }
    public VideoRegion? OcrRegion { get; private set; }
    public double StageProgress { get; private set; }
    public string ProgressText { get; private set; } = "";
    public bool IsProgressIndeterminate { get; private set; }

    public void SetOcrRegion(VideoRegion? region)
    {
        if (OcrRegion == region) return;
        OcrRegion = region;
        Subtitles = null;
        SetState(JobState.Waiting, region is null ? "음성 + 화면 OCR · 전체 화면" : "음성 + 화면 OCR · 지정 영역");
    }
    public string Status => State switch
    {
        JobState.Waiting => "대기", JobState.Asr => "ASR 진행 중",
        JobState.Ocr => "영상 OCR 진행 중",
        JobState.Translating => "번역 진행 중", JobState.Validating => "검증 중",
        JobState.Completed => "완료", JobState.Skipped => "건너뜀",
        JobState.Failed => "실패", JobState.Cancelled => "중단",
        _ => State.ToString()
    };

    public void SetState(JobState state, string detail = "")
    {
        State = state;
        Detail = detail;
        if (state == JobState.Waiting) SetElapsed(null);
        var active = state is JobState.Asr or JobState.Ocr or JobState.Translating or JobState.Validating;
        ReportProgress(state == JobState.Completed ? 1 : active ? null : 0,
            state == JobState.Completed ? "100%" : active ? Status : "");
        Notify(nameof(State));
        Notify(nameof(Status));
        Notify(nameof(Detail));
    }

    internal void SetElapsed(TimeSpan? elapsed)
    {
        if (Elapsed == elapsed) return;
        Elapsed = elapsed;
        Notify(nameof(Elapsed));
        Notify(nameof(ElapsedDisplay));
    }

    public void ReportProgress(double? fraction, string text)
    {
        StageProgress = Math.Clamp(fraction.GetValueOrDefault() * 100, 0, 100);
        IsProgressIndeterminate = fraction is null;
        ProgressText = text;
        Notify(nameof(StageProgress));
        Notify(nameof(IsProgressIndeterminate));
        Notify(nameof(ProgressText));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
