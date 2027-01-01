using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using SideButtonTranslate.Models;
using SideButtonTranslate.Native;
using SideButtonTranslate.Services;

namespace SideButtonTranslate.Views;

public partial class PinnedTranslationWindow : Window
{
    public const double MinOpacityValue = 0.25;
    public const double MaxOpacityValue = 1.0;
    private const double OpacityStep = 0.05;
    private const double ShadowMargin = 10.0;
    private const double MinCardWidth = 248.0;
    private const double MaxCardWidth = 760.0;
    private const double MinCardHeight = 92.0;
    private const double MaxCardHeight = 680.0;

    private readonly DispatcherTimer _copyResetTimer;
    private readonly string _copyableTranslation;
    private readonly bool _isSynonyms;
    private readonly bool _useRichTranslation;
    private bool _isCopyConfirmed;
    private bool _isResizing;
    private bool _controlsVisible;

    internal PinnedTranslationWindow(PinnedTranslationData data)
    {
        InitializeComponent();

        _copyableTranslation = data.TranslatedText;
        _isSynonyms = data.IsSynonyms;
        _useRichTranslation = !data.IsDictionary && (data.IsSynonyms || MarkdownParser.HasRichFormatting(data.TranslatedText));

        string originalText = FormatOriginalDisplayText(data);
        if (string.IsNullOrWhiteSpace(originalText))
        {
            OriginalSection.Visibility = Visibility.Collapsed;
        }
        else
        {
            OriginalSection.Visibility = Visibility.Visible;
            OriginalTextBox.Text = originalText;
        }

        if (_useRichTranslation)
        {
            TranslatedTextBox.Visibility = Visibility.Collapsed;
            TranslatedRichTextBox.Visibility = Visibility.Visible;
        }
        else
        {
            TranslatedRichTextBox.Visibility = Visibility.Collapsed;
            TranslatedTextBox.Visibility = Visibility.Visible;
            TranslatedTextBox.Text = data.TranslatedText;
        }
        ApplyFontSize(data.FontSize);

        Left = data.InitialLeft;
        Top = data.InitialTop;

        _copyResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _copyResetTimer.Tick += (_, _) =>
        {
            _copyResetTimer.Stop();
            ResetCopyIcon();
        };

        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                Win32Methods.MakeWindowToolWindow(hwnd);
        };

