using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using EasyWhisperJav.Models;
using EasyWhisperJav.Services;

namespace EasyWhisperJav.Views;

public partial class VideoRegionWindow : Window
{
    private readonly string media;
    private readonly CancellationTokenSource cancellation = new();
    private Point? start;

    public VideoRegionWindow(string media, VideoRegion? region)
    {
        InitializeComponent();
        this.media = media;
        Region = region;
        Loaded += async (_, _) => await LoadFrameAsync();
        Closed += (_, _) => cancellation.Cancel();
    }

    public VideoRegion? Region { get; private set; }

    private async void ReloadFrame(object sender, RoutedEventArgs e) => await LoadFrameAsync();

    private async Task LoadFrameAsync()
    {
        if (!double.TryParse(TimeBox.Text, out var seconds) || !double.IsFinite(seconds) || seconds < 0)
        {
            StatusText.Text = "0 이상의 재생 시간을 초 단위로 입력하세요.";
            return;
        }

        LoadButton.IsEnabled = false;
        SaveButton.IsEnabled = false;
        StatusText.Text = "영상 프레임을 읽는 중입니다.";
        var scratch = Directory.CreateTempSubdirectory("easy-whisperjav-preview-");
        var frame = Path.Combine(scratch.FullName, "frame.png");
        try
        {
            string? error = null;
            var exit = await ProcessRunner.RunAsync("ffmpeg",
                ["-nostdin", "-v", "error", "-ss", seconds.ToString("R", CultureInfo.InvariantCulture),
                 "-i", media, "-map", "0:v:0", "-frames:v", "1", "-update", "1", frame],
                scratch.FullName, line => error = line, cancellation.Token);
            if (exit != 0 || !File.Exists(frame))
                throw new IOException(error ?? "해당 시간의 영상 프레임이 없습니다.");

            using var stream = File.OpenRead(frame);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            Preview.Source = bitmap;
            Preview.Width = FrameCanvas.Width = bitmap.PixelWidth;
            Preview.Height = FrameCanvas.Height = bitmap.PixelHeight;
            if (Region is { } chosen && (chosen.Width != bitmap.PixelWidth || chosen.Height != bitmap.PixelHeight))
                Region = null;
            DrawRegion();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex)
        {
            StatusText.Text = $"프레임을 읽지 못했습니다 · {ex.Message}";
        }
        finally
        {
            LoadButton.IsEnabled = true;
            try { scratch.Delete(recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private void StartRegion(object sender, MouseButtonEventArgs e)
    {
        if (Preview.Source is null || !LoadButton.IsEnabled) return;
        start = Clamp(e.GetPosition(FrameCanvas));
        FrameCanvas.CaptureMouse();
        UpdateRegion(start.Value);
    }

    private void DragRegion(object sender, MouseEventArgs e)
    {
        if (start is not null) UpdateRegion(Clamp(e.GetPosition(FrameCanvas)));
    }

    private void EndRegion(object sender, MouseButtonEventArgs e)
    {
        if (start is null) return;
        UpdateRegion(Clamp(e.GetPosition(FrameCanvas)));
        start = null;
        FrameCanvas.ReleaseMouseCapture();
    }

    private Point Clamp(Point p) => new(Math.Clamp(p.X, 0, FrameCanvas.Width), Math.Clamp(p.Y, 0, FrameCanvas.Height));

    private void UpdateRegion(Point point)
    {
        var origin = start!.Value;
        var x = (int)Math.Floor(Math.Min(origin.X, point.X));
        var y = (int)Math.Floor(Math.Min(origin.Y, point.Y));
        var width = (int)Math.Ceiling(Math.Max(origin.X, point.X)) - x;
        var height = (int)Math.Ceiling(Math.Max(origin.Y, point.Y)) - y;
        Region = width >= 8 && height >= 8
            ? new((int)FrameCanvas.Width, (int)FrameCanvas.Height, x, y, width, height) : null;
        DrawRegion();
    }

    private void DrawRegion()
    {
        SaveButton.IsEnabled = Region is not null;
        if (Region is not { } area)
        {
            Overlay.Visibility = Visibility.Collapsed;
            StatusText.Text = "자막 영역을 선택하세요.";
            return;
        }
        Canvas.SetLeft(Overlay, area.X);
        Canvas.SetTop(Overlay, area.Y);
        Overlay.Width = area.CropWidth;
        Overlay.Height = area.CropHeight;
        Overlay.Visibility = Visibility.Visible;
        StatusText.Text = $"선택 영역 {area.CropWidth} × {area.CropHeight}";
    }

    private void ApplyRegion(object sender, RoutedEventArgs e)
    {
        if (Region is not null) DialogResult = true;
    }

    private void ClearRegion(object sender, RoutedEventArgs e)
    {
        Region = null;
        DialogResult = true;
    }
}
