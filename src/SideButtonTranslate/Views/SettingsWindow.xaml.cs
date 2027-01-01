using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;
using SideButtonTranslate.Services;

namespace SideButtonTranslate.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly DictionaryService _dictionaryService;
    private readonly LlmTranslationService _llmService;
    private readonly WindowsOcrService _ocrService;
    private readonly UpdateService _updateService;
    private readonly Action<bool> _setHotkeyRecording;
    private readonly Action _requestShutdown;

    private bool _isLoading;
    private bool _isSyncingApiKey;
    private bool _showPlainApiKey;
    private bool _isCurrentDark = true;
    private bool _isDownloadingUpdate;
    private bool _isImportingDict;
    private bool _isDownloadingDict;
    private bool _isRecordingHotkey;
    private uint _draftHotkeyModifiers = HotkeyBinding.DefaultModifiers;
    private uint _draftHotkeyKey = HotkeyBinding.DefaultKey;
    private List<string> _draftExcludedProcesses = [];
    private string? _downloadingPresetId;
    private string _dictDownloadProgressText = string.Empty;
    private double _dictDownloadPercent;
    private bool _dictDownloadIndeterminate;
    private int _activePageIndex;
    private LanguageCode _prevMyLang;
    private LanguageCode _prevSecondLang;
    private CancellationTokenSource? _testCts;
    private CancellationTokenSource? _updateCts;
    private CancellationTokenSource? _dictDownloadCts;
    private UpdateCheckResult? _latestUpdateResult;

    public bool AllowCloseToExit { get; set; }

    private sealed record LanguageOption(LanguageCode Code, string Name);
    private sealed record DragSensitivityComboItem(DragOcrSensitivity Value, string DisplayName);
    private sealed record OcrLangComboItem(string Tag, string DisplayName);
    private sealed record ExcludedProcessListItem(string Name, bool ShowTopDivider);
    private sealed record ProviderOption(string Id, string DisplayName, string BaseUrl, string DefaultModel);
    private sealed record LocalDictionaryListItem(
        string Name,
        string SizeText,
        string FilePath,
        bool ShowTopDivider);
    private sealed record PresetDictionaryListItem(
        string Id,
        string PairBadge,
        string DisplayName,
        string SubText,
        bool ShowTopDivider,
        bool ShowRecommendedBadge,
        bool ShowInstalledBadge,
        bool ShowDownloadButton,
        bool IsDownloading,
        bool CanDownload,
        double ProgressPercent,
        bool IsIndeterminate);

    private const int PageIndexGeneral = 0;
    private const int PageIndexLlm = 1;
    private const int PageIndexDictionary = 2;
    private const int PageIndexExtensions = 3;
    private const int PageIndexExclusions = 4;
    private const int PageIndexAppearance = 5;
    private const int PageIndexUpdates = 6;

    private static readonly string[] PageTitleKeys =
    [
        "Str_SectionGeneral",
        "Str_SectionLlm",
        "Str_SectionDictionary",
        "Str_SectionExtensions",
        "Str_SectionExclusions",
        "Str_SectionAppearance",
        "Str_SectionUpdates"
    ];

    internal SettingsWindow(
        SettingsService settingsService,
        DictionaryService dictionaryService,
        LlmTranslationService llmService,
        WindowsOcrService ocrService,
        UpdateService updateService,
        Action<bool> setHotkeyRecording,
        Action requestShutdown,
        bool isCurrentDark)
    {
        _settingsService = settingsService;
        _dictionaryService = dictionaryService;
        _llmService = llmService;
        _ocrService = ocrService;
        _updateService = updateService;
        _setHotkeyRecording = setHotkeyRecording;
        _requestShutdown = requestShutdown;
        _isCurrentDark = isCurrentDark;

        InitializeComponent();
        InitializeOptionLists();
        LoadFromSettings(_settingsService.Current);
        SelectPage(0);

        SourceInitialized += (_, _) => ApplyTitleBarTheme(_isCurrentDark);
        Closing += SettingsWindow_Closing;
    }

    public void ApplyTitleBarTheme(bool isDark)
    {
        _isCurrentDark = isDark;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            Win32Methods.SetWindowImmersiveDarkMode(hwnd, isDark);
        }
    }

    private void SelectPage(int index)
    {
        StopHotkeyRecording();
        index = Math.Clamp(index, PageIndexGeneral, PageIndexUpdates);
        _activePageIndex = index;

        PageGeneral.Visibility = index == PageIndexGeneral ? Visibility.Visible : Visibility.Collapsed;
        PageLlm.Visibility = index == PageIndexLlm ? Visibility.Visible : Visibility.Collapsed;
        PageDictionary.Visibility = index == PageIndexDictionary ? Visibility.Visible : Visibility.Collapsed;
        PageExtensions.Visibility = index == PageIndexExtensions ? Visibility.Visible : Visibility.Collapsed;
        PageExclusions.Visibility = index == PageIndexExclusions ? Visibility.Visible : Visibility.Collapsed;
        PageAppearance.Visibility = index == PageIndexAppearance ? Visibility.Visible : Visibility.Collapsed;
        PageUpdates.Visibility = index == PageIndexUpdates ? Visibility.Visible : Visibility.Collapsed;

        RadioButton? targetNav = index switch
        {
            PageIndexGeneral => NavGeneralRadio,
            PageIndexLlm => NavLlmRadio,
            PageIndexDictionary => NavDictionaryRadio,
            PageIndexExtensions => NavExtensionsRadio,
            PageIndexExclusions => NavExclusionsRadio,
            PageIndexAppearance => NavAppearanceRadio,
            PageIndexUpdates => NavUpdatesRadio,
            _ => NavGeneralRadio
        };
        if (targetNav is not null && targetNav.IsChecked != true)
            targetNav.IsChecked = true;

        PageTitleText.Text = LocalizationService.Get(PageTitleKeys[index]);
        SettingsScrollViewerControl.ScrollToTop();
    }

    private void NavRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (PageGeneral is null)
            return;

        int index = sender switch
        {
            _ when ReferenceEquals(sender, NavGeneralRadio) => PageIndexGeneral,
            _ when ReferenceEquals(sender, NavLlmRadio) => PageIndexLlm,
            _ when ReferenceEquals(sender, NavDictionaryRadio) => PageIndexDictionary,
            _ when ReferenceEquals(sender, NavExtensionsRadio) => PageIndexExtensions,
            _ when ReferenceEquals(sender, NavExclusionsRadio) => PageIndexExclusions,
            _ when ReferenceEquals(sender, NavAppearanceRadio) => PageIndexAppearance,
            _ when ReferenceEquals(sender, NavUpdatesRadio) => PageIndexUpdates,
            _ => PageIndexGeneral
        };
        SelectPage(index);
    }

    private void InitializeOptionLists()
    {
        var langs = LanguageCodeExtensions.SupportedTargetLanguages
            .Select(c => new LanguageOption(c, c.ToDisplayName()))
            .ToList();

        MyLanguageCombo.ItemsSource = langs;
        SecondLanguageCombo.ItemsSource = langs;

        RebuildLocalizedOptionLists();
    }

    private void RebuildLocalizedOptionLists()
    {
        string? selectedProviderId = ProviderCombo.SelectedValue as string;
        DragOcrSensitivity selectedSensitivity = DragOcrSensitivityCombo.SelectedValue is DragOcrSensitivity s
            ? s
            : _settingsService.Current.DragOcrSensitivity;
        string? selectedOcrTag = OcrLanguageCombo.SelectedValue as string;

        bool wasLoading = _isLoading;
        _isLoading = true;
        try
        {
            ProviderCombo.ItemsSource = LlmProviderPreset.All
                .Select(p => new ProviderOption(
                    p.Id,
                    p.Id == "custom" ? LocalizationService.Get("Str_CustomProviderName") : p.DisplayName,
                    p.BaseUrl,
                    p.DefaultModel))
                .ToList();

            if (!string.IsNullOrEmpty(selectedProviderId))
                ProviderCombo.SelectedValue = selectedProviderId;

            var sensitivityItems = new List<DragSensitivityComboItem>
            {
                new(DragOcrSensitivity.High, LocalizationService.Get("Str_SensitivityHigh")),
                new(DragOcrSensitivity.Medium, LocalizationService.Get("Str_SensitivityMedium")),
                new(DragOcrSensitivity.Low, LocalizationService.Get("Str_SensitivityLow")),
                new(DragOcrSensitivity.VeryLow, LocalizationService.Get("Str_SensitivityVeryLow"))
            };
            DragOcrSensitivityCombo.ItemsSource = sensitivityItems;
            DragOcrSensitivityCombo.SelectedValue = Enum.IsDefined(selectedSensitivity)
                ? selectedSensitivity
                : DragOcrSensitivity.Medium;

            var ocrItems = new List<OcrLangComboItem>
            {
                new("auto", LocalizationService.Get("Str_OcrLangAuto"))
            };
            foreach (var lang in _ocrService.GetAvailableLanguages())
            {
                ocrItems.Add(new OcrLangComboItem(lang.LanguageTag, lang.DisplayName));
            }
            OcrLanguageCombo.ItemsSource = ocrItems;
            if (!string.IsNullOrEmpty(selectedOcrTag) &&
                ocrItems.Any(i => string.Equals(i.Tag, selectedOcrTag, StringComparison.OrdinalIgnoreCase)))
            {
                OcrLanguageCombo.SelectedValue = ocrItems
                    .First(i => string.Equals(i.Tag, selectedOcrTag, StringComparison.OrdinalIgnoreCase)).Tag;
            }
            else
            {
                OcrLanguageCombo.SelectedValue = "auto";
            }
        }
        finally
        {
            _isLoading = wasLoading;
        }
    }

    public void RefreshLocalizedDynamicText()
    {
        RebuildLocalizedOptionLists();
        PageTitleText.Text = LocalizationService.Get(PageTitleKeys[_activePageIndex]);
        UpdateRoutePreview();
        UpdateHotkeyRecorderUi();
        RefreshDictionaryList(reloadFromDisk: false);
        RefreshVersionAndUpdateLocalization();
    }

    private void RefreshVersionAndUpdateLocalization()
    {
        CurrentVersionText.Text = LocalizationService.Format(
            "Str_CurrentVersionFmt",
            UpdateService.CurrentVersionString);

        if (_latestUpdateResult is not null && !_isDownloadingUpdate)
        {
            ApplyUpdateCheckResult(_latestUpdateResult);
        }
    }

    public void ReloadCurrentSettings()
    {
        LoadFromSettings(_settingsService.Current);
    }

    private void LoadFromSettings(AppSettings s)
    {
        _isLoading = true;
        try
        {
            LaunchAtStartupCheck.IsChecked = s.LaunchAtStartup;
            BackSideRadio.IsChecked = s.TriggerButton == MouseSideButton.Back;
            ForwardSideRadio.IsChecked = s.TriggerButton == MouseSideButton.Forward;

            DragOcrCheck.IsChecked = s.EnableDragOcr;
            DragOcrSensitivityCombo.SelectedValue = Enum.IsDefined(s.DragOcrSensitivity)
                ? s.DragOcrSensitivity
                : DragOcrSensitivity.Medium;
            OcrLanguageCombo.SelectedValue = string.IsNullOrWhiteSpace(s.OcrLanguageTag) ? "auto" : s.OcrLanguageTag;
            if (OcrLanguageCombo.SelectedValue is null)
                OcrLanguageCombo.SelectedValue = "auto";
            OcrAiCorrectionCheck.IsChecked = s.EnableOcrAiCorrection;
            UpdateOcrSubOptionsVisibility();

            EnableHotkeyCheck.IsChecked = s.EnableHotkey;
            _draftHotkeyModifiers = HotkeyBinding.IsValid(s.HotkeyModifiers, s.HotkeyKey)
                ? s.HotkeyModifiers
                : HotkeyBinding.DefaultModifiers;
            _draftHotkeyKey = HotkeyBinding.IsValid(s.HotkeyModifiers, s.HotkeyKey)
                ? s.HotkeyKey
                : HotkeyBinding.DefaultKey;
            StopHotkeyRecording();
            UpdateHotkeyRecorderUi();
            HotkeyRecorderButton.IsEnabled = s.EnableHotkey;

            EnableAppExclusionsCheck.IsChecked = s.EnableAppExclusions;
            ProtectTerminalsCheck.IsChecked = s.ProtectTerminals;
            AutoPauseFullscreenCheck.IsChecked = s.AutoPauseInFullscreen;
            _draftExcludedProcesses = s.ExcludedProcesses is null ? [] : [.. s.ExcludedProcesses];
            UpdateExclusionsEnabledState();
            RefreshExcludedProcessesList();
            RefreshRunningAppsCombo();
            UpdateManualProcessPlaceholder();

            MyLanguageCombo.SelectedValue = s.MyLanguage;
            SecondLanguageCombo.SelectedValue = s.SecondLanguage;
            _prevMyLang = s.MyLanguage;
            _prevSecondLang = s.SecondLanguage;
            UpdateRoutePreview();

            ProviderCombo.SelectedValue = LlmProviderPreset.FindById(s.ProviderId)?.Id ?? "custom";
            BaseUrlTextBox.Text = s.ApiBaseUrl;
            ModelNameTextBox.Text = s.ModelName;

            _isSyncingApiKey = true;
            ApiKeyPasswordBox.Password = s.ApiKey;
            ApiKeyPlainTextBox.Text = s.ApiKey;
            _isSyncingApiKey = false;

            FontSizeSlider.Value = Math.Clamp(s.FontSize, 11, 18);
            UpdateFontPreview();

            ThemeSystemRadio.IsChecked = s.ThemeMode == AppThemeMode.System;
            ThemeLightRadio.IsChecked = s.ThemeMode == AppThemeMode.Light;
            ThemeDarkRadio.IsChecked = s.ThemeMode == AppThemeMode.Dark;

            RefreshDictionaryList(reloadFromDisk: true);

            AutoCheckUpdatesCheck.IsChecked = s.AutoCheckUpdates;
            RefreshVersionAndUpdateLocalization();

            TestResultText.Text = string.Empty;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void RefreshDictionaryList(bool reloadFromDisk = true)
    {
        if (reloadFromDisk)
            _dictionaryService.ReloadOfflineIndices();

        var dicts = _dictionaryService.GetLocalDictionaries();
        var items = dicts.Select((d, idx) => new LocalDictionaryListItem(
            d.Name,
            FormatFileSize(d.FileSizeBytes),
            d.FilePath,
            ShowTopDivider: idx > 0)).ToList();

        DictionaryListControl.ItemsSource = items;
        DictEmptyStatePanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        RefreshPresetDictionaryList();
    }

    private void RefreshPresetDictionaryList()
    {
        if (PresetDictionaryListControl is null)
            return;

        LanguageCode myLang = MyLanguageCombo.SelectedValue is LanguageCode m ? m : _settingsService.Current.MyLanguage;
        LanguageCode secondLang = SecondLanguageCombo.SelectedValue is LanguageCode s ? s : _settingsService.Current.SecondLanguage;

        var ordered = PresetDictionaryCatalog.GetOrderedPresets(myLang, secondLang);
        var items = ordered.Select((entry, idx) =>
        {
            var preset = entry.Preset;
            bool installed = _dictionaryService.IsPresetInstalled(preset.Id);
            bool isDownloadingThis = _isDownloadingDict &&
                string.Equals(_downloadingPresetId, preset.Id, StringComparison.OrdinalIgnoreCase);

            string subText = isDownloadingThis && !string.IsNullOrWhiteSpace(_dictDownloadProgressText)
                ? _dictDownloadProgressText
                : preset.ApproxSizeText;

            return new PresetDictionaryListItem(
                Id: preset.Id,
                PairBadge: preset.PairBadge,
                DisplayName: PresetDictionaryCatalog.GetLocalizedDisplayName(preset),
                SubText: subText,
                ShowTopDivider: idx > 0,
                ShowRecommendedBadge: entry.IsRecommended && !installed && !isDownloadingThis,
                ShowInstalledBadge: installed && !isDownloadingThis,
                ShowDownloadButton: !installed && !isDownloadingThis,
                IsDownloading: isDownloadingThis,
                CanDownload: !_isDownloadingDict && !_isImportingDict,
                ProgressPercent: _dictDownloadPercent,
                IsIndeterminate: _dictDownloadIndeterminate);
        }).ToList();

        PresetDictionaryListControl.ItemsSource = items;
    }

    private async void DownloadPresetDictionaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string presetId)
            return;

        var preset = PresetDictionaryCatalog.FindById(presetId);
        if (preset is null)
            return;

        await DownloadPresetDictionaryAsync(preset);
    }

    private void CancelPresetDownloadButton_Click(object sender, RoutedEventArgs e)
    {
        _dictDownloadCts?.Cancel();
    }

    private async Task DownloadPresetDictionaryAsync(PresetDictionaryInfo preset)
    {
        if (_isDownloadingDict)
            return;

        _dictDownloadCts?.Cancel();
        _dictDownloadCts?.Dispose();
        _dictDownloadCts = new CancellationTokenSource();
        CancellationToken ct = _dictDownloadCts.Token;

        _isDownloadingDict = true;
        _downloadingPresetId = preset.Id;
        _dictDownloadPercent = 0;
        _dictDownloadIndeterminate = false;
        _dictDownloadProgressText = LocalizationService.Format("Str_DictDownloadingPctFmt", 0);
        DictActionStatusText.Visibility = Visibility.Collapsed;
        RefreshPresetDictionaryList();

        var progress = new Progress<DictionaryDownloadProgress>(p =>
        {
            if (!_isDownloadingDict || !string.Equals(_downloadingPresetId, p.PresetId, StringComparison.OrdinalIgnoreCase))
                return;

            if (p.IsIndexing)
            {
                _dictDownloadIndeterminate = true;
                _dictDownloadPercent = 100;
                _dictDownloadProgressText = LocalizationService.Get("Str_DictIndexing");
            }
            else if (p.Percentage.HasValue)
            {
                _dictDownloadIndeterminate = false;
                _dictDownloadPercent = p.Percentage.Value;
                int pct = (int)Math.Round(p.Percentage.Value);
                _dictDownloadProgressText = LocalizationService.Format("Str_DictDownloadingPctFmt", pct);
            }
            else
            {
                _dictDownloadIndeterminate = true;
                _dictDownloadProgressText = LocalizationService.Format("Str_DictDownloadingBytesFmt", p.BytesReceived / (1024.0 * 1024.0));
            }

            RefreshPresetDictionaryList();
        });

        try
        {
            LocalDictionaryInfo info = await _dictionaryService.DownloadPresetDictionaryAsync(preset, progress, ct);
            _isDownloadingDict = false;
            _downloadingPresetId = null;
            _dictDownloadProgressText = string.Empty;
            RefreshDictionaryList(reloadFromDisk: false);
            ShowDictStatus(
                LocalizationService.Format("Str_DictDownloadSuccessFmt", info.Name, info.EntryCount),
                "SuccessBrush");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            _isDownloadingDict = false;
            _downloadingPresetId = null;
            _dictDownloadProgressText = string.Empty;
            RefreshPresetDictionaryList();
            ShowDictStatus(LocalizationService.Get("Str_DictDownloadCancelled"), "SecondaryTextBrush");
        }
        catch (Exception ex)
        {
            _isDownloadingDict = false;
            _downloadingPresetId = null;
            _dictDownloadProgressText = string.Empty;
            RefreshPresetDictionaryList();
            ShowDictStatus(LocalizationService.Format("Str_DictDownloadFailedFmt", ex.Message), "ErrorBrush");
        }
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F1} MB";
    }

    private void ShowDictStatus(string message, string brushKey)
    {
        DictActionStatusText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        DictActionStatusText.Text = message;
        DictActionStatusText.Visibility = Visibility.Visible;
    }

    private async void AddDictionaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isImportingDict)
            return;

        var dialog = new OpenFileDialog
        {
            Title = LocalizationService.Get("Str_DictFileDialogTitle"),
            Filter = LocalizationService.Get("Str_DictFileDialogFilter"),
            Multiselect = true,
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) == true && dialog.FileNames.Length > 0)
        {
            await ImportDictionaryFilesAsync(dialog.FileNames);
        }
    }

    private void DictCard_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private async void DictCard_Drop(object sender, DragEventArgs e)
    {
        if (_isImportingDict || !e.Data.GetDataPresent(DataFormats.FileDrop))
            return;

        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            await ImportDictionaryFilesAsync(files);
        }
    }

    private async Task ImportDictionaryFilesAsync(string[] filePaths)
    {
        _isImportingDict = true;
        AddDictionaryButton.IsEnabled = false;
        ShowDictStatus(LocalizationService.Get("Str_DictImporting"), "SecondaryTextBrush");

        LocalDictionaryInfo? lastAdded = null;
        string? lastError = null;
        int successCount = 0;

        try
        {
            foreach (string path in filePaths)
            {
                if (!File.Exists(path))
                    continue;

                try
                {
                    lastAdded = await _dictionaryService.ImportDictionaryAsync(path);
                    successCount++;
                }
                catch (InvalidDataException)
                {
                    lastError = LocalizationService.Get("Str_DictImportEmpty");
                }
                catch (Exception ex)
                {
                    lastError = ex.Message;
                }
            }

            RefreshDictionaryList(reloadFromDisk: false);

            if (lastError is not null && successCount == 0)
            {
                ShowDictStatus(LocalizationService.Format("Str_DictImportFailedFmt", lastError), "ErrorBrush");
            }
            else if (lastAdded is not null)
            {
                string msg = LocalizationService.Format("Str_DictImportSuccessFmt", lastAdded.Name, lastAdded.EntryCount);
                if (lastError is not null)
                    msg += $" · {LocalizationService.Format("Str_DictImportFailedFmt", lastError)}";
                ShowDictStatus(msg, lastError is null ? "SuccessBrush" : "SecondaryTextBrush");
            }
            else
            {
                DictActionStatusText.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            _isImportingDict = false;
            AddDictionaryButton.IsEnabled = true;
        }
    }

    private void DeleteDictionaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string filePath)
            return;

        var target = _dictionaryService.GetLocalDictionaries()
            .FirstOrDefault(d => string.Equals(d.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
        if (target is null)
            return;

        var confirm = MessageBox.Show(
            this,
            LocalizationService.Format("Str_DictDeleteConfirmFmt", target.Name),
            LocalizationService.Get("Str_SectionDictionary"),
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
            return;

        try
        {
            _dictionaryService.RemoveDictionary(target.FilePath);
            RefreshDictionaryList(reloadFromDisk: false);
            DictActionStatusText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            RefreshDictionaryList(reloadFromDisk: true);
            ShowDictStatus(LocalizationService.Format("Str_DictDeleteFailedFmt", ex.Message), "ErrorBrush");
        }
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
            return;

        if (MyLanguageCombo.SelectedValue is not LanguageCode my ||
            SecondLanguageCombo.SelectedValue is not LanguageCode second)
        {
            return;
        }

        if (my == second)
        {
            _isLoading = true;
            if (sender == MyLanguageCombo)
            {
                SecondLanguageCombo.SelectedValue = _prevMyLang;
                second = _prevMyLang;
            }
            else
            {
                MyLanguageCombo.SelectedValue = _prevSecondLang;
                my = _prevSecondLang;
            }
            _isLoading = false;
        }

        _prevMyLang = my;
        _prevSecondLang = second;
        UpdateRoutePreview();
        RefreshPresetDictionaryList();
    }

    private void UpdateRoutePreview()
    {
        if (MyLanguageCombo.SelectedValue is LanguageCode my &&
            SecondLanguageCombo.SelectedValue is LanguageCode second)
        {
            RoutePreviewText.Text = LocalizationService.Format(
                "Str_RoutePreviewFmt",
                my.ToDisplayName(),
                second.ToDisplayName());
        }
    }

    private void ProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isLoading)
            return;

        if (ProviderCombo.SelectedItem is ProviderOption preset && preset.Id != "custom")
        {
            _isLoading = true;
            BaseUrlTextBox.Text = preset.BaseUrl;
            ModelNameTextBox.Text = preset.DefaultModel;
            _isLoading = false;
        }
    }

    private void CustomApiField_Changed(object sender, TextChangedEventArgs e)
    {
        if (_isLoading)
            return;

        if (ProviderCombo.SelectedItem is ProviderOption preset && preset.Id != "custom")
        {
            bool matchesPreset =
                string.Equals(BaseUrlTextBox.Text.Trim(), preset.BaseUrl, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(ModelNameTextBox.Text.Trim(), preset.DefaultModel, StringComparison.Ordinal);

            if (!matchesPreset)
            {
                _isLoading = true;
                ProviderCombo.SelectedValue = "custom";
                _isLoading = false;
            }
        }
    }

    private void ApiKeyPasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_isSyncingApiKey)
            return;
        _isSyncingApiKey = true;
        ApiKeyPlainTextBox.Text = ApiKeyPasswordBox.Password;
        _isSyncingApiKey = false;
    }

    private void ApiKeyPlainTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingApiKey)
            return;
        _isSyncingApiKey = true;
        ApiKeyPasswordBox.Password = ApiKeyPlainTextBox.Text;
        _isSyncingApiKey = false;
    }

    private void ToggleApiKeyButton_Click(object sender, RoutedEventArgs e)
    {
        _showPlainApiKey = !_showPlainApiKey;
        ApiKeyPlainTextBox.Visibility = _showPlainApiKey ? Visibility.Visible : Visibility.Collapsed;
        ApiKeyPasswordBox.Visibility = _showPlainApiKey ? Visibility.Collapsed : Visibility.Visible;
        ApiKeyEyePath.Data = (Geometry)FindResource(_showPlainApiKey ? "EyeOffIcon" : "EyeIcon");
    }

    private void FontSizeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (FontSizeValueText is null)
            return;
        UpdateFontPreview();
    }

    private void UpdateFontPreview()
    {
        double size = Math.Round(FontSizeSlider.Value);
        FontSizeValueText.Text = $"{size:0} px";
        FontPreviewText.FontSize = size;
    }

    private AppSettings CollectSettingsFromUi()
    {
        string apiKey = _showPlainApiKey ? ApiKeyPlainTextBox.Text : ApiKeyPasswordBox.Password;
        AppThemeMode themeMode = ThemeLightRadio.IsChecked == true
            ? AppThemeMode.Light
            : (ThemeDarkRadio.IsChecked == true ? AppThemeMode.Dark : AppThemeMode.System);

        return new AppSettings
        {
            LaunchAtStartup = LaunchAtStartupCheck.IsChecked == true,
            TriggerButton = ForwardSideRadio.IsChecked == true ? MouseSideButton.Forward : MouseSideButton.Back,
            SmartIntercept = true,
            MyLanguage = MyLanguageCombo.SelectedValue is LanguageCode my ? my : LanguageCode.ZhHans,
            SecondLanguage = SecondLanguageCombo.SelectedValue is LanguageCode sec ? sec : LanguageCode.En,
            ProviderId = ProviderCombo.SelectedValue as string ?? "custom",
            ApiBaseUrl = BaseUrlTextBox.Text.Trim(),
            ModelName = ModelNameTextBox.Text.Trim(),
            ApiKey = apiKey.Trim(),
            FontSize = Math.Round(FontSizeSlider.Value),
            ThemeMode = themeMode,
            UseOfflineDictionary = true,
            AutoCheckUpdates = AutoCheckUpdatesCheck.IsChecked == true,
            EnableAppExclusions = EnableAppExclusionsCheck.IsChecked == true,
            ProtectTerminals = ProtectTerminalsCheck.IsChecked == true,
            AutoPauseInFullscreen = AutoPauseFullscreenCheck.IsChecked == true,
            ExcludedProcesses = [.. _draftExcludedProcesses],
            EnableHotkey = EnableHotkeyCheck.IsChecked == true,
            HotkeyModifiers = _draftHotkeyModifiers,
            HotkeyKey = _draftHotkeyKey,
            EnableDragOcr = DragOcrCheck.IsChecked == true,
            DragOcrSensitivity = DragOcrSensitivityCombo.SelectedValue is DragOcrSensitivity sens
                ? sens
                : DragOcrSensitivity.Medium,
            OcrLanguageTag = OcrLanguageCombo.SelectedValue as string ?? "auto",
            EnableOcrAiCorrection = OcrAiCorrectionCheck.IsChecked == true
        };
    }

    private async void TestConnectionButton_Click(object sender, RoutedEventArgs e)
    {
        _testCts?.Cancel();
        _testCts?.Dispose();
        _testCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));

        TestConnectionButton.IsEnabled = false;
        TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        TestResultText.Text = LocalizationService.Get("Str_Testing");

        try
        {
            var draft = CollectSettingsFromUi();
            var (ok, message, _) = await _llmService.TestConnectionAsync(draft, _testCts.Token);
            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, ok ? "SuccessBrush" : "ErrorBrush");
            TestResultText.Text = message;
        }
        catch (Exception ex)
        {
            TestResultText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
            TestResultText.Text = ex.Message;
        }
        finally
        {
            TestConnectionButton.IsEnabled = true;
        }
    }

    private void OpenDataDirButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(_dictionaryService.DictionariesDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = _settingsService.DataDirectory,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch errors.
        }
    }

    internal void ApplyUpdateCheckResult(UpdateCheckResult result)
    {
        _latestUpdateResult = result;
        UpdateProgressPanel.Visibility = Visibility.Collapsed;
        CancelUpdateButton.Visibility = Visibility.Collapsed;

        UpdateStatusText.Visibility = Visibility.Visible;
        if (result.IsUpdateAvailable)
        {
            UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            UpdateStatusText.Text = result.Asset is null
                ? $"{LocalizationService.Format("Str_UpdateAvailableFmt", result.LatestVersion)} · {LocalizationService.Get("Str_UpdateNoAsset")}"
                : LocalizationService.Format("Str_UpdateAvailableFmt", result.LatestVersion);

            InstallUpdateButton.Visibility = result.Asset is not null ? Visibility.Visible : Visibility.Collapsed;
            InstallUpdateButton.IsEnabled = result.Asset is not null;

            if (!string.IsNullOrWhiteSpace(result.ReleaseNotes))
            {
                ReleaseNotesText.Text = result.ReleaseNotes;
                ReleaseNotesBorder.Visibility = Visibility.Visible;
            }
            else
            {
                ReleaseNotesBorder.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            InstallUpdateButton.Visibility = Visibility.Collapsed;
            ReleaseNotesBorder.Visibility = Visibility.Collapsed;
            UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SuccessBrush");
            UpdateStatusText.Text = result.NoPublishedRelease
                ? LocalizationService.Get("Str_UpdateNoRelease")
                : LocalizationService.Format("Str_UpdateUpToDateFmt", result.CurrentVersion);
        }
    }

    public void FocusUpdatesSectionAndCheck(bool forceRecheck)
    {
        Dispatcher.BeginInvoke(() =>
        {
            SelectPage(PageIndexUpdates);
            if (!_isDownloadingUpdate && (forceRecheck || _latestUpdateResult is null || !_latestUpdateResult.IsUpdateAvailable))
            {
                _ = CheckUpdatesCoreAsync();
            }
        });
    }

    private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        await CheckUpdatesCoreAsync();
    }

    private async Task CheckUpdatesCoreAsync()
    {
        if (_isDownloadingUpdate)
            return;

        _updateCts?.Cancel();
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        CancellationToken ct = _updateCts.Token;

        CheckUpdateButton.IsEnabled = false;
        InstallUpdateButton.IsEnabled = false;
        UpdateProgressPanel.Visibility = Visibility.Collapsed;
        UpdateStatusText.Visibility = Visibility.Visible;
        UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        UpdateStatusText.Text = LocalizationService.Get("Str_CheckingUpdates");

        try
        {
            UpdateCheckResult result = await _updateService.CheckForUpdateAsync(ct);
            ApplyUpdateCheckResult(result);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Superseded by another check or cancelled.
        }
        catch (Exception ex)
        {
            InstallUpdateButton.Visibility = Visibility.Collapsed;
            ReleaseNotesBorder.Visibility = Visibility.Collapsed;
            UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
            UpdateStatusText.Text = LocalizationService.Format("Str_UpdateCheckFailedFmt", ex.Message);
        }
        finally
        {
            CheckUpdateButton.IsEnabled = true;
        }
    }

    private async void InstallUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_latestUpdateResult is null || !_latestUpdateResult.IsUpdateAvailable || _latestUpdateResult.Asset is null)
            return;

        _updateCts?.Cancel();
        _updateCts?.Dispose();
        _updateCts = new CancellationTokenSource();
        CancellationToken ct = _updateCts.Token;

        _isDownloadingUpdate = true;
        CheckUpdateButton.IsEnabled = false;
        InstallUpdateButton.IsEnabled = false;
        CancelUpdateButton.Visibility = Visibility.Visible;
        CancelUpdateButton.IsEnabled = true;

        UpdateStatusText.Visibility = Visibility.Visible;
        UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
        UpdateStatusText.Text = LocalizationService.Format("Str_UpdateDownloadingFmt", 0);

        UpdateProgressPanel.Visibility = Visibility.Visible;
        UpdateProgressBar.IsIndeterminate = false;
        UpdateProgressBar.Value = 0;
        UpdateProgressText.Text = "0%";

        var progress = new Progress<UpdateDownloadProgress>(p =>
        {
            if (p.TotalBytes is > 0)
            {
                int pct = (int)Math.Round(p.Percentage);
                UpdateProgressBar.IsIndeterminate = false;
                UpdateProgressBar.Value = p.Percentage;
                UpdateProgressText.Text = $"{pct}%";
                UpdateStatusText.Text = LocalizationService.Format("Str_UpdateDownloadingFmt", pct);
            }
            else
            {
                UpdateProgressBar.IsIndeterminate = true;
                UpdateProgressText.Text = $"{p.BytesReceived / 1024.0:F0} KB";
            }
        });

        try
        {
            PreparedUpdate prepared = await _updateService.DownloadAndPrepareUpdateAsync(_latestUpdateResult, progress, ct);

            CancelUpdateButton.IsEnabled = false;
            UpdateProgressBar.IsIndeterminate = true;
            UpdateProgressText.Text = "100%";
            UpdateStatusText.Text = LocalizationService.Get("Str_UpdatePreparing");

            await Task.Delay(150, ct);
            UpdateStatusText.Text = LocalizationService.Get("Str_UpdateRestarting");
            _updateService.LaunchUpdaterAndExit(prepared, _requestShutdown);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            UpdateProgressPanel.Visibility = Visibility.Collapsed;
            UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryTextBrush");
            UpdateStatusText.Text = LocalizationService.Get("Str_UpdateCancelled");
        }
        catch (Exception ex)
        {
            UpdateProgressPanel.Visibility = Visibility.Collapsed;
            UpdateStatusText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
            UpdateStatusText.Text = LocalizationService.Format("Str_UpdateInstallFailedFmt", ex.Message);
        }
        finally
        {
            _isDownloadingUpdate = false;
            CheckUpdateButton.IsEnabled = true;
            CancelUpdateButton.Visibility = Visibility.Collapsed;
            InstallUpdateButton.IsEnabled = _latestUpdateResult is { IsUpdateAvailable: true, Asset: not null };
        }
    }

    private void CancelUpdateButton_Click(object sender, RoutedEventArgs e)
    {
        _updateCts?.Cancel();
    }

    private void OpenReleasePageButton_Click(object sender, RoutedEventArgs e)
    {
        string url = !string.IsNullOrWhiteSpace(_latestUpdateResult?.ReleaseHtmlUrl)
            ? _latestUpdateResult.ReleaseHtmlUrl
            : UpdateService.ReleasesPageUrl;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch errors.
        }
    }

    private void ResetDefaultsButton_Click(object sender, RoutedEventArgs e)
    {
        var def = new AppSettings
        {
            ApiKey = CollectSettingsFromUi().ApiKey
        };
        LoadFromSettings(def);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        StopHotkeyRecording();
        Hide();
    }

    private void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        SaveSettingsAndMaybePromptDictionary(closeAfter: false);
    }

    private void ApplyAndCloseButton_Click(object sender, RoutedEventArgs e)
    {
        SaveSettingsAndMaybePromptDictionary(closeAfter: true);
    }

    private void SaveSettingsAndMaybePromptDictionary(bool closeAfter)
    {
        StopHotkeyRecording();
        LanguageCode prevMy = _settingsService.Current.MyLanguage;
        LanguageCode prevSecond = _settingsService.Current.SecondLanguage;

        AppSettings updated = CollectSettingsFromUi();
        _settingsService.Save(updated);

        if (prevMy != updated.MyLanguage)
        {
            RefreshDictionaryList(reloadFromDisk: true);
        }

        if (!_isDownloadingDict)
        {
            var recommendation = PresetDictionaryCatalog.FindRecommendationForLanguageChange(
                prevMy,
                prevSecond,
                updated.MyLanguage,
                updated.SecondLanguage,
                _dictionaryService.IsPresetInstalled);

            if (recommendation is { } rec)
            {
                string langName = LocalizationService.GetLanguageName(rec.NewLanguage);
                bool accepted = ConfirmDialog.Show(
                    this,
                    LocalizationService.Get("Str_SectionDictionary"),
                    LocalizationService.Format("Str_DictPromptNewLangFmt", langName),
                    LocalizationService.Get("Str_DictPromptYes"),
                    LocalizationService.Get("Str_DictPromptNo"),
                    _isCurrentDark);

                if (accepted)
                {
                    SelectPage(PageIndexDictionary);
                    _ = DownloadPresetDictionaryAsync(rec.Preset);
                    return;
                }
            }
        }

        if (closeAfter)
        {
            Hide();
        }
    }

    private void SettingsWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        StopHotkeyRecording();
        if (!AllowCloseToExit)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        _dictDownloadCts?.Cancel();
        _dictDownloadCts?.Dispose();
        _dictDownloadCts = null;
    }

    private void DragOcrCheck_Changed(object sender, RoutedEventArgs e)
    {
        UpdateOcrSubOptionsVisibility();
    }

    private void UpdateOcrSubOptionsVisibility()
    {
        bool enabled = DragOcrCheck.IsChecked == true;
        if (OcrSubOptionsPanel is not null)
            OcrSubOptionsPanel.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        if (DragOcrSensitivityCombo is not null)
            DragOcrSensitivityCombo.IsEnabled = enabled;
        if (OcrLanguageCombo is not null)
            OcrLanguageCombo.IsEnabled = enabled;
        if (OcrAiCorrectionCheck is not null)
            OcrAiCorrectionCheck.IsEnabled = enabled;
    }

    private void EnableHotkeyCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (HotkeyRecorderButton is null)
            return;
        bool enabled = EnableHotkeyCheck.IsChecked == true;
        HotkeyRecorderButton.IsEnabled = enabled;
        if (!enabled)
            StopHotkeyRecording();
    }

    private void HotkeyRecorderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isRecordingHotkey)
        {
            StopHotkeyRecording();
            return;
        }

        _isRecordingHotkey = true;
        _setHotkeyRecording(true);
        HotkeyRecorderButton.Content = LocalizationService.Get("Str_HotkeyPressPrompt");
        HotkeyRecorderButton.Focus();
        HotkeyHintText.Visibility = Visibility.Collapsed;
    }

    private void HotkeyRecorderButton_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!_isRecordingHotkey)
            return;

        e.Handled = true;
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);

        if (vk == HotkeyBinding.VkEscape)
        {
            StopHotkeyRecording();
            return;
        }

        if (HotkeyBinding.IsModifierVk(vk))
            return;

        uint mods = 0;
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) mods |= HotkeyBinding.ModControl;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) mods |= HotkeyBinding.ModAlt;
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) mods |= HotkeyBinding.ModShift;
        if ((Keyboard.Modifiers & ModifierKeys.Windows) != 0) mods |= HotkeyBinding.ModWin;

        if (!HotkeyBinding.IsValid(mods, vk))
        {
            HotkeyHintText.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
            HotkeyHintText.Text = LocalizationService.Get("Str_HotkeyInvalidHint");
            HotkeyHintText.Visibility = Visibility.Visible;
            return;
        }

        _draftHotkeyModifiers = mods;
        _draftHotkeyKey = vk;
        StopHotkeyRecording();
    }

    private void HotkeyRecorderButton_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_isRecordingHotkey)
            StopHotkeyRecording();
    }

    private void StopHotkeyRecording()
    {
        if (_isRecordingHotkey)
        {
            _isRecordingHotkey = false;
            _setHotkeyRecording(false);
        }
        UpdateHotkeyRecorderUi();
    }

    private void UpdateHotkeyRecorderUi()
    {
        if (HotkeyRecorderButton is null || HotkeyHintText is null)
            return;

        HotkeyRecorderButton.Content = HotkeyBinding.FormatDisplay(_draftHotkeyModifiers, _draftHotkeyKey);
        HotkeyHintText.Visibility = Visibility.Collapsed;
    }

    private void EnableAppExclusionsCheck_Changed(object sender, RoutedEventArgs e)
    {
        UpdateExclusionsEnabledState();
    }

    private void UpdateExclusionsEnabledState()
    {
        if (ProtectTerminalsCheck is null || AutoPauseFullscreenCheck is null)
            return;

        bool enabled = EnableAppExclusionsCheck.IsChecked == true;
        ProtectTerminalsCheck.IsEnabled = enabled;
        AutoPauseFullscreenCheck.IsEnabled = enabled;
    }

    private void RefreshExcludedProcessesList()
    {
        if (ExcludedProcessesListControl is null || ExclusionsEmptyStatePanel is null)
            return;

        _draftExcludedProcesses.Sort(StringComparer.OrdinalIgnoreCase);
        var items = _draftExcludedProcesses
            .Select((name, idx) => new ExcludedProcessListItem(name, ShowTopDivider: idx > 0))
            .ToList();

        ExcludedProcessesListControl.ItemsSource = items;
        ExclusionsEmptyStatePanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshRunningAppsCombo()
    {
        if (RunningAppsCombo is null)
            return;

        var running = ForegroundAppGuard.GetRunningWindowedProcessNames();
        RunningAppsCombo.ItemsSource = running;
        if (running.Count > 0)
            RunningAppsCombo.SelectedIndex = 0;
    }

    private void RefreshRunningAppsButton_Click(object sender, RoutedEventArgs e)
    {
        RefreshRunningAppsCombo();
    }

    private void AddRunningAppButton_Click(object sender, RoutedEventArgs e)
    {
        if (RunningAppsCombo.SelectedItem is string name)
            AddExcludedProcess(name);
    }

    private void AddManualProcessButton_Click(object sender, RoutedEventArgs e)
    {
        AddExcludedProcess(ManualProcessTextBox.Text);
        ManualProcessTextBox.Clear();
    }

    private void ManualProcessTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            AddExcludedProcess(ManualProcessTextBox.Text);
            ManualProcessTextBox.Clear();
        }
    }

    private void ManualProcessTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        UpdateManualProcessPlaceholder();
    }

    private void UpdateManualProcessPlaceholder()
    {
        if (ManualProcessPlaceholder is null || ManualProcessTextBox is null)
            return;

        ManualProcessPlaceholder.Visibility = string.IsNullOrEmpty(ManualProcessTextBox.Text)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void AddExcludedProcess(string? rawName)
    {
        string norm = ForegroundAppGuard.NormalizeProcessName(rawName);
        if (string.IsNullOrEmpty(norm) ||
            string.Equals(norm, "sidebuttontranslate", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (!_draftExcludedProcesses.Any(p => string.Equals(p, norm, StringComparison.OrdinalIgnoreCase)))
        {
            _draftExcludedProcesses.Add(norm);
            RefreshExcludedProcessesList();
        }
    }

    private void RemoveExcludedProcessButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.Tag is not string name)
            return;

        _draftExcludedProcesses.RemoveAll(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase));
        RefreshExcludedProcessesList();
    }
}
