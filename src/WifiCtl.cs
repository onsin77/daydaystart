using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace daydaystart
{
    public class WlanStatus
    {
        public string InterfaceName = "";
        public bool Connected;
        public string Ssid = "";
        public string State = "";
        /// <summary>最近一次 netsh wlan show interfaces 的原始输出（诊断用）。</summary>
        public string Raw = "";
        public override string ToString() => Connected ? $"{InterfaceName} → {Ssid}" : $"{InterfaceName} → 未连接";
    }

    /// <summary>
    /// 通过 netsh 管理 WLAN（中英文输出都兼容；netsh 在中文系统输出 GBK 编码）。
    /// </summary>
    public static class WifiCtl
    {
        private static Encoding _gb;

        private static Encoding Gb
        {
            get
            {
                if (_gb == null)
                {
                    try { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); } catch { }
                    try { _gb = Encoding.GetEncoding(936); }
                    catch { _gb = Encoding.UTF8; }
                }
                return _gb;
            }
        }

        /// <summary>netsh 输出编码：应用 manifest 开启 UTF-8 代码页时输出 UTF-8，否则为系统 ANSI（GBK）。严格 UTF-8 解码失败则回退 GBK。</summary>
        private static string Decode(byte[] bytes)
        {
            try { return new UTF8Encoding(false, true).GetString(bytes); }
            catch { return Gb.GetString(bytes); }
        }

        private static string RunNetsh(string args)
        {
            var psi = new ProcessStartInfo("netsh", args)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            var outBuf = new System.IO.MemoryStream();
            var errBuf = new System.IO.MemoryStream();
            p.StandardOutput.BaseStream.CopyTo(outBuf);
            p.StandardError.BaseStream.CopyTo(errBuf);
            p.WaitForExit(20000);
            return Decode(outBuf.ToArray()) + Decode(errBuf.ToArray());
        }

        public static WlanStatus GetStatus()
        {
            var s = new WlanStatus();
            string output = RunNetsh("wlan show interfaces");
            s.Raw = output;
            foreach (var raw in output.Split('\n'))
            {
                string t = raw.TrimEnd('\r').Trim();
                var mName = Regex.Match(t, @"^(?:名称|Name)\s*[:：]\s*(.+)$");
                if (mName.Success) { s.InterfaceName = mName.Groups[1].Value.Trim(); continue; }

                var mState = Regex.Match(t, @"^(?:状态|State)\s*[:：]\s*(.+)$");
                if (mState.Success)
                {
                    s.State = mState.Groups[1].Value.Trim();
                    s.Connected = s.State.Contains("已连接") ||
                                  s.State.Contains("connected", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                // 行首 SSID（"AP BSSID" 不会被匹配到）
                var mSsid = Regex.Match(t, @"^SSID\s*[:：]\s*(.+)$");
                if (mSsid.Success) { s.Ssid = mSsid.Groups[1].Value.Trim(); continue; }
            }
            return s;
        }

        public static bool ProfileExists(string profile)
        {
            if (string.IsNullOrWhiteSpace(profile)) return false;
            string output = RunNetsh("wlan show profiles");
            return output.Split('\n').Any(l =>
            {
                var m = Regex.Match(l.Trim(), @"^(?:所有用户配置文件|All User Profile|用户配置文件)\s*[:：]\s*(.+)$");
                return m.Success &&
                       string.Equals(m.Groups[1].Value.Trim(), profile.Trim(), StringComparison.OrdinalIgnoreCase);
            });
        }

        /// <summary>某个 SSID 当前是否在空气里可见（netsh wlan show networks）。</summary>
        public static bool NetworkVisible(string ssid)
        {
            if (string.IsNullOrWhiteSpace(ssid)) return true;
            try
            {
                var ifaces = RunNetsh("wlan show interfaces");
                string ifName = "";
                var m = Regex.Match(ifaces, @"^(?:名称|Name)\s*[:：]\s*(.+)$", RegexOptions.Multiline);
                if (m.Success) ifName = m.Groups[1].Value.Trim();
                string output = string.IsNullOrEmpty(ifName)
                    ? RunNetsh("wlan show networks")
                    : RunNetsh($"wlan show networks interface=\"{ifName}\"");
                foreach (var line in output.Split('\n'))
                {
                    var ms = Regex.Match(line.Trim(), @"^SSID\s+\d+\s*[:：]\s*(.+)$");
                    if (ms.Success && string.Equals(ms.Groups[1].Value.Trim(), ssid.Trim(), StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false; // 查询失败视为不可见 → 走保守路径
        }

        public static void Disconnect(string interfaceName)
        {
            if (string.IsNullOrEmpty(interfaceName)) return;
            RunNetsh($"wlan disconnect interface=\"{interfaceName}\"");
        }

        /// <summary>
        /// 启用/禁用 WLAN 接口上的自动配置逻辑（禁用后 Windows 不再自动重连 WiFi）。
        /// 需要管理员权限：普通权限下 netsh 会返回“没有足够权限”。返回 netsh 的原始输出。
        /// </summary>
        public static string SetAutoConfig(string interfaceName, bool enabled)
        {
            if (string.IsNullOrEmpty(interfaceName)) return "";
            return RunNetsh($"wlan set autoconfig enabled={(enabled ? "yes" : "no")} interface=\"{interfaceName}\"");
        }

        public static void Connect(string profile)
        {
            RunNetsh($"wlan connect name=\"{profile}\"");
        }

        /// <summary>等待连接到指定 SSID（轮询，返回是否成功）。</summary>
        public static bool WaitForSsid(string ssid, int timeoutSeconds, Action<string> log = null)
        {
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < deadline)
            {
                var st = GetStatus();
                if (st.Connected && st.Ssid.Equals(ssid?.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    log?.Invoke($"已连接到 {st.Ssid}（{st.InterfaceName}）");
                    return true;
                }
                System.Threading.Thread.Sleep(1500);
            }
            return false;
        }
    }
}
