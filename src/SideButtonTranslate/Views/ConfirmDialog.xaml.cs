using System.Windows;
using System.Windows.Interop;
using SideButtonTranslate.Native;

namespace SideButtonTranslate.Views;

public partial class ConfirmDialog : Window
{
    private ConfirmDialog(string title, string message, string yesText, string noText, bool isDark)
    {
        InitializeComponent();
        Title = title;
        MessageTextBlock.Text = message;
        YesButton.Content = yesText;
        NoButton.Content = noText;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
                Win32Methods.SetWindowImmersiveDarkMode(hwnd, isDark);
        };
    }

    public static bool Show(
        Window owner,
        string title,
        string message,
        string yesText,
        string noText,
        bool isDark)
    {
        var dialog = new ConfirmDialog(title, message, yesText, noText, isDark)
        {
            Owner = owner
        };
        return dialog.ShowDialog() == true;
    }

    private void YesButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private void NoButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }
}
