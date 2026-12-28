using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;

namespace SideButtonTranslate.Services;

internal sealed class SettingsService
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppRegistryValueName = "SideButtonTranslate";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string DataDirectory { get; }
    public string SettingsFilePath { get; }
    public AppSettings Current { get; private set; }

    public event Action<AppSettings>? SettingsChanged;

    public SettingsService(string? dataDirectory = null)
    {
        DataDirectory = dataDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SideButtonTranslate");
        Directory.CreateDirectory(DataDirectory);
        SettingsFilePath = Path.Combine(DataDirectory, "settings.json");
        Current = Load();
    }

    public AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                string json = File.ReadAllText(SettingsFilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
                if (loaded is not null)
                {
                    loaded.ApiKey = Win32Methods.UnprotectString(loaded.EncryptedApiKey);
                    loaded.FontSize = Math.Clamp(loaded.FontSize, 11.0, 18.0);
                    if (loaded.MyLanguage == loaded.SecondLanguage ||
                        loaded.MyLanguage == LanguageCode.Other ||
                        loaded.SecondLanguage == LanguageCode.Other)
                    {
                        loaded.MyLanguage = LanguageCode.ZhHans;
                        loaded.SecondLanguage = LanguageCode.En;
                    }
                    NormalizeExtendedFields(loaded);
                    return loaded;
                }
            }
        }
        catch
        {
            // Fall back to defaults on corrupted file.
        }

        return new AppSettings();
    }

    public void Save(AppSettings updated)
    {
        var copy = updated.Clone();
        copy.FontSize = Math.Clamp(copy.FontSize, 11.0, 18.0);
        NormalizeExtendedFields(copy);
        copy.EncryptedApiKey = Win32Methods.ProtectString(copy.ApiKey);

        Directory.CreateDirectory(DataDirectory);
        string json = JsonSerializer.Serialize(copy, JsonOptions);
        File.WriteAllText(SettingsFilePath, json);

        ApplyAutoStart(copy.LaunchAtStartup);
        Current = copy;
        SettingsChanged?.Invoke(copy);
    }

    private static void NormalizeExtendedFields(AppSettings settings)
    {
        settings.SmartIntercept = true;
        settings.UseOfflineDictionary = true;
        settings.ExcludedProcesses = NormalizeProcessList(settings.ExcludedProcesses);

        if (!HotkeyBinding.IsValid(settings.HotkeyModifiers, settings.HotkeyKey))
        {
            settings.HotkeyModifiers = HotkeyBinding.DefaultModifiers;
            settings.HotkeyKey = HotkeyBinding.DefaultKey;
        }

        if (string.IsNullOrWhiteSpace(settings.OcrLanguageTag))
            settings.OcrLanguageTag = "auto";

        if (!Enum.IsDefined(settings.DragOcrSensitivity))
            settings.DragOcrSensitivity = DragOcrSensitivity.Medium;
    }

    private static List<string> NormalizeProcessList(IEnumerable<string>? rawList)
    {
        if (rawList is null)
            return [];

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (string raw in rawList)
        {
            string norm = ForegroundAppGuard.NormalizeProcessName(raw);
            if (string.IsNullOrEmpty(norm) || string.Equals(norm, "sidebuttontranslate", StringComparison.OrdinalIgnoreCase))
                continue;
            if (seen.Add(norm))
                result.Add(norm);
        }

        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    public static void ApplyAutoStart(bool enable)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunRegistryPath, writable: true)
                         ?? Registry.CurrentUser.CreateSubKey(RunRegistryPath, writable: true);
            if (key is null)
                return;

            if (enable)
            {
                string? exePath = Environment.ProcessPath;
                if (!string.IsNullOrWhiteSpace(exePath))
                    key.SetValue(AppRegistryValueName, $"\"{exePath}\"");
            }
            else
            {
                if (key.GetValue(AppRegistryValueName) is not null)
                    key.DeleteValue(AppRegistryValueName, throwOnMissingValue: false);
            }
        }
        catch
        {
            // Ignore registry errors in restricted environments.
        }
    }

    public static bool IsSystemLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            object? val = key?.GetValue("AppsUseLightTheme");
            return val is int i && i == 1;
        }
        catch
        {
            return false;
        }
    }
}
