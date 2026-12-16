using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Input;
using EasyWhisperJav.Services;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using EasyWhisperJav.Models;
using EasyWhisperJav.ViewModels;
using Microsoft.Win32;

namespace EasyWhisperJav.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel vm;
    private readonly DispatcherTimer saveTimer;
    private readonly List<FrameworkElement> numericFields = [];
    private bool closing;

    public MainWindow()
    {
        vm = new MainViewModel(Dispatcher);
        saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); vm.Save(); };
        InitializeComponent();
        BuildSettings();
        DataContext = vm;
        Loaded += async (_, _) => await vm.ConnectAsync(false, false);
    }

    private void BuildSettings()
    {
        var connection = Group("로컬 연결");
        Field(connection, "WhisperJAV 경로", TextField("WhisperPath"),
            Button("파일", PickWhisperExe), Button("폴더", () => PickFolder(path => vm.Settings.WhisperPath = path)));
        Field(connection, "Ollama 주소", TextField("OllamaEndpoint"),
            Button("연결 테스트", async () => await vm.ConnectAsync(false, true)));
        Field(connection, "번역 모델", Choice("Model", "Models", true),
            Button("모델 새로고침", async () => await vm.ConnectAsync(false, false)));
        connection.Children.Add(Button("WhisperJAV 자동 감지", async () => await vm.ConnectAsync(true, true)));
        Field(connection, "OCR Python 경로", TextField("OcrPythonPath"),
            Button("파일", PickOcrPython));

        var translation = Group("음성 인식 및 번역");
        var fields = new UniformGrid { Columns = 3 };
        foreach (var entry in new (string Label, FrameworkElement Editor)[]
        {
            ("ASR 모드", Choice("AsrMode", "Modes")), ("qwen 생성기", Choice("Generator", "Generators")),
            ("ASR 민감도", Choice("Sensitivity", "Sensitivities")), ("소스 언어", Choice("SourceLanguage", "Sources")),
            ("대상 언어", Choice("TargetLanguage", "Targets")), ("최대 자막 배치 크기", TextField("BatchSize", true)),
            ("컨텍스트 (num_ctx)", TextField("ContextTokens", true)), ("최대 출력 토큰", TextField("MaxTokens", true)),
            ("온도 (temperature)", TextField("Temperature", true))
        })
        {
            var cell = new StackPanel { Margin = new Thickness(0, 0, 12, 7) };
            cell.Children.Add(Label(entry.Label, entry.Editor));
            cell.Children.Add(entry.Editor);
            fields.Children.Add(cell);
        }
        translation.Children.Add(fields);
        translation.Children.Add(Check("Thinking 끄기 (think: false)", "DisableThinking"));
        Field(translation, "번역 지침 파일", TextField("InstructionsPath"),
            Button("파일 선택", PickInstructions), Button("지침 편집", () => EditPrompt(false)),
            Button("기본 템플릿", () => EditPrompt(true)));

        var output = Group("자막 출력");
        Field(output, "출력 폴더", TextField("OutputFolder"),
            Button("폴더 지정", () => PickFolder(path => vm.Settings.OutputFolder = path)));
        output.Children.Add(new TextBlock { Text = "출력 폴더가 비어 있으면 원본 옆에 저장합니다.", Margin = new Thickness(0, 1, 0, 6) });
        var options = new WrapPanel();
        foreach (var (label, name) in new[]
        {
            ("추가한 폴더 구조 유지", "PreserveFolders"), ("기존 최종 SRT 건너뛰기", "SkipExisting"),
            ("원본 언어 SRT 보관", "KeepSource"), ("LRC 함께 생성", "GenerateLrc"), ("자막 품질 검사", "ValidateQuality")
        }) options.Children.Add(Check(label, name));
        output.Children.Add(options);
        var location = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 5, 0, 0) };
        location.SetBinding(TextBlock.TextProperty, new Binding("SettingsLocation") { StringFormat = "설정 위치 · {0}" });
        SettingsPanel.Children.Add(location);
    }

    private StackPanel Group(string caption)
    {
        var panel = new StackPanel();
        SettingsPanel.Children.Add(new GroupBox
        {
            Header = caption, Content = panel, Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 9)
        });
        return panel;
    }

    private static void Field(Panel parent, string label, FrameworkElement input, params Button[] buttons)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        var title = Label(label, input);
        title.Width = 133;
        title.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(title, Dock.Left);
        row.Children.Add(title);
        var actions = new WrapPanel { Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(actions, Dock.Right);
        foreach (var button in buttons) actions.Children.Add(button);
        row.Children.Add(actions);
        input.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(input);
        parent.Children.Add(row);
    }

    private static TextBlock Label(string text, FrameworkElement input)
    {
        AutomationProperties.SetName(input, text);
        return new TextBlock { Text = text, Margin = new Thickness(0, 0, 0, 3) };
    }

    private static Button Button(string label, Action handler)
    {
        var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left };
        button.Click += (_, _) => handler();
        return button;
    }

    private static Binding Setting(string property) => new($"Settings.{property}")
    {
        Mode = BindingMode.TwoWay, NotifyOnSourceUpdated = true, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged,
        ValidatesOnExceptions = true
    };

    private TextBox TextField(string property, bool numeric = false)
    {
        var field = new TextBox { MinWidth = 70 };
        field.SetBinding(TextBox.TextProperty, Setting(property));
        if (numeric) numericFields.Add(field);
        return field;
    }

    private static ComboBox Choice(string property, string items, bool editable = false)
    {
        var box = new ComboBox { IsEditable = editable };
        box.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(items));
        box.SetBinding(editable ? ComboBox.TextProperty : Selector.SelectedItemProperty, Setting(property));
        return box;
    }

    private static CheckBox Check(string label, string property)
    {
        var box = new CheckBox { Content = label };
        box.SetBinding(ToggleButton.IsCheckedProperty, Setting(property));
        return box;
    }

    private async void AddFiles(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog { Multiselect = true,
            Filter = "지원 미디어|*.wav;*.mp3;*.flac;*.m4a;*.ogg;*.mp4;*.mkv;*.avi;*.webm" };
        if (picker.ShowDialog(this) == true) await vm.AddAsync(picker.FileNames);
    }
    private async void AddFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "입력 폴더 선택" };
        if (picker.ShowDialog(this) == true) await vm.AddAsync([picker.FolderName]);
    }

    private void WindowDragOver(object sender, DragEventArgs e)
    {
        e.Effects = vm.IsIdle && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }
    private async void WindowDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
        {
            e.Handled = true;
            await vm.AddAsync(paths);
        }
    }

    private async void Start(object sender, RoutedEventArgs e) { if (CanRun()) await vm.RunAsync(false); }
    private async void Retry(object sender, RoutedEventArgs e) { if (CanRun()) await vm.RunAsync(true); }
    private bool CanRun()
    {
        if (!numericFields.Any(Validation.GetHasError)) return true;
        vm.Status = "환경 및 출력 탭에서 올바른 숫자를 입력하세요.";
        return false;
    }
    private void Cancel(object sender, RoutedEventArgs e) => vm.Cancel();
    private void Remove(object sender, RoutedEventArgs e) => vm.Remove(QueueGrid.SelectedItems.OfType<QueueItem>());

    private void SelectVideoRegion(object sender, RoutedEventArgs e)
    {
        if (!vm.IsIdle) return;
        if (QueueGrid.SelectedItem is not QueueItem item || !MediaPaths.IsVideo(item.Path))
        {
            vm.Status = "큐에서 영상 파일을 한 개 선택하세요.";
            return;
        }

        var dialog = new VideoRegionWindow(item.Path, item.OcrRegion) { Owner = this };
        if (dialog.ShowDialog() == true) vm.SetVideoRegion(item, dialog.Region);
    }

    private void PickOcrPython()
    {
        var picker = new OpenFileDialog { Filter = "Python 실행 파일|python.exe" };
        if (picker.ShowDialog(this) != true) return;
        vm.Settings.OcrPythonPath = picker.FileName;
        vm.RefreshSettings();
    }

    private void SetupQueueRow(object sender, DataGridRowEventArgs e)
    {
        var row = e.Row;
        if (row.ContextMenu is not null) return;
        var remove = new MenuItem { Header = "목록에서 삭제", Tag = "remove" };
        var folder = new MenuItem { Header = "폴더 열기" };
        var delete = new MenuItem { Header = "자막 삭제…", Tag = "delete" };
        remove.Click += RemoveQueueItem;
        folder.Click += OpenQueueFolder;
        delete.Click += DeleteQueueSubtitles;

        var menu = new ContextMenu();
        menu.Items.Add(remove);
        menu.Items.Add(folder);
        menu.Items.Add(delete);
        menu.Opened += (_, args) =>
        {
            menu.DataContext = row.Item;
            QueueMenuOpened(menu, args);
        };
        row.ContextMenu = menu;
        row.MouseDoubleClick += QueueRowDoubleClick;
    }

    private void SetupHistoryRow(object sender, DataGridRowEventArgs e)
    {
        var row = e.Row;
        if (row.ContextMenu is not null) return;
        var folder = new MenuItem { Header = "자막 폴더 열기" };
        var remove = new MenuItem { Header = "기록 삭제" };
        folder.Click += (_, _) =>
        {
            if (row.Item is HistoryEntry entry) OpenContainingFolder(entry.Subtitles.Translated);
        };
        remove.Click += (_, _) =>
        {
            if (row.Item is HistoryEntry entry) vm.RemoveHistory(entry);
        };
        var menu = new ContextMenu();
        menu.Items.Add(folder);
        menu.Items.Add(remove);
        row.ContextMenu = menu;
        row.MouseDoubleClick += (_, args) =>
        {
            if (args.ChangedButton != MouseButton.Left || row.Item is not HistoryEntry entry) return;
            args.Handled = true;
            OpenContainingFolder(entry.Subtitles.Translated);
        };
    }

    private void OpenSelectedHistoryFolder(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is HistoryEntry entry) OpenContainingFolder(entry.Subtitles.Translated);
    }

    private void RemoveSelectedHistory(object sender, RoutedEventArgs e)
    {
        if (HistoryGrid.SelectedItem is HistoryEntry entry) vm.RemoveHistory(entry);
    }

    private void QueueRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || sender is not DataGridRow { Item: QueueItem { State: JobState.Completed } item })
            return;
        e.Handled = true;
        OpenContainingFolder(item.Path);
    }

    private void QueueMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu { DataContext: QueueItem item } menu) return;
        var subtitles = item.Subtitles ?? MediaPaths.GetSubtitlePaths(item, vm.Settings);
        foreach (var option in menu.Items.OfType<MenuItem>())
        {
            if (option.Tag as string == "remove") option.IsEnabled = vm.IsIdle;
            if (option.Tag as string == "delete")
                option.IsEnabled = vm.IsIdle && subtitles.All().Any(File.Exists);
        }
    }

    private void RemoveQueueItem(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: QueueItem item }) vm.Remove([item]);
    }

    private void OpenQueueFolder(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: QueueItem item }) OpenContainingFolder(item.Path);
    }

    private void OpenContainingFolder(string path)
    {
        try
        {
            var folder = Path.GetDirectoryName(path);
            if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("파일이 있던 폴더를 찾을 수 없습니다.");
            using var process = Process.Start(new ProcessStartInfo(folder!) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException)
        { vm.Status = $"폴더를 열지 못했습니다 · {ex.Message}"; }
    }

    private void DeleteQueueSubtitles(object sender, RoutedEventArgs e)
    {
        if (!vm.IsIdle || sender is not MenuItem { DataContext: QueueItem item }) return;
        try
        {
            var paths = SubtitleFiles.FindForDeletion(item, vm.Jobs, vm.Settings);
            if (paths.Length == 0)
            {
                vm.Status = "삭제할 자막 파일이 없습니다.";
                return;
            }
            var message = "다음 자막을 삭제하시겠습니까?\n\n" + string.Join("\n", paths);
            if (MessageBox.Show(this, message, "자막 삭제", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                    MessageBoxResult.No) != MessageBoxResult.Yes)
                return;

            try
            {
                foreach (var path in paths) SubtitleFiles.Recycle(path);
                vm.Status = $"자막 {paths.Length}개를 삭제했습니다.";
            }
            finally { vm.RefreshSubtitleStatus(item); }
        }
        catch (OperationCanceledException) { vm.Status = "자막 삭제를 취소했습니다."; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or NotSupportedException)
        { vm.Status = $"자막을 삭제하지 못했습니다 · {ex.Message}"; }
    }

    private void PickWhisperExe()
    {
        var picker = new OpenFileDialog { Filter = "WhisperJAV CLI|whisperjav.exe;whisperjav-translate.exe" };
        if (picker.ShowDialog(this) == true) { vm.Settings.WhisperPath = picker.FileName; vm.RefreshSettings(); }
    }
    private void PickFolder(Action<string> set)
    {
        var picker = new OpenFolderDialog();
        if (picker.ShowDialog(this) == true) { set(picker.FolderName); vm.RefreshSettings(); }
    }
    private void PickInstructions()
    {
        var picker = new OpenFileDialog { Filter = "텍스트 지침|*.txt;*.md|모든 파일|*.*" };
        if (picker.ShowDialog(this) == true) { vm.Settings.InstructionsPath = picker.FileName; vm.RefreshSettings(); }
    }

    private void EditPrompt(bool template)
    {
        try
        {
            var editor = new TextBox
            {
                Text = template ? vm.PromptTemplate() : vm.LoadPrompt(), AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            var content = new DockPanel { Margin = new Thickness(16) };
            var dialog = new Window { Title = "번역 지침 편집", Width = 680, Height = 500,
                MinWidth = 390, MinHeight = 320, Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = content, ShowInTaskbar = false, FontFamily = FontFamily };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 8, 0, 0) };
            DockPanel.SetDock(actions, Dock.Bottom);
            var save = Button("지침 저장", () => dialog.DialogResult = true);
            save.IsDefault = true;
            var cancel = Button("취소", () => dialog.DialogResult = false);
            cancel.IsCancel = true;
            actions.Children.Add(cancel);
            actions.Children.Add(save);
            content.Children.Add(actions);
            content.Children.Add(editor);
            if (dialog.ShowDialog() == true) vm.SavePrompt(editor.Text, template);
        }
        catch (Exception ex) { vm.Status = ex.Message; }
    }

    private void SettingsChanged(object sender, DataTransferEventArgs e) { saveTimer.Stop(); saveTimer.Start(); }
    private async void WindowClosing(object? sender, CancelEventArgs e)
    {
        if (vm.IsRunning)
        {
            e.Cancel = true;
            if (closing) return;
            closing = true;
            vm.Cancel();
            while (vm.IsRunning) await Task.Delay(100);
            Close();
        }
        else { saveTimer.Stop(); vm.Save(); }
    }
    private void LogChanged(object sender, TextChangedEventArgs e)
    { if (sender is TextBox box) box.ScrollToEnd(); }
}
