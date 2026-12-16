namespace EasyWhisperJav.Models;

public record RunPreset
{
    public string SourceLanguage { get; set; } = "japanese";
    public string TargetLanguage { get; set; } = "korean";
    public string AsrMode { get; set; } = "qwen";
    public string Generator { get; set; } = "anime-whisper";
    public string Sensitivity { get; set; } = "aggressive";
    public int BatchSize { get; set; } = 18;
    public int ContextTokens { get; set; } = 12288;
    public int MaxTokens { get; set; } = 2600;
    public double Temperature { get; set; } = 0.3;
    public bool DisableThinking { get; set; } = true;
}

public sealed record AppSettings : RunPreset
{
    public string WhisperPath { get; set; } = "";
    public string OcrPythonPath { get; set; } = "";
    public string OllamaEndpoint { get; set; } = "http://localhost:11434";
    public string Model { get; set; } = "";
    public string InstructionsPath { get; set; } = "";
    public bool Recursive { get; set; }
    public string OutputFolder { get; set; } = "";
    public bool PreserveFolders { get; set; }
    public bool SkipExisting { get; set; } = true;
    public bool KeepSource { get; set; } = true;
    public bool GenerateLrc { get; set; }
    public bool ValidateQuality { get; set; } = true;
}
