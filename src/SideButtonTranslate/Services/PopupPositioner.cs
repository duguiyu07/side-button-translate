using System.Windows;

namespace SideButtonTranslate.Services;

internal readonly record struct PopupPlacement(
    double WindowLeft,
    double WindowTop,
    double VisibleLeft,
    double VisibleTop,
    bool PlacedAbove);

internal static class PopupPositioner
{
    public static PopupPlacement CalculatePlacement(
        Rect? selectionDip,
        Point cursorDip,
        Size popupVisibleSize,
        Rect monitorWorkAreaDip,
        double gap = 10.0,
        double shadowMargin = 10.0)
    {
        Rect avoidRect = selectionDip.HasValue && selectionDip.Value.Width > 0 && selectionDip.Value.Height > 0
            ? selectionDip.Value
            : new Rect(cursorDip.X - 1, cursorDip.Y - 12, 2, 24);

        double w = popupVisibleSize.Width;
        double h = popupVisibleSize.Height;

        double minX = monitorWorkAreaDip.Left + 4;
        double maxX = Math.Max(minX, monitorWorkAreaDip.Right - w - 4);
        double minY = monitorWorkAreaDip.Top + 4;
        double maxY = Math.Max(minY, monitorWorkAreaDip.Bottom - h - 4);

        double alignedX = Math.Clamp(avoidRect.Left, minX, maxX);

        // 1. Prefer directly below the selection
        double belowY = avoidRect.Bottom + gap;
        if (belowY + h <= monitorWorkAreaDip.Bottom - 4)
        {
            return new PopupPlacement(
                alignedX - shadowMargin,
                belowY - shadowMargin,
                alignedX,
                belowY,
                PlacedAbove: false);
        }

        // 2. Flip above the selection if bottom lacks room
        double aboveY = avoidRect.Top - gap - h;
        if (aboveY >= monitorWorkAreaDip.Top + 4)
        {
            return new PopupPlacement(
                alignedX - shadowMargin,
                aboveY - shadowMargin,
                alignedX,
                aboveY,
                PlacedAbove: true);
        }

        // 3. Tall selection fallback: place to the right or left
        double rightX = avoidRect.Right + gap;
        double clampedY = Math.Clamp(avoidRect.Top, minY, maxY);
        if (rightX + w <= monitorWorkAreaDip.Right - 4)
        {
            return new PopupPlacement(
                rightX - shadowMargin,
                clampedY - shadowMargin,
                rightX,
                clampedY,
                PlacedAbove: false);
        }

        double leftX = avoidRect.Left - gap - w;
        if (leftX >= monitorWorkAreaDip.Left + 4)
        {
            return new PopupPlacement(
                leftX - shadowMargin,
                clampedY - shadowMargin,
                leftX,
                clampedY,
                PlacedAbove: false);
        }

        // 4. Final screen-edge clamp
        double finalY = Math.Clamp(belowY, minY, maxY);
        return new PopupPlacement(
            alignedX - shadowMargin,
            finalY - shadowMargin,
            alignedX,
            finalY,
            PlacedAbove: false);
    }
}