        Loaded += PinnedTranslationWindow_Loaded;
        Closed += (_, _) => _copyResetTimer.Stop();
    }

    public void ApplyFontSize(double fontSize)
    {
        double clamped = Math.Clamp(fontSize, 11.0, 18.0);
        TranslatedTextBox.FontSize = clamped;
        TranslatedRichTextBox.FontSize = clamped;
        OriginalTextBox.FontSize = Math.Max(10.5, clamped - 0.5);
        if (_useRichTranslation)
        {
            var doc = RichDocumentBuilder.BuildDocument(_copyableTranslation, clamped, _isSynonyms);
            if (SizeToContent != SizeToContent.Manual)
            {
                double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                TranslatedRichTextBox.Width = RichDocumentBuilder.EstimateIdealWidth(doc, minContentWidth: 226, maxContentWidth: 378, pixelsPerDip: ppd);
            }
            else
            {
                TranslatedRichTextBox.Width = double.NaN;
            }
            TranslatedRichTextBox.Document = doc;
        }
    }

    internal static double ClampOpacity(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
            return MaxOpacityValue;

        return Math.Round(Math.Clamp(value, MinOpacityValue, MaxOpacityValue), 2);
    }

    internal static bool ShouldShowControlBar(bool isPointerOver, bool isSliderCaptured, bool isResizing) =>
        isPointerOver || isSliderCaptured || isResizing;

    internal static Point ClampWindowBoundsToWorkArea(
        double left,
        double top,
        double width,
        double height,
        Rect workAreaDip,
        double shadowMargin = ShadowMargin)
    {
        double visibleW = Math.Max(0, width - shadowMargin * 2);
        double visibleH = Math.Max(0, height - shadowMargin * 2);

        double minLeft = workAreaDip.Left + 4 - shadowMargin;
        double maxLeft = Math.Max(minLeft, workAreaDip.Right - visibleW - 4 - shadowMargin);
        double minTop = workAreaDip.Top + 4 - shadowMargin;
        double maxTop = Math.Max(minTop, workAreaDip.Bottom - visibleH - 4 - shadowMargin);

        return new Point(
            Math.Clamp(left, minLeft, maxLeft),
            Math.Clamp(top, minTop, maxTop));
    }

    internal static string FormatOriginalDisplayText(PinnedTranslationData data)
    {
        string source = (data.SourceText ?? string.Empty).Trim();
        if (data.IsDictionary && !string.IsNullOrWhiteSpace(data.Headword))
        {
            string head = data.Headword.Trim();
            string phonetic = (data.Phonetic ?? string.Empty).Trim();
            string header = string.IsNullOrEmpty(phonetic) ? head : $"{head} {phonetic}";

            if (string.IsNullOrEmpty(source) || string.Equals(source, head, StringComparison.OrdinalIgnoreCase))
                return header;

            return $"{source} → {header}";
        }

        return source;
    }

    private void PinnedTranslationWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            Win32Methods.GetCursorPos(out var cursorPt);
            var (workAreaPhys, dpiX, dpiY) = Win32Methods.GetMonitorInfoForPoint(cursorPt.X, cursorPt.Y);
            double scaleX = dpiX / 96.0;
            double scaleY = dpiY / 96.0;

            var workAreaDip = new Rect(
                workAreaPhys.X / scaleX,
                workAreaPhys.Y / scaleY,
                workAreaPhys.Width / scaleX,
                workAreaPhys.Height / scaleY);

            Point clamped = ClampWindowBoundsToWorkArea(Left, Top, ActualWidth, ActualHeight, workAreaDip, ShadowMargin);
            Left = clamped.X;
            Top = clamped.Y;
        }
        catch
        {
            // Keep initial position if monitor query fails.
        }

        UpdateControlsVisibility(animate: false);
    }

    private void CardBorder_MouseEnter(object sender, MouseEventArgs e) =>
        UpdateControlsVisibility(animate: true);

    private void CardBorder_MouseLeave(object sender, MouseEventArgs e) =>
        UpdateControlsVisibility(animate: true);

    private void OpacitySlider_LostMouseCapture(object sender, MouseEventArgs e) =>
        UpdateControlsVisibility(animate: true);

    private void UpdateControlsVisibility(bool animate)
    {
        bool show = ShouldShowControlBar(
            CardBorder.IsMouseOver,
            OpacitySlider.IsMouseCaptureWithin,
            _isResizing);

        if (animate && show == _controlsVisible)
            return;

        _controlsVisible = show;
        ControlBarBorder.IsHitTestVisible = show;
        ResizeThumb.IsHitTestVisible = show;

        double targetOpacity = show ? 1.0 : 0.0;
        if (!animate)
        {
            ControlBarBorder.BeginAnimation(OpacityProperty, null);
            ResizeThumb.BeginAnimation(OpacityProperty, null);
            ControlBarBorder.Opacity = targetOpacity;
            ResizeThumb.Opacity = targetOpacity;
            return;
        }

        var anim = new DoubleAnimation(targetOpacity, TimeSpan.FromMilliseconds(show ? 140 : 180))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
        };
        ControlBarBorder.BeginAnimation(OpacityProperty, anim);
        ResizeThumb.BeginAnimation(OpacityProperty, anim);
    }

    private void CardBorder_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.ButtonState != MouseButtonState.Pressed || e.ClickCount != 1)
            return;

        if (IsFromInteractiveControl(e.OriginalSource as DependencyObject))
            return;

        try
        {
            DragMove();
            e.Handled = true;
        }
        catch
        {
            // Ignore transient DragMove state errors.
        }
    }

    private static bool IsFromInteractiveControl(DependencyObject? source)
    {
        DependencyObject? cur = source;
        while (cur is not null)
        {
            if (cur is ButtonBase or Slider or Thumb or TextBoxBase or ScrollBar)
                return true;
            cur = cur is Visual
                ? VisualTreeHelper.GetParent(cur)
                : LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        double clamped = ClampOpacity(e.NewValue);
        Opacity = clamped;
        if (OpacityValueText is not null)
            OpacityValueText.Text = $"{Math.Round(clamped * 100):0}%";
    }

    private void ControlBar_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        AdjustOpacityByWheel(e.Delta);
        e.Handled = true;
    }

    private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            AdjustOpacityByWheel(e.Delta);
            e.Handled = true;
        }
    }

    private void AdjustOpacityByWheel(int delta)
    {
        if (delta == 0)
            return;

        double step = delta > 0 ? OpacityStep : -OpacityStep;
        OpacitySlider.Value = ClampOpacity(OpacitySlider.Value + step);
    }

    private void InnerTextBox_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
            return;

        if (ContentScrollViewer.ScrollableHeight > 0)
        {
            ContentScrollViewer.ScrollToVerticalOffset(ContentScrollViewer.VerticalOffset - e.Delta / 3.0);
            e.Handled = true;
        }
    }

    private void ResizeThumb_DragStarted(object sender, DragStartedEventArgs e)
    {
        _isResizing = true;
        UpdateControlsVisibility(animate: true);
    }

    private void ResizeThumb_DragDelta(object sender, DragDeltaEventArgs e)
    {
        if (SizeToContent != SizeToContent.Manual)
        {
            double curW = CardBorder.ActualWidth > 0 ? CardBorder.ActualWidth : MinCardWidth;
            double curH = CardBorder.ActualHeight > 0 ? CardBorder.ActualHeight : MinCardHeight;
            SizeToContent = SizeToContent.Manual;
            TranslatedRichTextBox.Width = double.NaN;
            CardBorder.MaxWidth = MaxCardWidth;
            CardBorder.MaxHeight = MaxCardHeight;
            CardBorder.Width = curW;
            CardBorder.Height = curH;
            Width = curW + ShadowMargin * 2;
            Height = curH + ShadowMargin * 2;
        }

        double nextW = Math.Clamp((double.IsNaN(CardBorder.Width) ? CardBorder.ActualWidth : CardBorder.Width) + e.HorizontalChange, MinCardWidth, MaxCardWidth);
        double nextH = Math.Clamp((double.IsNaN(CardBorder.Height) ? CardBorder.ActualHeight : CardBorder.Height) + e.VerticalChange, MinCardHeight, MaxCardHeight);

        CardBorder.Width = nextW;
        CardBorder.Height = nextH;
        Width = nextW + ShadowMargin * 2;
        Height = nextH + ShadowMargin * 2;
    }

    private void ResizeThumb_DragCompleted(object sender, DragCompletedEventArgs e)
    {
        _isResizing = false;
        UpdateControlsVisibility(animate: true);
    }

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_copyableTranslation))
            return;

        try
        {
            Clipboard.SetText(_copyableTranslation, TextDataFormat.UnicodeText);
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

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
