using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;
using SideButtonTranslate.Services;

namespace SideButtonTranslate.Views;

public partial class SettingsWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly DictionaryService _dictionaryService;
    private readonly LlmTranslationService _llmService;
    private readonly UpdateService _updateService;
    private readonly Action _requestShutdown;

    private bool _isLoading;
    private bool _isSyncingApiKey;
    private bool _showPlainApiKey;
    private bool _isCurrentDark = true;
    private bool _isDownloadingUpdate;
    private LanguageCode _prevMyLang;
    private LanguageCode _prevSecondLang;
    private CancellationTokenSource? _testCts;
    private CancellationTokenSource? _updateCts;
    private UpdateCheckResult? _latestUpdateResult;

    public bool AllowCloseToExit { get; set; }

    private sealed record LanguageOption(LanguageCode Code, string Name);
    private sealed record ThemeOption(AppThemeMode Mode, string Name);
    private sealed record ProviderOption(string Id, string DisplayName, string BaseUrl, string DefaultModel);

    internal SettingsWindow(
        SettingsService settingsService,
        DictionaryService dictionaryService,
        LlmTranslationService llmService,
        UpdateService updateService,
        Action requestShutdown,
        bool isCurrentDark)
    {
        _settingsService = settingsService;
        _dictionaryService = dictionaryService;
        _llmService = llmService;
        _updateService = updateService;
        _requestShutdown = requestShutdown;
        _isCurrentDark = isCurrentDark;

        InitializeComponent();
        InitializeOptionLists();
        LoadFromSettings(_settingsService.Current);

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
        AppThemeMode? selectedTheme = ThemeCombo.SelectedValue is AppThemeMode m ? m : null;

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

            ThemeCombo.ItemsSource = new List<ThemeOption>
            {
                new(AppThemeMode.System, LocalizationService.Get("Str_ThemeSystem")),
                new(AppThemeMode.Dark, LocalizationService.Get("Str_ThemeDark")),
                new(AppThemeMode.Light, LocalizationService.Get("Str_ThemeLight"))
            };

            if (selectedTheme.HasValue)
                ThemeCombo.SelectedValue = selectedTheme.Value;
        }
        finally
        {
            _isLoading = wasLoading;
        }
    }

    public void RefreshLocalizedDynamicText()
    {
        RebuildLocalizedOptionLists();
        UpdateRoutePreview();
        RefreshDictionaryStatus();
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
            SmartInterceptCheck.IsChecked = s.SmartIntercept;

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

            ThemeCombo.SelectedValue = s.ThemeMode;
            UseOfflineDictCheck.IsChecked = s.UseOfflineDictionary;
            RefreshDictionaryStatus();

            AutoCheckUpdatesCheck.IsChecked = s.AutoCheckUpdates;
            RefreshVersionAndUpdateLocalization();

            TestResultText.Text = string.Empty;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void RefreshDictionaryStatus()
    {
        _dictionaryService.ReloadOfflineIndex(_settingsService.DataDirectory);
        DictStatusText.Text = _dictionaryService.HasOfflineDictionary
            ? LocalizationService.Format("Str_DictReadyFmt", _dictionaryService.OfflineEntryCount)
            : LocalizationService.Get("Str_DictMissing");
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
        return new AppSettings
        {
            LaunchAtStartup = LaunchAtStartupCheck.IsChecked == true,
            TriggerButton = ForwardSideRadio.IsChecked == true ? MouseSideButton.Forward : MouseSideButton.Back,
            SmartIntercept = SmartInterceptCheck.IsChecked == true,
            MyLanguage = MyLanguageCombo.SelectedValue is LanguageCode my ? my : LanguageCode.ZhHans,
            SecondLanguage = SecondLanguageCombo.SelectedValue is LanguageCode sec ? sec : LanguageCode.En,
            ProviderId = ProviderCombo.SelectedValue as string ?? "custom",
            ApiBaseUrl = BaseUrlTextBox.Text.Trim(),
            ModelName = ModelNameTextBox.Text.Trim(),
            ApiKey = apiKey.Trim(),
            FontSize = Math.Round(FontSizeSlider.Value),
            ThemeMode = ThemeCombo.SelectedValue is AppThemeMode mode ? mode : AppThemeMode.System,
            UseOfflineDictionary = UseOfflineDictCheck.IsChecked == true,
            AutoCheckUpdates = AutoCheckUpdatesCheck.IsChecked == true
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
            SettingsScrollViewerControl.ScrollToBottom();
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
        Hide();
    }

    private void ApplyButton_Click(object sender, RoutedEventArgs e)
    {
        _settingsService.Save(CollectSettingsFromUi());
    }

    private void ApplyAndCloseButton_Click(object sender, RoutedEventArgs e)
    {
        _settingsService.Save(CollectSettingsFromUi());
        Hide();
    }

    private void SettingsWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!AllowCloseToExit)
        {
            e.Cancel = true;
            Hide();
        }
    }
}
