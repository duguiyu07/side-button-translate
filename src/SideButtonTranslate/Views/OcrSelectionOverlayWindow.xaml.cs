using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using SideButtonTranslate.Native;

namespace SideButtonTranslate.Views;

public partial class OcrSelectionOverlayWindow : Window
{
    private Rect _monitorPhysBounds;
    private double _scaleX = 1.0;
    private double _scaleY = 1.0;
    private int _startPhysX;
    private int _startPhysY;
    private bool _isSelecting;

    public OcrSelectionOverlayWindow()
    {
        InitializeComponent();

        SourceInitialized += (_, _) =>
        {
            IntPtr hwnd = new WindowInteropHelper(this).Handle;
            Win32Methods.MakeWindowOverlayClickThrough(hwnd);
        };
    }

    public void BeginSelection(int startPhysX, int startPhysY, int curPhysX, int curPhysY)
    {
        var (monBounds, _, dpiX, dpiY) = Win32Methods.GetMonitorBoundsAndDpiForPoint(startPhysX, startPhysY);
        _monitorPhysBounds = monBounds;
        _scaleX = dpiX / 96.0;
        _scaleY = dpiY / 96.0;
        _startPhysX = ClampPhysX(startPhysX);
        _startPhysY = ClampPhysY(startPhysY);
        _isSelecting = true;

        double dipW = monBounds.Width / _scaleX;
        double dipH = monBounds.Height / _scaleY;
        Width = dipW;
        Height = dipH;

        UpdateGeometry(curPhysX, curPhysY);

        if (!IsVisible)
            Show();

        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            Win32Methods.SetWindowPos(
                hwnd,
                Win32Methods.HWND_TOPMOST,
                (int)Math.Round(monBounds.Left),
                (int)Math.Round(monBounds.Top),
                (int)Math.Round(monBounds.Width),
                (int)Math.Round(monBounds.Height),
                Win32Methods.SWP_NOACTIVATE | Win32Methods.SWP_SHOWWINDOW);
        }
    }

    public void UpdateSelection(int curPhysX, int curPhysY)
    {
        if (!_isSelecting)
            return;

        UpdateGeometry(curPhysX, curPhysY);
    }

    public Rect EndSelectionAndGetPhysicalRect(int endPhysX, int endPhysY)
    {
        bool wasSelecting = _isSelecting;
        _isSelecting = false;
        HideOverlay();

        if (!wasSelecting)
            return Rect.Empty;

        int x1 = _startPhysX;
        int y1 = _startPhysY;
        int x2 = ClampPhysX(endPhysX);
        int y2 = ClampPhysY(endPhysY);

        int left = Math.Min(x1, x2);
        int top = Math.Min(y1, y2);
        int width = Math.Abs(x2 - x1);
        int height = Math.Abs(y2 - y1);

        return new Rect(left, top, width, height);
    }

    public void CancelSelection()
    {
        _isSelecting = false;
        HideOverlay();
    }

    private void HideOverlay()
    {
        if (IsVisible)
            Hide();
    }

    private int ClampPhysX(int physX) =>
        (int)Math.Clamp(physX, _monitorPhysBounds.Left, _monitorPhysBounds.Right);

    private int ClampPhysY(int physY) =>
        (int)Math.Clamp(physY, _monitorPhysBounds.Top, _monitorPhysBounds.Bottom);

    private void UpdateGeometry(int curPhysX, int curPhysY)
    {
        int clampedX = ClampPhysX(curPhysX);
        int clampedY = ClampPhysY(curPhysY);

        int physLeft = Math.Min(_startPhysX, clampedX);
        int physTop = Math.Min(_startPhysY, clampedY);
        int physW = Math.Abs(clampedX - _startPhysX);
        int physH = Math.Abs(clampedY - _startPhysY);

        double dipLeft = (physLeft - _monitorPhysBounds.Left) / _scaleX;
        double dipTop = (physTop - _monitorPhysBounds.Top) / _scaleY;
        double dipW = physW / _scaleX;
        double dipH = physH / _scaleY;

        double monDipW = _monitorPhysBounds.Width / _scaleX;
        double monDipH = _monitorPhysBounds.Height / _scaleY;

        double clampedDipLeft = Math.Clamp(dipLeft, 0, monDipW);
        double clampedDipTop = Math.Clamp(dipTop, 0, monDipH);
        double clampedDipW = Math.Clamp(dipW, 0, Math.Max(0, monDipW - clampedDipLeft));
        double clampedDipH = Math.Clamp(dipH, 0, Math.Max(0, monDipH - clampedDipTop));

        Canvas.SetLeft(TopDimRect, 0);
        Canvas.SetTop(TopDimRect, 0);
        TopDimRect.Width = Math.Max(0, monDipW);
        TopDimRect.Height = Math.Max(0, clampedDipTop);

        double bottomTop = clampedDipTop + clampedDipH;
        Canvas.SetLeft(BottomDimRect, 0);
        Canvas.SetTop(BottomDimRect, bottomTop);
        BottomDimRect.Width = Math.Max(0, monDipW);
        BottomDimRect.Height = Math.Max(0, monDipH - bottomTop);

        Canvas.SetLeft(LeftDimRect, 0);
        Canvas.SetTop(LeftDimRect, clampedDipTop);
        LeftDimRect.Width = Math.Max(0, clampedDipLeft);
        LeftDimRect.Height = Math.Max(0, clampedDipH);

        double rightLeft = clampedDipLeft + clampedDipW;
        Canvas.SetLeft(RightDimRect, rightLeft);
        Canvas.SetTop(RightDimRect, clampedDipTop);
        RightDimRect.Width = Math.Max(0, monDipW - rightLeft);
        RightDimRect.Height = Math.Max(0, clampedDipH);

        Canvas.SetLeft(SelectionBorder, dipLeft);
        Canvas.SetTop(SelectionBorder, dipTop);
        SelectionBorder.Width = Math.Max(0, dipW);
        SelectionBorder.Height = Math.Max(0, dipH);

        SizeText.Text = $"{physW} × {physH}";
        BadgeBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double badgeW = BadgeBorder.DesiredSize.Width;
        double badgeH = BadgeBorder.DesiredSize.Height;

        double badgeX = Math.Clamp(dipLeft, 4, Math.Max(4, monDipW - badgeW - 4));
        double badgeY = dipTop + dipH + 6;
        if (badgeY + badgeH > monDipH - 4)
            badgeY = Math.Max(4, dipTop - badgeH - 6);

        Canvas.SetLeft(BadgeBorder, badgeX);
        Canvas.SetTop(BadgeBorder, badgeY);
    }
}
