using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace EasyWhisperJav.Models;

public enum JobState { Waiting, Asr, Translating, Validating, Completed, Skipped, Failed, Cancelled }

public sealed class QueueItem(string path, string? scanRoot) : INotifyPropertyChanged
{
    public string Path { get; } = path;
    public string? ScanRoot { get; } = scanRoot;
    public string Name => System.IO.Path.GetFileName(Path);

    public JobState State { get; private set; } = JobState.Waiting;
    public string Detail { get; private set; } = "";
    public SubtitlePaths? Subtitles { get; set; }
    public string Status => State switch
    {
        JobState.Waiting => "대기", JobState.Asr => "ASR 진행 중",
        JobState.Translating => "번역 진행 중", JobState.Validating => "검증 중",
        JobState.Completed => "완료", JobState.Skipped => "건너뜀",
        JobState.Failed => "실패", JobState.Cancelled => "중단",
        _ => State.ToString()
    };

    public void SetState(JobState state, string detail = "")
    {
        State = state;
        Detail = detail;
        Notify(nameof(State));
        Notify(nameof(Status));
        Notify(nameof(Detail));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
