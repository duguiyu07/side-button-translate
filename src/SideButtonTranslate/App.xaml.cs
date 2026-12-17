using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using Microsoft.Win32;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;
using SideButtonTranslate.Services;
using SideButtonTranslate.Views;
using WinForms = System.Windows.Forms;

namespace SideButtonTranslate;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\SideButtonTranslate_SingleInstance_Mutex";
    private const string ShowSettingsEventName = @"Local\SideButtonTranslate_ShowSettings_Event";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _showSettingsEvent;
    private CancellationTokenSource? _ipcCts;

    private SettingsService? _settingsService;
    private DictionaryService? _dictionaryService;
    private LlmTranslationService? _llmService;
    private SelectionCaptureService? _captureService;
    private TranslationCoordinator? _coordinator;
    private GlobalMouseHook? _mouseHook;

    private FloatingPopupWindow? _popupWindow;
    private SettingsWindow? _settingsWindow;
    private WinForms.NotifyIcon? _trayIcon;
    private WinForms.ToolStripMenuItem? _openSettingsMenuItem;
    private WinForms.ToolStripMenuItem? _pauseMenuItem;
    private WinForms.ToolStripMenuItem? _exitMenuItem;
    private Icon? _generatedTrayIcon;
    private bool _isCurrentThemeDark = true;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _instanceMutex = new Mutex(true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            TrySignalExistingInstance();
            Shutdown();
            return;
        }

        _showSettingsEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEventName);
        StartIpcWakeupListener();

        _settingsService = new SettingsService();
        ApplyTheme(_settingsService.Current.ThemeMode);
        LocalizationService.ApplyToApplication(_settingsService.Current.MyLanguage);

        _dictionaryService = new DictionaryService(_settingsService.DataDirectory);
        _llmService = new LlmTranslationService();
        _captureService = new SelectionCaptureService(Dispatcher);
        var languageDetector = new LanguageDetector();

        _coordinator = new TranslationCoordinator(
            _settingsService,
            _captureService,
            languageDetector,
            _dictionaryService,
            _llmService,
            Dispatcher);

        // Pre-warm popup window so first trigger renders instantly (<10ms)
        _popupWindow = new FloatingPopupWindow();
        _popupWindow.ApplyFontSize(_settingsService.Current.FontSize);

        _coordinator.PopupOpenRequested += (selection, _) =>
        {
            _popupWindow.ShowLoadingAt(selection, _settingsService.Current.FontSize);
        };
        _coordinator.UpdatePublished += update =>
        {
            _popupWindow.ApplyUpdate(update);
        };
        _popupWindow.RetryRequested += () => _ = Task.Run(() => _coordinator.RetryLastAsync());
        _popupWindow.SettingsRequested += ShowSettingsWindow;

        _mouseHook = new GlobalMouseHook
        {
            TriggerButton = _settingsService.Current.TriggerButton,
            IsEnabled = true,
            IsPopupVisible = false
        };
        _popupWindow.IsVisibleChanged += (_, _) => _mouseHook.IsPopupVisible = _popupWindow.IsVisible;

        // Run selection capture & HTTP streaming completely off the WPF UI thread
        _mouseHook.SideButtonClicked += (x, y) =>
        {
            _ = Task.Run(() => _coordinator.HandleSideButtonTriggerAsync(x, y));
        };
        _mouseHook.AnyMouseButtonDown += (x, y) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_popupWindow.IsVisible && !_popupWindow.ContainsPhysicalPoint(x, y))
                {
                    _coordinator.CancelCurrent();
                    _popupWindow.HidePopup();
                }
            });
        };
        _mouseHook.EscapePressed += () =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                _coordinator.CancelCurrent();
                _popupWindow.HidePopup();
            });
        };
        _mouseHook.Install();

        _settingsService.SettingsChanged += OnSettingsChanged;
        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;

        InitializeTrayIcon();

        if (string.IsNullOrWhiteSpace(_settingsService.Current.ApiKey))
        {
            ShowSettingsWindow();
        }
    }

    private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General &&
            _settingsService?.Current.ThemeMode == AppThemeMode.System)
        {
            Dispatcher.BeginInvoke(() => ApplyTheme(AppThemeMode.System));
        }
    }

    private void OnSettingsChanged(AppSettings updated)
    {
        ApplyTheme(updated.ThemeMode);
        LocalizationService.ApplyToApplication(updated.MyLanguage);
        _settingsWindow?.RefreshLocalizedDynamicText();
        RefreshTrayLocalization();

        _popupWindow?.ApplyFontSize(updated.FontSize);
        if (_mouseHook is not null)
            _mouseHook.TriggerButton = updated.TriggerButton;
    }

    private void ApplyTheme(AppThemeMode mode)
    {
        bool useLight = mode switch
        {
            AppThemeMode.Light => true,
            AppThemeMode.Dark => false,
            AppThemeMode.System => SettingsService.IsSystemLightTheme(),
            _ => false
        };

        _isCurrentThemeDark = !useLight;

        string themeUri = useLight
            ? "Resources/Themes/LightTheme.xaml"
            : "Resources/Themes/DarkTheme.xaml";

        var merged = Resources.MergedDictionaries;
        if (merged.Count > 0)
        {
            merged[0] = new ResourceDictionary { Source = new Uri(themeUri, UriKind.Relative) };
        }

        _settingsWindow?.ApplyTitleBarTheme(_isCurrentThemeDark);
    }

    private void InitializeTrayIcon()
    {
        _generatedTrayIcon = CreateTrayIconBitmap();

        var menu = new WinForms.ContextMenuStrip();
        _openSettingsMenuItem = new WinForms.ToolStripMenuItem("", null, (_, _) => Dispatcher.Invoke(ShowSettingsWindow));
        _pauseMenuItem = new WinForms.ToolStripMenuItem("", null, (_, _) => Dispatcher.Invoke(ToggleHookPause));
        _exitMenuItem = new WinForms.ToolStripMenuItem("", null, (_, _) => Dispatcher.Invoke(Shutdown));

        menu.Items.Add(_openSettingsMenuItem);
        menu.Items.Add(_pauseMenuItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_exitMenuItem);

        _trayIcon = new WinForms.NotifyIcon
        {
            Icon = _generatedTrayIcon,
            ContextMenuStrip = menu,
            Visible = true
        };
        _trayIcon.DoubleClick += (_, _) => Dispatcher.Invoke(ShowSettingsWindow);
        RefreshTrayLocalization();
    }

    private void RefreshTrayLocalization()
    {
        bool isActive = _mouseHook?.IsEnabled ?? true;
        if (_openSettingsMenuItem is not null)
            _openSettingsMenuItem.Text = LocalizationService.Get("Str_TrayOpenSettings");
        if (_pauseMenuItem is not null)
            _pauseMenuItem.Text = LocalizationService.Get(isActive ? "Str_TrayPause" : "Str_TrayResume");
        if (_exitMenuItem is not null)
            _exitMenuItem.Text = LocalizationService.Get("Str_TrayExit");
        if (_trayIcon is not null)
            _trayIcon.Text = LocalizationService.Get(isActive ? "Str_TrayTooltipActive" : "Str_TrayTooltipPaused");
    }

    private void ToggleHookPause()
    {
        if (_mouseHook is null)
            return;

        _mouseHook.IsEnabled = !_mouseHook.IsEnabled;
        RefreshTrayLocalization();
    }

    private void ShowSettingsWindow()
    {
        if (_settingsService is null || _dictionaryService is null || _llmService is null)
            return;

        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(_settingsService, _dictionaryService, _llmService, _isCurrentThemeDark);
        }
        else
        {
            _settingsWindow.ReloadCurrentSettings();
            _settingsWindow.ApplyTitleBarTheme(_isCurrentThemeDark);
        }

        if (!_settingsWindow.IsVisible)
            _settingsWindow.Show();

        if (_settingsWindow.WindowState == WindowState.Minimized)
            _settingsWindow.WindowState = WindowState.Normal;

        _settingsWindow.Activate();
    }

    private void StartIpcWakeupListener()
    {
        _ipcCts = new CancellationTokenSource();
        CancellationToken ct = _ipcCts.Token;

        Task.Run(() =>
        {
            while (!ct.IsCancellationRequested && _showSettingsEvent is not null)
            {
                if (_showSettingsEvent.WaitOne(500))
                {
                    Dispatcher.BeginInvoke(ShowSettingsWindow);
                }
            }
        }, ct);
    }

    private static void TrySignalExistingInstance()
    {
        try
        {
            using var ev = EventWaitHandle.OpenExisting(ShowSettingsEventName);
            ev.Set();
        }
        catch
        {
            // Ignore if handle not ready.
        }
    }

    private static Icon CreateTrayIconBitmap()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(46, 134, 247));
            using var path = new GraphicsPath();
            int r = 7;
            path.AddArc(1, 1, r * 2, r * 2, 180, 90);
            path.AddArc(31 - r * 2, 1, r * 2, r * 2, 270, 90);
            path.AddArc(31 - r * 2, 31 - r * 2, r * 2, r * 2, 0, 90);
            path.AddArc(1, 31 - r * 2, r * 2, r * 2, 90, 90);
            path.CloseFigure();
            g.FillPath(bgBrush, path);

            using var font = new Font("Segoe UI", 13.5f, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
            using var textBrush = new SolidBrush(Color.White);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString("译", font, textBrush, new RectangleF(0, 1, 32, 31), sf);
        }

        IntPtr hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;

        _ipcCts?.Cancel();
        _ipcCts?.Dispose();
        _showSettingsEvent?.Dispose();

        if (_settingsWindow is not null)
        {
            _settingsWindow.AllowCloseToExit = true;
            _settingsWindow.Close();
        }

        _popupWindow?.Close();
        _mouseHook?.Dispose();
        _coordinator?.Dispose();

        if (_trayIcon is not null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
        }
        _generatedTrayIcon?.Dispose();
        _instanceMutex?.Dispose();

        base.OnExit(e);
    }
}
