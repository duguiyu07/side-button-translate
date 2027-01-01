using System.Text.Json.Serialization;

namespace SideButtonTranslate.Models;

public enum MouseSideButton
{
    Back = 1,    // XBUTTON1
    Forward = 2  // XBUTTON2
}

public enum AppThemeMode
{
    Dark,
    Light,
    System
}

public enum DragOcrSensitivity
{
    High,
    Medium,
    Low,
    VeryLow
}

public static class DragOcrSensitivityExtensions
{
    public static int ToDragThresholdPx(this DragOcrSensitivity sensitivity) => sensitivity switch
    {
        DragOcrSensitivity.High => 20,
        DragOcrSensitivity.Medium => 36,
        DragOcrSensitivity.Low => 60,
        DragOcrSensitivity.VeryLow => 96,
        _ => 36
    };
}

public record LlmProviderPreset(
    string Id,
    string DisplayName,
    string BaseUrl,
    string DefaultModel)
{
    public static IReadOnlyList<LlmProviderPreset> All { get; } =
    [
        new("deepseek", "DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat"),
        new("openai", "OpenAI", "https://api.openai.com/v1", "gpt-4o-mini"),
        new("zhipu", "智谱 GLM", "https://open.bigmodel.cn/api/paas/v4", "glm-4-flash"),
        new("dashscope", "通义千问 DashScope", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-turbo"),
        new("siliconflow", "硅基流动 SiliconFlow", "https://api.siliconflow.cn/api/v1", "Qwen/Qwen2.5-7B-Instruct"),
        new("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", "openai/gpt-4o-mini"),
        new("custom", "自定义 OpenAI 兼容 API", "", "")
    ];

    public static LlmProviderPreset? FindById(string? id) =>
        All.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}

public sealed class AppSettings
{
    public bool LaunchAtStartup { get; set; } = false;
    public MouseSideButton TriggerButton { get; set; } = MouseSideButton.Back;
    public bool SmartIntercept { get; set; } = true;

    public LanguageCode MyLanguage { get; set; } = LanguageCode.ZhHans;
    public LanguageCode SecondLanguage { get; set; } = LanguageCode.En;

    public string ProviderId { get; set; } = "deepseek";
    public string ApiBaseUrl { get; set; } = "https://api.deepseek.com/v1";
    public string ModelName { get; set; } = "deepseek-chat";
    public string EncryptedApiKey { get; set; } = string.Empty;

    [JsonIgnore]
    public string ApiKey { get; set; } = string.Empty;

    public double FontSize { get; set; } = 12.0;
    public AppThemeMode ThemeMode { get; set; } = AppThemeMode.System;
    public bool UseOfflineDictionary { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;

    public bool EnableAppExclusions { get; set; } = true;
    public bool ProtectTerminals { get; set; } = true;
    public bool AutoPauseInFullscreen { get; set; } = true;
    public List<string> ExcludedProcesses { get; set; } = [];

    public bool EnableHotkey { get; set; } = false;
    public uint HotkeyModifiers { get; set; } = HotkeyBinding.DefaultModifiers;
    public uint HotkeyKey { get; set; } = HotkeyBinding.DefaultKey;

    public bool EnableDragOcr { get; set; } = false;
    public DragOcrSensitivity DragOcrSensitivity { get; set; } = DragOcrSensitivity.Medium;
    public string OcrLanguageTag { get; set; } = "auto";
    public bool EnableOcrAiCorrection { get; set; } = true;

    public AppSettings Clone() => new()
    {
        LaunchAtStartup = LaunchAtStartup,
        TriggerButton = TriggerButton,
        SmartIntercept = true,
        MyLanguage = MyLanguage,
        SecondLanguage = SecondLanguage,
        ProviderId = ProviderId,
        ApiBaseUrl = ApiBaseUrl,
        ModelName = ModelName,
        EncryptedApiKey = EncryptedApiKey,
        ApiKey = ApiKey,
        FontSize = Math.Clamp(FontSize, 11.0, 18.0),
        ThemeMode = ThemeMode,
        UseOfflineDictionary = true,
        AutoCheckUpdates = AutoCheckUpdates,
        EnableAppExclusions = EnableAppExclusions,
        ProtectTerminals = ProtectTerminals,
        AutoPauseInFullscreen = AutoPauseInFullscreen,
        ExcludedProcesses = ExcludedProcesses is null ? [] : [.. ExcludedProcesses],
        EnableHotkey = EnableHotkey,
        HotkeyModifiers = HotkeyModifiers,
        HotkeyKey = HotkeyKey,
        EnableDragOcr = EnableDragOcr,
        DragOcrSensitivity = Enum.IsDefined(DragOcrSensitivity) ? DragOcrSensitivity : DragOcrSensitivity.Medium,
        OcrLanguageTag = string.IsNullOrWhiteSpace(OcrLanguageTag) ? "auto" : OcrLanguageTag,
        EnableOcrAiCorrection = EnableOcrAiCorrection
    };
}
