using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace daydaystart
{
    /// <summary>
    /// 诊断快照：把“当时到底什么状态”落盘到 %APPDATA%\daydaystart\diag\。
    /// 用于出问题时回溯——尤其是“判定未连接但实际连着”这种只看日志无法定位的情况。
    /// </summary>
    public static class Diag
    {
        public static string Dir => Path.Combine(new AppConfig().ConfigDir, "diag");

        /// <summary>写一份诊断快照，返回文件路径（失败返回 null，不抛异常）。</summary>
        public static string Dump(AppConfig cfg, string tag)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string file = Path.Combine(Dir, $"{DateTime.Now:yyyy-MM-dd_HHmmss}_{tag}.txt");
                File.WriteAllText(file, Build(cfg, tag));
                return file;
            }
            catch { return null; }
        }

        public static string Build(AppConfig cfg, string tag)
        {
            var sb = new StringBuilder();
            var now = DateTime.Now;
            var utc = now.ToUniversalTime();
            sb.AppendLine($"==== {tag} @ 本地 {now:yyyy-MM-dd HH:mm:ss} | UTC {utc:yyyy-MM-dd HH:mm:ss}Z | 北京 {(utc + TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm:ss}");

            // ---- WLAN 原始输出 + 解析结果 ----
            try
            {
                var st = WifiCtl.GetStatus();
                sb.AppendLine("---- WLAN (WifiCtl.GetStatus) ----");
                sb.AppendLine($"Connected={st.Connected} | State=“{st.State}” | Ssid=“{st.Ssid}” | Iface=“{st.InterfaceName}”");
                sb.AppendLine("---- netsh wlan show interfaces (raw) ----");
                sb.AppendLine(st.Raw ?? "(空)");
            }
            catch (Exception ex) { sb.AppendLine("WLAN 读取异常：" + ex.Message); }

            // ---- 网络接口 ----
            try
            {
                sb.AppendLine("---- NetworkInterfaces ----");
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    string ipv4 = "", gw = "";
                    try
                    {
                        var p = ni.GetIPProperties();
                        var a = p.UnicastAddresses.FirstOrDefault(x => x.Address.AddressFamily == AddressFamily.InterNetwork);
                        if (a != null) ipv4 = a.Address.ToString();
                        var g = p.GatewayAddresses.FirstOrDefault(x => x.Address.AddressFamily == AddressFamily.InterNetwork);
                        if (g != null) gw = g.Address.ToString();
                    }
                    catch { }
                    sb.AppendLine($"{ni.Name} | {ni.NetworkInterfaceType} | {ni.OperationalStatus} | IPv4={ipv4} | GW={gw} | {ni.Description}");
                }
            }
            catch (Exception ex) { sb.AppendLine("接口枚举异常：" + ex.Message); }

            // ---- 相关进程 ----
            try
            {
                sb.AppendLine("---- 进程 ----");
                foreach (var name in new[] { "daydaystart", "DrMain", "DrClient", "DrUpdate", "DrTray", "msedge" })
                {
                    var ps = Process.GetProcessesByName(name);
                    sb.AppendLine($"{name}: {(ps.Length == 0 ? "未运行" : string.Join(",", ps.Select(p => p.Id)))}");
                }
            }
            catch (Exception ex) { sb.AppendLine("进程枚举异常：" + ex.Message); }

            // ---- 认证客户端窗口标题（可捕捉「本时段禁止上网」这类弹窗）----
            try
            {
                sb.AppendLine("---- 认证客户端窗口 ----");
                sb.AppendLine(DrWindowTitles());
            }
            catch (Exception ex) { sb.AppendLine("窗口枚举异常：" + ex.Message); }

            // ---- 在线探测 ----
            try
            {
                bool online = PortalProbe.CheckOnline(cfg.VerifyUrl, out string detail);
                sb.AppendLine($"---- CheckOnline={online} | {detail}");
            }
            catch (Exception ex) { sb.AppendLine("CheckOnline 异常：" + ex.Message); }

            return sb.ToString();
        }

        // ---------- 枚举 Dr* 进程的顶层窗口标题 ----------
        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder sb, int n);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder sb, int n);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);

        public static string DrWindowTitles()
        {
            var pids = new HashSet<uint>();
            foreach (var n in new[] { "DrMain", "DrClient", "DrUpdate" })
                foreach (var p in Process.GetProcessesByName(n))
                    try { pids.Add((uint)p.Id); } catch { }
            if (pids.Count == 0) return "(Dr 进程未运行)";

            var lines = new List<string>();
            EnumWindows((h, l) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (!pids.Contains(pid)) return true;
                if (!IsWindowVisible(h)) return true;
                var t = new StringBuilder(256); GetWindowText(h, t, t.Capacity);
                var c = new StringBuilder(128); GetClassName(h, c, c.Capacity);
                lines.Add($"pid={pid} class={c} title=“{t}”");
                return true;
            }, IntPtr.Zero);
            return lines.Count == 0 ? "(无可见窗口)" : string.Join("\n", lines);
        }
    }
}
