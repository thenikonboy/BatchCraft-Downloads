using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace BatchCraft.App.Services;

/// <summary>
/// ปรับแต่งขอบหน้าต่างและ Title Bar ของ Windows 10/11 (DWM) ให้กลมกลืนกับธีมทั้ง 8 สไตล์อัตโนมัติ
/// </summary>
public static class WindowChromeHelper
{
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public static void AttachAndApply(Window window, AppTheme theme)
    {
        if (new WindowInteropHelper(window).Handle != IntPtr.Zero)
        {
            Apply(window, theme);
        }
        else
        {
            window.SourceInitialized += (_, _) => Apply(window, theme);
        }
    }

    public static void Apply(Window window, AppTheme theme)
    {
        try
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) return;
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;

            var dark = theme.IsDark ? 1 : 0;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            var round = DWMWCP_ROUND;
            _ = DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

            var captionColor = ToColorRef(ThemeService.ParseColor(theme.Window));
            var textColor = ToColorRef(ThemeService.ParseColor(theme.Text));
            var borderColor = ToColorRef(ThemeService.ParseColor(theme.Border));

            _ = DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DWMWA_TEXT_COLOR, ref textColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref borderColor, sizeof(int));
        }
        catch
        {
            // Ignore on older OS builds where specific DWM attributes are unsupported
        }
    }

    private static int ToColorRef(System.Windows.Media.Color c) => c.R | (c.G << 8) | (c.B << 16);
}
