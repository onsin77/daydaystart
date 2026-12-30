using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;

namespace daydaystart
{
    /// <summary>
    /// 有线网（以太网）状态探测 + 学校 Dr.COM 认证客户端管理。
    /// 有线模式的两个能力：等以太网就绪（Up + 有 IPv4 + 非 169.254），
    /// 未在线时确保 DrClient.exe 在跑并等待它自动登录上线。
    /// </summary>
    public static class WiredCtl
    {
        public class EthInfo
        {
            public string Name = "";
            public bool Up;
            public string IPv4 = "";
            public string Gateway = "";

            /// <summary>已连接且拿到可用 IPv4（169.254.x 是 DHCP 失败的 APIPA，不算）。</summary>
            public bool Ready => Up && !string.IsNullOrEmpty(IPv4) && !IPv4.StartsWith("169.254.");

            public override string ToString() =>
                $"{Name}（{(Up ? "已连接" : "未连接")}，IPv4={(string.IsNullOrEmpty(IPv4) ? "无" : IPv4)}，" +
                $"网关={(string.IsNullOrEmpty(Gateway) ? "无" : Gateway)}）";
        }

        private static bool IsVirtual(string desc)
        {
            string d = (desc ?? "").ToLowerInvariant();
            return d.Contains("virtual") || d.Contains("hyper-v") || d.Contains("vmware") ||
                   d.Contains("vbox") || d.Contains("virtualbox") || d.Contains("wintun") ||
                   d.Contains("mihomo") || d.Contains("tap-") || d.Contains("bluetooth") ||
                   d.Contains("loopback") || d.Contains("wan miniport");
        }

        /// <summary>找物理以太网卡（排除虚拟网卡）；优先取 Up 的那块。</summary>
        public static EthInfo GetStatus()
        {
            var info = new EthInfo();
            NetworkInterface best = null;
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.NetworkInterfaceType != NetworkInterfaceType.Ethernet &&
                    n.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet) continue;
                if (IsVirtual(n.Description)) continue;
                if (n.OperationalStatus == OperationalStatus.Up) { best = n; break; }
                best ??= n;
            }
            if (best == null) return info;

