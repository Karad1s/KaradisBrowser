using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace Kar
{
    public class DevToolsHost : HwndHost
    {

        private const int WS_CHILD = 0x40000000;
        private const int WS_VISIBLE = 0x10000000;
        private const int WS_CLIPCHILDREN = 0x02000000;
        private const int WS_CLIPSIBLINGS = 0x04000000;

        private IntPtr _handle = IntPtr.Zero;

        public IntPtr HostHandle => _handle;

        protected override HandleRef BuildWindowCore(HandleRef hwndParent)
        {
            _handle = CreateWindowEx(
        0,
        "STATIC",
        "",
        WS_CHILD |
        WS_VISIBLE |
        WS_CLIPCHILDREN |
        WS_CLIPSIBLINGS,
        0,
        0,
        1,
        1,
        hwndParent.Handle,
        IntPtr.Zero,
        IntPtr.Zero,
        IntPtr.Zero);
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

    }
}
