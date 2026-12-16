using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using EasyWhisperJav.Models;
using EasyWhisperJav.Services;

namespace EasyWhisperJav.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromMinutes(4) };
    private readonly Dispatcher dispatcher;
    private readonly ConfigStore store = new();
    private readonly EnvironmentDetector detector = new(Http);
    private readonly PipelineRunner pipeline = new(new OllamaTranslator(Http));
    private readonly ConcurrentQueue<string> incoming = new();
    private readonly Queue<string> recent = new();
    private CancellationTokenSource? cancellation;
    private bool busy;
    private string status = "파일이나 폴더를 추가하세요.";

    public MainViewModel(Dispatcher dispatcher)
    {
        this.dispatcher = dispatcher;
        try { Settings = store.Load(); }
        catch (Exception ex)
        {
            Settings = new();
            Status = $"설정을 읽지 못했습니다 · {ex.Message}";
        }
        try
        {
            foreach (var entry in store.LoadHistory()) History.Add(entry);
        }
        catch (Exception ex) { Status = $"작업 히스토리를 읽지 못했습니다 · {ex.Message}"; }
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Background,
            (_, _) => FlushLog(), dispatcher);
        timer.Start();
    }

    public AppSettings Settings { get; }
    public ObservableCollection<QueueItem> Jobs { get; } = [];
    public ObservableCollection<HistoryEntry> History { get; } = [];
    public string HistoryCount => $"기록 {History.Count}건";
    public ObservableCollection<string> Models { get; } = [];
    public string[] Sources { get; } = ["japanese", "korean", "english", "chinese"];
    public string[] Targets { get; } = ["korean", "english", "japanese", "chinese", "french", "spanish", "portuguese", "italian", "thai", "indonesian"];
    public string[] Modes { get; } = ["qwen", "balanced", "fidelity", "fast", "faster", "transformers"];
    public string[] Generators { get; } = ["anime-whisper", "qwen3"];
    public string[] Sensitivities { get; } = ["aggressive", "balanced", "conservative"];
    public string SettingsLocation => store.DirectoryPath;
    public string QueueCount => $"파일 {Jobs.Count}개";
    public bool IsIdle => !busy;
    public bool IsRunning => cancellation is not null;
    public bool CanRetry => IsIdle && Jobs.Any(item => item.State == JobState.Failed);
    public bool CanStart => IsIdle && Jobs.Any(item => item.State is JobState.Waiting or JobState.Cancelled);
    public int Progress { get; private set; }
    public string Status { get => status; set { status = value; Notify(); } }
    public string LogText { get; private set; } = "";

    public void Save()
    {
        try { store.Save(Settings); Notify(nameof(SettingsLocation)); }
        catch (Exception ex) { Status = $"설정을 저장하지 못했습니다 · {ex.Message}"; }
    }

    public void RefreshSettings() { Notify(nameof(Settings)); Save(); }

    public string PromptTemplate() => TranslationPrompt.Template(Settings.SourceLanguage, Settings.TargetLanguage);
    public string LoadPrompt() => string.IsNullOrWhiteSpace(Settings.InstructionsPath) ? PromptTemplate()
        : File.ReadAllText(Settings.InstructionsPath.Trim());

    public void SavePrompt(string text, bool asTemplate)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ArgumentException("지침을 입력하세요.");
        if (asTemplate || string.IsNullOrWhiteSpace(Settings.InstructionsPath)) Settings.InstructionsPath = store.SaveDefaultPrompt(text);
        else ConfigStore.WriteAtomic(Path.GetFullPath(Settings.InstructionsPath.Trim()), text);
        RefreshSettings();
    }

    public async Task AddAsync(string[] paths)
    {
        if (!IsIdle) return;
        SetBusy(true);
        try
        {
            var recursive = Settings.Recursive;
            var found = await Task.Run(() => MediaPaths.Scan(paths, recursive));
            var existing = Jobs.Select(item => item.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added = 0;
            foreach (var job in found)
                if (existing.Add(job.Path)) { Jobs.Add(job); added++; }
            Status = added == 0 ? "추가할 새 미디어 파일이 없습니다." : $"파일 {added}개를 추가했습니다.";
        }
        catch (Exception ex) { Status = $"파일을 추가하지 못했습니다 · {ex.Message}"; }
        finally { SetBusy(false); }
    }

    public void Remove(IEnumerable<QueueItem> items)
    {
        if (!IsIdle) return;
        foreach (var item in items.ToArray()) Jobs.Remove(item);
        SetBusy(false);
    }

    public void SetVideoRegion(QueueItem item, VideoRegion? region)
    {
        if (!IsIdle || !Jobs.Contains(item)) return;
        item.SetOcrRegion(region);
        SetBusy(false);
    }

    public void RefreshSubtitleStatus(QueueItem item)
    {
        var translated = (item.Subtitles ?? MediaPaths.GetSubtitlePaths(item, Settings)).Translated;
        if (!File.Exists(translated) && item.State is JobState.Completed or JobState.Skipped)
            item.SetState(JobState.Waiting, "번역 자막이 삭제되었습니다.");
        SetBusy(false);
    }

    public void RemoveHistory(HistoryEntry entry)
    {
        try
        {
            store.RemoveHistory(entry);
            History.Remove(entry);
            Notify(nameof(HistoryCount));
            Status = "선택한 작업 기록을 삭제했습니다.";
        }
        catch (Exception ex) { Status = $"작업 기록을 삭제하지 못했습니다 · {ex.Message}"; }
    }

    private void RecordCompleted(QueueItem item)
    {
        if (item.State != JobState.Completed || item.Subtitles is null) return;
        var entry = new HistoryEntry(item.Path, item.Subtitles, DateTimeOffset.Now, item.Elapsed);
        try
        {
            store.SaveHistory(entry);
            Notify(nameof(SettingsLocation));
        }
        catch (Exception ex) { AddLog($"작업 기록을 저장하지 못했습니다 · {ex.Message}"); }
        var previous = History.FirstOrDefault(record => record.RecordName == entry.RecordName);
        if (previous is not null) History.Remove(previous);
        History.Insert(0, entry);
        Notify(nameof(HistoryCount));
    }

    public async Task ConnectAsync(bool detect, bool checkCli)
    {
        if (!IsIdle) return;
        SetBusy(true);
        Status = "로컬 환경을 확인하는 중입니다.";
        try
        {
            var messages = new List<string>();
            var tools = EnvironmentDetector.FindWhisper(detect ? null : Settings.WhisperPath);
            if (detect && tools is not null)
            {
                Settings.WhisperPath = Path.GetDirectoryName(tools.Asr)!;
                RefreshSettings();
            }
            if (checkCli && tools is null) messages.Add("WhisperJAV 경로를 확인하세요.");
            if (checkCli && tools is not null)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                try
                {
                    var dir = Path.GetDirectoryName(tools.Asr)!;
                    var exit = await ProcessRunner.RunAsync(tools.Asr, ["--check"], dir, AddLog, timeout.Token);
                    var help = await ProcessRunner.RunAsync(tools.Translate, ["--help"], dir, _ => { }, timeout.Token);
                    messages.Add(exit == 0 && help == 0 ? "WhisperJAV 연결 확인" : "WhisperJAV 검사 실패 · 로그를 확인하세요.");
                }
                catch (Exception ex) { messages.Add($"WhisperJAV 검사 실패 · {ex.Message}"); }
            }
            try
            {
                var names = await detector.ListModelsAsync(Settings.OllamaEndpoint, CancellationToken.None);
                var selection = Settings.Model;
                Models.Clear();
                foreach (var name in names) Models.Add(name);
                Settings.Model = string.IsNullOrWhiteSpace(selection) ? names.FirstOrDefault() ?? "" : selection;
                RefreshSettings();
                messages.Add($"Ollama 모델 {names.Length}개");
            }
            catch (Exception ex) { messages.Add($"Ollama 연결 실패 · {ex.Message}"); }
            Status = string.Join(" | ", messages);
        }
        catch (Exception ex) { Status = ex.Message; }
        finally { SetBusy(false); }
    }

    public void Cancel()
    {
        if (cancellation is null) return;
        Status = "현재 작업을 중단하는 중입니다.";
        cancellation.Cancel();
    }

    public async Task RunAsync(bool failedOnly)
    {
        if (!IsIdle) return;
        var selected = QueueRunner.Select(Jobs, failedOnly);
        if (selected.Length == 0) return;

        using var run = new CancellationTokenSource();
        cancellation = run;
        var token = run.Token;
        Progress = 0;
        SetBusy(true);
        var finished = 0;
        try
        {
            var snapshot = Settings with { Model = Settings.Model.Trim() };
            await QueueRunner.RunAsync(Jobs.ToArray(), selected, snapshot, PrepareAsync,
                item =>
                {
                    Status = $"처리 중 · {item.Name}";
                    AddLog(item.Name);
                },
                (item, count) =>
                {
                    finished = count;
                    RecordCompleted(item);
                    AddLog(item.Detail);
                    Progress = count * 100 / selected.Length;
                    Notify(nameof(Progress));
                }, token);

            async Task<Func<QueueItem, Task<(JobState State, string Detail)>>> PrepareAsync()
            {
                var instructions = LoadPrompt();
                var tools = EnvironmentDetector.FindWhisper(snapshot.WhisperPath);
                if (string.IsNullOrWhiteSpace(snapshot.Model))
                    throw new InvalidOperationException("설치된 Ollama 모델을 선택하세요.");
                if (snapshot.BatchSize is < 1 or > 200 || snapshot.ContextTokens < 512 ||
                    snapshot.MaxTokens < 1 || snapshot.MaxTokens >= snapshot.ContextTokens ||
                    !double.IsFinite(snapshot.Temperature) || snapshot.Temperature is < 0 or > 2)
                    throw new InvalidOperationException("배치 크기, 컨텍스트, 출력 토큰 또는 온도 설정을 확인하세요.");
                var installed = await detector.ListModelsAsync(snapshot.OllamaEndpoint, token);
                if (!installed.Contains(snapshot.Model, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException("선택한 모델이 Ollama에 설치되어 있지 않습니다.");

                var ocrInstructions = string.IsNullOrWhiteSpace(snapshot.InstructionsPath)
                    ? TranslationPrompt.Template("japanese", "korean") : instructions;
                return item => Task.Run(() => pipeline.RunAsync(item, snapshot, tools,
                    MediaPaths.IsVideo(item.Path) ? ocrInstructions : instructions,
                    state => dispatcher.Invoke(() => item.SetState(state)), AddLog, token,
                    (fraction, label) => dispatcher.Invoke(() => item.ReportProgress(fraction, label))), token);
            }
            Status = $"처리한 파일 {finished}개 · 완료 {selected.Count(item => item.State == JobState.Completed)} · " +
                $"건너뜀 {selected.Count(item => item.State == JobState.Skipped)} · 실패 {selected.Count(item => item.State == JobState.Failed)}";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { Status = "작업을 중단했습니다."; }
        catch (Exception ex) { Status = ex.Message; AddLog(ex.Message); }
        finally { cancellation = null; FlushLog(); SetBusy(false); }
    }

    private void AddLog(string value) => incoming.Enqueue(value.Length <= 1600 ? value : value[..1600] + "…");
    private void FlushLog()
    {
        if (incoming.IsEmpty) return;
        while (incoming.TryDequeue(out var line))
        {
            recent.Enqueue(line);
            if (recent.Count > 350) recent.Dequeue();
        }
        LogText = string.Join(Environment.NewLine, recent);
        Notify(nameof(LogText));
    }

    private void SetBusy(bool value)
    {
        busy = value;
        Notify(nameof(IsIdle)); Notify(nameof(IsRunning)); Notify(nameof(CanRetry));
        Notify(nameof(CanStart)); Notify(nameof(QueueCount)); Notify(nameof(Progress));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Notify([CallerMemberName] string? property = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}
