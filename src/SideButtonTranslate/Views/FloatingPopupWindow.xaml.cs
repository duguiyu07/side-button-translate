using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;
using SideButtonTranslate.Services;

namespace SideButtonTranslate.Views;

public partial class FloatingPopupWindow : Window
{
    private const double ShadowMargin = 10.0;

    private readonly DispatcherTimer _copyResetTimer;
    private bool _placedAbove;
    private double _anchorBottomDip;
    private bool _isCopyConfirmed;
    private bool _isErrorForeground;
    private string _copyableText = string.Empty;

    public event Action? RetryRequested;
    public event Action? SettingsRequested;

    public FloatingPopupWindow()
    {
        InitializeComponent();

        _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            ResetCopyIcon();
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Methods.MakeWindowNoActivateAndToolWindow(hwnd);
        };

        SizeChanged += FloatingPopupWindow_SizeChanged;
    }

    public void ApplyFontSize(double fontSize)
    {
        double clamped = Math.Clamp(fontSize, 11.0, 18.0);
        ResultTextBox.FontSize = clamped;
        LoadingBlock.FontSize = clamped;
        DictHeaderBlock.FontSize = clamped;
    }

    internal void ShowLoadingAt(CapturedSelection selection, double fontSize)
    {
        ApplyFontSize(fontSize);
        ResetCopyIcon();

        DictHeaderBlock.Visibility = Visibility.Collapsed;
        ResultTextBox.Visibility = Visibility.Collapsed;
        ResultTextBox.Text = string.Empty;
        SetResultForeground(isError: false);
        LoadingBlock.Visibility = Visibility.Visible;
        _copyableText = string.Empty;
        ContentScrollViewer.ScrollToTop();

        var (workAreaPhys, dpiX, dpiY) = Win32Methods.GetMonitorInfoForPoint(
            (int)selection.PhysicalCursorPoint.X,
            (int)selection.PhysicalCursorPoint.Y);

        double scaleX = dpiX / 96.0;
        double scaleY = dpiY / 96.0;

        Rect? selectionDip = null;
        if (selection.PhysicalSelectionRect is Rect r)
        {
            selectionDip = new Rect(r.X / scaleX, r.Y / scaleY, r.Width / scaleX, r.Height / scaleY);
        }

        var cursorDip = new Point(
            selection.PhysicalCursorPoint.X / scaleX,
            selection.PhysicalCursorPoint.Y / scaleY);

        var workAreaDip = new Rect(
            workAreaPhys.X / scaleX,
            workAreaPhys.Y / scaleY,
            workAreaPhys.Width / scaleX,
            workAreaPhys.Height / scaleY);

        // Measure initial compact size
        PopupRootBorder.Measure(new Size(340, 210));
        double estW = Math.Clamp(PopupRootBorder.DesiredSize.Width, 200, 340);
        double estH = Math.Clamp(PopupRootBorder.DesiredSize.Height, 86, 210);

        var placement = PopupPositioner.CalculatePlacement(
            selectionDip,
            cursorDip,
            new Size(estW, estH),
            workAreaDip,
            gap: 10.0,
            shadowMargin: ShadowMargin);

        _placedAbove = placement.PlacedAbove;
        _anchorBottomDip = placement.VisibleTop + estH;

        Left = placement.WindowLeft;
        Top = placement.WindowTop;

        if (!IsVisible)
            Show();
    }

    internal void ApplyUpdate(TranslationUpdate update)
    {
        if (update.IsStreaming && string.IsNullOrEmpty(update.BodyText))
        {
            DictHeaderBlock.Visibility = Visibility.Collapsed;
            ResultTextBox.Visibility = Visibility.Collapsed;
            LoadingBlock.Visibility = Visibility.Visible;
            return;
        }

        LoadingBlock.Visibility = Visibility.Collapsed;
        ResultTextBox.Visibility = Visibility.Visible;

        if (update.IsError)
        {
            DictHeaderBlock.Visibility = Visibility.Collapsed;
            SetResultForeground(isError: true);
            ResultTextBox.Text = update.BodyText;
            _copyableText = update.BodyText;
            return;
        }

        SetResultForeground(isError: false);

        if (update.IsDictionary && !string.IsNullOrWhiteSpace(update.Headword))
        {
            DictHeaderBlock.Visibility = Visibility.Visible;
            HeadwordRun.Text = update.Headword;
            PhoneticRun.Text = update.Phonetic ?? string.Empty;
            ResultTextBox.Text = update.BodyText;
            _copyableText = string.IsNullOrWhiteSpace(update.Phonetic)
                ? $"{update.Headword}\n{update.BodyText}"
                : $"{update.Headword} {update.Phonetic}\n{update.BodyText}";
        }
        else
        {
            DictHeaderBlock.Visibility = Visibility.Collapsed;
            ResultTextBox.Text = update.BodyText;
            _copyableText = update.BodyText;
        }
    }

    public void HidePopup()
    {
        if (IsVisible)
            Hide();
    }

    public bool ContainsPhysicalPoint(int physX, int physY)
    {
        if (!IsVisible)
            return false;

        try
        {
            Point topLeft = PopupRootBorder.PointToScreen(new Point(0, 0));
            Point bottomRight = PopupRootBorder.PointToScreen(
                new Point(PopupRootBorder.ActualWidth, PopupRootBorder.ActualHeight));

            return physX >= topLeft.X && physX <= bottomRight.X &&
                   physY >= topLeft.Y && physY <= bottomRight.Y;
        }
        catch
        {
            return false;
        }
    }

    private void SetResultForeground(bool isError)
    {
        if (_isErrorForeground == isError)
            return;
        _isErrorForeground = isError;
        ResultTextBox.SetResourceReference(
            TextBox.ForegroundProperty,
            isError ? "ErrorBrush" : "PrimaryTextBrush");
    }

    private void FloatingPopupWindow_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_placedAbove || !IsVisible)
            return;

        double visibleHeight = Math.Max(0, ActualHeight - ShadowMargin * 2);
        double targetTop = _anchorBottomDip - visibleHeight - ShadowMargin;
        if (Math.Abs(Top - targetTop) > 0.5)
            Top = targetTop;
    }

    private void ResultTextBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (ContentScrollViewer.ScrollableHeight > 0)
        {
            ContentScrollViewer.ScrollToVerticalOffset(ContentScrollViewer.VerticalOffset - e.Delta / 3.0);
            e.Handled = true;
        }
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_copyableText))
            return;

        try
        {
            Clipboard.SetText(_copyableText, TextDataFormat.UnicodeText);
            _isCopyConfirmed = true;
            CopyIconPath.Data = (Geometry)FindResource("CheckIcon");
            CopyButton.SetResourceReference(ForegroundProperty, "SuccessBrush");
            _copyResetTimer.Stop();
            _copyResetTimer.Start();
        }
        catch
        {
            // Ignore transient clipboard lock.
        }
    }

    private void ResetCopyIcon()
    {
        if (!_isCopyConfirmed)
            return;
        _isCopyConfirmed = false;
        CopyIconPath.Data = (Geometry)FindResource("CopyIcon");
        CopyButton.SetResourceReference(ForegroundProperty, "SecondaryTextBrush");
    }

    private void RetryButton_Click(object sender, RoutedEventArgs e)
    {
        RetryRequested?.Invoke();
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        HidePopup();
        SettingsRequested?.Invoke();
    }
}