            info.Name = best.Name;
            info.Up = best.OperationalStatus == OperationalStatus.Up;
            try
            {
                var p = best.GetIPProperties();
                var v4 = p.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (v4 != null) info.IPv4 = v4.Address.ToString();
                var gw = p.GatewayAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                if (gw != null) info.Gateway = gw.Address.ToString();
            }
            catch { }
            return info;
        }

        public static string Describe() => GetStatus().ToString();

        /// <summary>等待以太网就绪（轮询，每秒一次）。</summary>
        public static bool WaitReady(int timeoutSeconds, Action<string> log = null, Action onTick = null)
        {
            var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            EthInfo last = null;
            while (DateTime.UtcNow < deadline)
            {
                onTick?.Invoke();
                var e = GetStatus();
                if (e.Ready)
                {
                    log?.Invoke($"以太网 {e.Name} 已就绪（IPv4={e.IPv4}，网关={e.Gateway}）");
                    return true;
                }
                if (last == null || last.Up != e.Up || last.IPv4 != e.IPv4)
                {
                    log?.Invoke($"等待以太网：{e}");
                    last = e;
                }
                Thread.Sleep(1000);
            }
            return false;
        }

        /// <summary>
        /// 定位 Dr.COM 客户端启动器。
        /// 关键：必须启动 DrMain.exe —— 直接启动 DrClient.exe 会立刻退出（实测）。
        /// 配置里写 DrClient.exe 或 DrMain.exe 都可以，这里统一归一成同目录的 DrMain.exe。
        /// </summary>
        public static string FindDrClient(string configured)
        {
            var candidates = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrWhiteSpace(configured)) candidates.Add(configured);
            candidates.Add(@"C:\Drcom\DrUpdateClient\DrMain.exe");
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Drcom\DrUpdateClient\DrMain.exe"));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Drcom\DrUpdateClient\DrMain.exe"));
            foreach (var c in candidates)
            {
                if (string.IsNullOrWhiteSpace(c)) continue;
                string dir = Path.GetDirectoryName(c) ?? "";
                string main = Path.Combine(dir, "DrMain.exe");
                if (File.Exists(main)) return main;   // 同目录优先主程序
                if (File.Exists(c)) return c;
            }
            try
            {
                var p = Process.GetProcessesByName("DrMain").Concat(Process.GetProcessesByName("DrClient")).FirstOrDefault();
                if (p != null) return p.MainModule.FileName;
            }
            catch { }
            return null;
        }

        /// <summary>当前进程是否具备管理员权限。</summary>
        public static bool IsAdministrator()
        {
            try
            {
                var id = System.Security.Principal.WindowsIdentity.GetCurrent();
                return new System.Security.Principal.WindowsPrincipal(id)
                    .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }

        private static bool IsDrRunning()
            => Process.GetProcessesByName("DrMain").Any() || Process.GetProcessesByName("DrClient").Any();

        /// <summary>
        /// 有线认证：已在线直接返回；否则启动 Dr.COM 客户端（DrMain.exe）并轮询等待上线。
        /// 注意：DrMain/DrClient 的清单是 requireAdministrator（普通权限下会弹 UAC）；
        /// 且必须用 DrMain.exe 启动（DrClient.exe 单独启动会立刻退出）。
        /// </summary>
        public static bool EnsureOnline(AppConfig cfg, DateTime deadlineUtc, Action<string> log = null, Action onTick = null)
        {
            log?.Invoke("检查是否已在线…");
            if (PortalProbe.CheckOnline(cfg.VerifyUrl, out string detail))
            {
                log?.Invoke("已在线：" + detail);
                return true;
            }

            string exe = FindDrClient(cfg.DrClientPath);
            if (exe == null)
            {
                log?.Invoke("未找到 Dr.COM 认证客户端（DrMain.exe），无法自动认证（可在配置 DrClientPath 中指定路径）");
                return false;
            }

            if (!IsDrRunning())
            {
                log?.Invoke("启动认证客户端：" + exe +
                    (IsAdministrator() ? "（当前为管理员权限）" : "（当前为普通权限，客户端需管理员：本机 UAC 若会弹窗需点确认）"));
                try
                {
                    Process.Start(new ProcessStartInfo(exe)
                    {
                        UseShellExecute = true,
                        WorkingDirectory = Path.GetDirectoryName(exe) ?? ""
                    });
                }
                catch (Exception ex)
                {
                    log?.Invoke("启动认证客户端失败：" + ex.Message);
                    return false;
                }

                // 等待 DrMain/DrClient 进程真的出现
                bool started = false;
                for (int i = 0; i < 12; i++)
                {
                    Thread.Sleep(500);
                    if (IsDrRunning()) { started = true; break; }
                }
                if (!started)
                {
                    log?.Invoke("认证客户端未能启动：DrMain/DrClient 需要管理员权限（若弹出了 UAC 确认框需点“是”）。" +
                        "请以管理员身份运行 daydaystart，或把计划任务设为“使用最高权限运行”");
                    return false;
                }
                log?.Invoke("认证客户端已启动");
            }
            else
            {
                log?.Invoke("认证客户端已在运行，等待其自动登录…");
            }

            DateTime nextTip = DateTime.MinValue;
            while (DateTime.UtcNow < deadlineUtc)
            {
                onTick?.Invoke();
                Thread.Sleep(3000);
                if (PortalProbe.CheckOnline(cfg.VerifyUrl, out detail))
                {
                    log?.Invoke("已上线：" + detail);
                    return true;
                }
                if (DateTime.UtcNow >= nextTip)
                {
                    nextTip = DateTime.UtcNow.AddSeconds(15);
                    log?.Invoke("仍在等待认证客户端完成登录…（客户端需勾选“自动登录/记住密码”，或在客户端里手动点登录）");
                }
            }
            return false;
        }
    }
}
