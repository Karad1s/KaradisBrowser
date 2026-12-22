using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Interop;

namespace Kar
{
    public class DevToolsHost : HwndHost
    {

        private const int WS_CHILD = 0x40000000;
        private const int WS_VISIBLE = 0x10000000;
        private const int WS_CLIPCHILDREN = 0x02000000;
        private const int WS_CLIPSIBLINGS = 0x04000000;
        private const int WS_TABSTOP = 0x00010000;
        private const int SS_BLACKRECT = 0x00000004;

        private const int SWP_NOZORDER = 0x0004;
        private const uint SWP_NOACTIVATE = 0x0010;
        private const uint SWP_SHOWWINDOW = 0x0040;

        private IntPtr _handle = IntPtr.Zero;

        public IntPtr HostHandle => _handle;
        public int WidthInPixels => ToPixels(ActualWidth, VisualTreeHelper.GetDpi(this).DpiScaleX);
        public int HeightInPixels => ToPixels(ActualHeight, VisualTreeHelper.GetDpi(this).DpiScaleY);

        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            if(hwndParent.Handle == IntPtr.Zero)
            {
                throw new InvalidOperationException(
                    "DevToolsHost: HWND равен нулю");
            }
            IntPtr moduleHandle = GetModuleHandle(null);

            _handle = CreateWindowEx(
        0,
        "STATIC",
        "",
        WS_CHILD |
        WS_VISIBLE |
        WS_CLIPCHILDREN |
        WS_CLIPSIBLINGS |
        WS_TABSTOP |
        SS_BLACKRECT,
        0,
        0,
        1,
        1,
        hwndParent.Handle,
        IntPtr.Zero,
        moduleHandle,
        IntPtr.Zero);

            if(_handle == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();

                throw new InvalidOperationException(
                    $"DEvToolsHost:CreateWindowEx завершился ошибкой. Win32 error:{error}");
            }

            return new HandleRef(this, _handle);
        }

        protected override void DestroyWindowCore(HandleRef hwnd)
        {
            if (hwnd.Handle != IntPtr.Zero)
            {
                DestroyWindow(hwnd.Handle);
            }
            _handle = IntPtr.Zero;
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            ResizeDevTools();
        }
        public void ResizeDevTools()
        {
            if (_handle == IntPtr.Zero) return;
            int width = WidthInPixels;
            int height = HeightInPixels;

            IntPtr child = FindWindowEx(_handle, IntPtr.Zero, null, null);
            while (child != IntPtr.Zero)
            {
                SetWindowPos(child, IntPtr.Zero, 0, 0, width, height,
                    SWP_NOZORDER | SWP_NOACTIVATE | SWP_SHOWWINDOW);
                child = FindWindowEx(_handle, child, null, null);
            }
        }

        private static int ToPixels(double dips, double scale) =>
            Math.Max(1, (int)Math.Ceiling(dips * scale));

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string? lpModuleName);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr CreateWindowEx(
            int exStyle, string className, string windowName,
            int style, int x, int y, int width, int height,
            IntPtr parentHandle, IntPtr menuHandle,
            IntPtr instanceHandle, IntPtr param
            );

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindWindowEx(
            IntPtr parentHandle,
            IntPtr childAfter,
            string? className,
            string? windowName);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(
            IntPtr hwnd, IntPtr insertAfter, int x, int y, int width, int height, uint flags);
    }
}
