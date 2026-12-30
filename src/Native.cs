using System;
using System.ComponentModel;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace daydaystart
{
    /// <summary>Win32 互操作：代理刷新通知、深色标题栏、DPAPI、窗口截图、模拟回车。</summary>
    internal static class Native
    {
        // ---------- wininet：让系统立即感知代理设置变化 ----------
        [DllImport("wininet.dll", SetLastError = true)]
        private static extern bool InternetSetOption(IntPtr hInternet, int dwOption, IntPtr lpBuffer, int dwBufferLength);

        private const int INTERNET_OPTION_SETTINGS_CHANGED = 39;
        private const int INTERNET_OPTION_REFRESH = 37;

        public static void NotifyProxyChanged()
        {
            InternetSetOption(IntPtr.Zero, INTERNET_OPTION_SETTINGS_CHANGED, IntPtr.Zero, 0);
            InternetSetOption(IntPtr.Zero, INTERNET_OPTION_REFRESH, IntPtr.Zero, 0);
        }

        // ---------- DWM 深色标题栏 ----------
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        public static void EnableDarkTitleBar(IWin32Window window)
        {
            foreach (int attr in new[] { 20, 19 }) // DWMWA_USE_IMMERSIVE_DARK_MODE（20，旧版本 19）
            {
                int on = 1;
                if (DwmSetWindowAttribute(window.Handle, attr, ref on, 4) == 0) break;
            }
        }

        // ---------- DPAPI（加密存储密码） ----------
        [StructLayout(LayoutKind.Sequential)]
        private struct DATA_BLOB
        {
            public int cbData;
            public IntPtr pbData;
        }

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string szDataDescr,
            IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

        [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, StringBuilder ppszDataDescr,
            IntPtr pOptionalEntropy, IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);

        private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

        public static string ProtectString(string plain)
        {
            if (string.IsNullOrEmpty(plain)) return "";
            byte[] bytes = Encoding.UTF8.GetBytes(plain);
            var pin = new DATA_BLOB { cbData = bytes.Length, pbData = Marshal.AllocHGlobal(bytes.Length) };
            Marshal.Copy(bytes, 0, pin.pbData, bytes.Length);
            try
            {
                if (!CryptProtectData(ref pin, "daydaystart", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        CRYPTPROTECT_UI_FORBIDDEN, out var pout))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI 加密失败");
                try
                {
                    byte[] ob = new byte[pout.cbData];
                    Marshal.Copy(pout.pbData, ob, 0, pout.cbData);
                    return Convert.ToBase64String(ob);
                }
                finally { Marshal.FreeHGlobal(pout.pbData); }
            }
            finally { Marshal.FreeHGlobal(pin.pbData); }
        }

        public static string UnprotectString(string enc)
        {
            if (string.IsNullOrEmpty(enc)) return "";
            byte[] bytes = Convert.FromBase64String(enc);
            var pin = new DATA_BLOB { cbData = bytes.Length, pbData = Marshal.AllocHGlobal(bytes.Length) };
            Marshal.Copy(bytes, 0, pin.pbData, bytes.Length);
            try
            {
                if (!CryptUnprotectData(ref pin, null, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                        CRYPTPROTECT_UI_FORBIDDEN, out var pout))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "DPAPI 解密失败");
                try
                {
                    byte[] ob = new byte[pout.cbData];
                    Marshal.Copy(pout.pbData, ob, 0, pout.cbData);
                    return Encoding.UTF8.GetString(ob);
                }
                finally { Marshal.FreeHGlobal(pout.pbData); }
            }
            finally { Marshal.FreeHGlobal(pin.pbData); }
        }

        // ---------- PrintWindow（离屏截图，用于 --ui-shot 自检） ----------
        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hWnd, IntPtr hdcBlt, uint nFlags);

        public static Bitmap CaptureWindow(IWin32Window window)
        {
            var form = (Form)window;
            var bmp = new Bitmap(form.Width, form.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                try { PrintWindow(form.Handle, hdc, 2 /* PW_RENDERFULLCONTENT */); }
                finally { g.ReleaseHdc(hdc); }
            }
            return bmp;
        }

        // ---------- SendInput：向认证页提交回车（无需消息泵） ----------
        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public KEYBDINPUT ki;
            public IntPtr padding;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        private const ushort VK_RETURN = 0x0D;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        public static void SendEnterKey()
        {
            var down = new INPUT { type = 1 };
            down.ki = new KEYBDINPUT { wVk = VK_RETURN, dwExtraInfo = IntPtr.Zero };
            var up = new INPUT { type = 1 };
            up.ki = new KEYBDINPUT { wVk = VK_RETURN, dwFlags = KEYEVENTF_KEYUP, dwExtraInfo = IntPtr.Zero };
            var inputs = new[] { down, up };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }

        // ---------- 鼠标坐标点击（SetFocus 失败时的兜底） ----------
        [DllImport("user32.dll")]
        private static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, IntPtr dwExtraInfo);

        private const uint MOUSEEVENTF_LEFTDOWN = 0x02;
        private const uint MOUSEEVENTF_LEFTUP = 0x04;

        public static void ClickPoint(int x, int y)
        {
            SetCursorPos(x, y);
            Thread.Sleep(80);
            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, IntPtr.Zero);
            Thread.Sleep(50);
            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, IntPtr.Zero);
        }
    }
}
