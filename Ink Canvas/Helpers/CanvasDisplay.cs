using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Forms;
using System.Windows.Interop;

namespace Ink_Canvas.Helpers
{
    internal static class CanvasDisplay
    {
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y,
            int width, int height, uint flags);

        internal static Screen Current(Window window) =>
            Screen.FromHandle(new WindowInteropHelper(window).Handle);

        internal static Screen Target(bool preferSecondary)
        {
            if (preferSecondary)
            {
                foreach (var screen in Screen.AllScreens)
                    if (!screen.Primary) return screen;
            }
            return Screen.PrimaryScreen;
        }

        // 使用物理像素跨屏定位，不能用某一块屏的 DPI 换算整个虚拟桌面。
        internal static void MaximizeOn(Window window, Screen screen)
        {
            if (screen == null) return;
            var bounds = screen.Bounds;
            window.WindowState = WindowState.Normal;
            if (!SetWindowPos(new WindowInteropHelper(window).Handle, IntPtr.Zero,
                bounds.Left, bounds.Top, bounds.Width, bounds.Height, SWP_NOACTIVATE | SWP_NOZORDER))
                LogHelper.WriteLogToFile("画板定位失败 " + Marshal.GetLastWin32Error(), LogHelper.LogType.Warning);
            window.WindowState = WindowState.Maximized;
        }

        internal static System.Drawing.Rectangle ToScreenPixels(Window window, Rect selection)
        {
            var start = window.PointToScreen(selection.TopLeft);
            var end = window.PointToScreen(selection.BottomRight);
            var pixels = System.Drawing.Rectangle.FromLTRB((int)Math.Round(start.X), (int)Math.Round(start.Y),
                (int)Math.Round(end.X), (int)Math.Round(end.Y));
            return System.Drawing.Rectangle.Intersect(pixels, Current(window).Bounds);
        }

        internal static void CenterOn(Window window, Screen screen)
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            var area = screen.WorkingArea;
            // 第一次移入目标屏后，WPF 才能获取该屏的实际缩放。
            for (int pass = 0; pass < 2; pass++)
            {
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
                int width = Math.Min(area.Width, (int)Math.Round(window.Width * dpi.DpiScaleX));
                int height = Math.Min(area.Height, (int)Math.Round(window.Height * dpi.DpiScaleY));
                SetWindowPos(hwnd, IntPtr.Zero, area.Left + (area.Width - width) / 2,
                    area.Top + (area.Height - height) / 2, width, height, SWP_NOACTIVATE | SWP_NOZORDER);
            }
        }
    }
}
