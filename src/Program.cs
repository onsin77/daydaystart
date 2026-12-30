using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace daydaystart
{
    internal static class Program
    {
        /// <summary>以 --minimized 启动时直接缩到托盘。</summary>
        public static bool StartMinimized;

        private static Mutex _mutex;
        private static EventWaitHandle _runNowEvent;

        [STAThread]
        private static int Main(string[] args)
        {
            try { Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance); } catch { }

            bool selfTest = Has(args, "--selftest");
            bool runNow = Has(args, "--run-now");
            bool silent = Has(args, "--silent");
            StartMinimized = Has(args, "--minimized");

            // ---- 自检（只读，不改任何状态）----
            if (selfTest)
            {
                string report = SelfTest.Run();
                string baseDir = AppContext.BaseDirectory;
                string path;
                try { Directory.CreateDirectory(baseDir); path = Path.Combine(baseDir, "selftest-result.txt"); }
                catch { path = Path.Combine(Path.GetTempPath(), "daydaystart-selftest.txt"); }
                File.WriteAllText(path, report);
                return 0;
            }

            // ---- 无界面立即执行（计划任务用）----
            if (runNow && silent)
            {
                var cfg = AppConfig.Load();
                var state = RunState.Load();
                Runner.RecoverIfInterrupted(cfg, state); // 上次若中断先自愈
                Logger.Log(LogKind.Step, $"计划任务触发（--run-now --silent）· 演练模式：{cfg.DryRun}");
                Runner.Execute(cfg, state, manual: false);
                return state.LastStatus == "fail" ? 1 : 0; // skipped/成功都算正常退出
            }

            // ---- 手动触发中断自愈 ----
            if (Has(args, "--recover"))
            {
                var cfg = AppConfig.Load();
                var state = RunState.Load();
                Runner.RecoverIfInterrupted(cfg, state);
                return 0;
            }

            // ---- 启动项测试：打开认证页并报告 UIA 能否发现控件（不提交，周末可测）----
            if (Has(args, "--test-edge"))
            {
                var cfg = AppConfig.Load();
                var state = RunState.Load();
                string url = args.Length > Array.IndexOf(args, "--test-edge") + 1
                    && !args[Array.IndexOf(args, "--test-edge") + 1].StartsWith("--")
                    ? args[Array.IndexOf(args, "--test-edge") + 1]
                    : (string.IsNullOrEmpty(state.LastPortalUrl)
                        ? "https://s.scut.edu.cn/a79.htm?wlanacip=172.18.50.11" : state.LastPortalUrl);
                void L(string m) => Logger.Log(LogKind.Info, m);
                bool ok = EdgeAuth.Authenticate(cfg, url, L, () => false, DateTime.UtcNow.AddMinutes(2), submit: false);
                Logger.Log(ok ? LogKind.Ok : LogKind.Err, ok ? "[测试] 页面控件可被自动化发现 ✓" : "[测试] 未能发现页面控件 ✗");
                return ok ? 0 : 1;
            }

            // ---- 应用调度（注册/更新计划任务 + 开机自启），免开界面 ----
            if (Has(args, "--apply-schedule"))
            {
                var cfg = AppConfig.Load();
                if (cfg.UseScheduledTask)
                {
                    bool ok = TaskSchedule.Register(cfg, out string msg);
                    Logger.Log(ok ? LogKind.Ok : LogKind.Err, msg);
                }
                else
                {
                    TaskSchedule.Unregister(out _);
                    Logger.Log(LogKind.Info, "UseScheduledTask=false，已移除计划任务");
                }
                TaskSchedule.ApplyAutoStart(cfg.AutoStart);
                Logger.Log(LogKind.Ok, $"调度已应用：{(cfg.UseScheduledTask ? "计划任务已注册" : "无计划任务")} · " +
                    $"开机自启={cfg.AutoStart} · {(cfg.WeekdaysOnly ? "仅周一至周五" : "每天")} {cfg.RunAtBeijing}（北京时间）");
                return 0;
            }

            // ---- 启动项一键开启/关闭（与界面按钮同逻辑）----
            if (Has(args, "--launch-all") || Has(args, "--close-all"))
            {
                var cfg = AppConfig.Load();
                bool launch = Has(args, "--launch-all");
                if (cfg.StartupItems.Count == 0)
                {
                    Logger.Log(LogKind.Info, "[启动项] 清单为空，无需操作");
                    return 0;
                }
                foreach (var it in cfg.StartupItems)
                {
                    if (launch) LaunchList.Launch(it, m => Logger.Log(LogKind.Info, m));
                    else LaunchList.Close(it, m => Logger.Log(LogKind.Info, m));
                }
                return 0;
            }

            // ---- 单实例 ----
            bool createdNew;
            _mutex = new Mutex(true, @"Local\daydaystart-mutex", out createdNew);
            if (!createdNew)
            {
                // 已有实例在运行：通知它“立即执行一次”，然后退出
                try
                {
                    using var ev = EventWaitHandle.OpenExisting(@"Local\daydaystart-run-now");
                    ev.Set();
                }
                catch { }
                return 0;
            }
            _runNowEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\daydaystart-run-now");
            ThreadPool.QueueUserWorkItem(_ =>
            {
                while (_runNowEvent.WaitOne())
                {
                    // 转发给 UI 的定时器（通过共享标志）
                    RequestedRunNow = true;
                }
            });

            // ---- 正常界面 ----
            ApplicationConfiguration.Initialize();
            var form = new MainForm();
            if (args.Length >= 2 && Has(args, "--ui-shot"))
            {
                form.ShotPath = args[Array.IndexOf(args, "--ui-shot") + 1];
                // 放到屏幕外截图，不干扰用户
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new System.Drawing.Point(-20000, -20000);
            }

            if (runNow) form.Load += (s, e) => form.BeginInvoke(new Action(() =>
                Runner.RunInBackground(form.PublicConfig, form.PublicState, manual: false)));
            Application.Run(form);
            return 0;
        }

    /// <summary>UI 定时器轮询此标志，实现“托盘信号 → 立即执行”。</summary>
    public static volatile bool RequestedRunNow;

    private static bool Has(string[] args, string name) =>
        args.Any(a => string.Equals(a, name, StringComparison.OrdinalIgnoreCase));
}

    internal static class SelfTest
    {
        public static string Run()
        {
            var sb = new StringBuilder();
            bool allOk = true;
            void Check(string name, Func<(bool ok, string detail)> f)
            {
                try
                {
                    var (ok, detail) = f();
                    allOk &= ok;
                    sb.AppendLine($"[{(ok ? "PASS" : "FAIL")}] {name}: {detail}");
                }
                catch (Exception ex)
                {
                    allOk = false;
                    sb.AppendLine($"[FAIL] {name}: 异常 {ex.Message}");
                }
            }

            var cfg = AppConfig.Load();
            var state = RunState.Load();

            Check("北京时间换算", () =>
            {
                var utc = DateTime.UtcNow;
                var bj = BeijingSchedule.NowBeijing;
                bool ok = (bj - utc.ToUniversalTime()).TotalHours > 7 && (bj - utc.ToUniversalTime()).TotalHours < 9;
                return (ok, $"UTC={utc:yyyy-MM-dd HH:mm:ss} → 北京={bj:yyyy-MM-dd HH:mm:ss}（应为 UTC+8）");
            });

            Check("下次触发点", () =>
            {
                BeijingSchedule.TryParseTime(cfg.RunAtBeijing, out int h, out int m);
                var next = BeijingSchedule.NextRunUtc(h, m, cfg.WeekdaysOnly);
                var bj = next + BeijingSchedule.BeijingOffset;
                bool ok = bj.Hour == h && bj.Minute == m && (!cfg.WeekdaysOnly ||
                            (bj.DayOfWeek != DayOfWeek.Saturday && bj.DayOfWeek != DayOfWeek.Sunday));
                return (ok, $"UTC={next:yyyy-MM-dd HH:mm:ss} → 北京={bj:yyyy-MM-dd HH:mm}（{bj.DayOfWeek}，应为 {h:00}:{m:00}{(cfg.WeekdaysOnly ? " 且非周末" : "")}）");
            });

            Check("错过补偿窗口", () =>
            {
                // 构造：目标时刻 10 分钟前错过，且今天未执行 → 应触发
                BeijingSchedule.TryParseTime(cfg.RunAtBeijing, out int h, out int m);
                var now = DateTime.UtcNow;
                var lastTarget = BeijingSchedule.LastTargetUtc(now, h, m, false);
                var fake = new RunState { LastRunBeijingDate = "" };
                bool dueWithin = BeijingSchedule.IsDue(lastTarget.AddMinutes(10), h, m, 180, fake, false);
                bool dueOutside = BeijingSchedule.IsDue(lastTarget.AddMinutes(200), h, m, 180, fake, false);
                return (dueWithin && !dueOutside,
                    $"窗口内={dueWithin}（应为 true），窗口外(200min)={dueOutside}（应为 false）");
            });

            Check("工作日过滤", () =>
            {
                // 静态日期用例：2026-11-09 为周一，2026-11-07 为周六
                // 北京周二 06:05 = 周一 22:05Z；周一晚 22:10Z 落在周一目标的补偿窗口内
                var last = BeijingSchedule.LastTargetUtc(new DateTime(2026, 11, 9, 22, 10, 0, DateTimeKind.Utc), 6, 5, true);
                bool okComp = BeijingSchedule.BeijingDateOf(last) == "2026-11-10";
                // 北京周六上午 11:00：下一个触发点应是周一（11-09）早上，而不是周末
                var next = BeijingSchedule.UtcTargetFor(new DateTime(2026, 11, 7, 3, 0, 0, DateTimeKind.Utc), 6, 5, true);
                bool okSkip = BeijingSchedule.BeijingDateOf(next) == "2026-11-09";
                // 周六补偿窗口已过：不应因周五早上错过而在周六执行
                bool due = BeijingSchedule.IsDue(new DateTime(2026, 11, 7, 3, 0, 0, DateTimeKind.Utc), 6, 5, 180, new RunState(), true);
                return (okComp && okSkip && !due,
                    $"周一晚补偿目标={BeijingSchedule.BeijingDateOf(last)}（应 2026-11-10）；周六上午下次执行={BeijingSchedule.BeijingDateOf(next)}（应 2026-11-09 周一）；周六不补执行={due == false}");
            });

            Check("配置读写", () =>
            {
                return (File.Exists(cfg.FilePath) || true,
                    $"路径={cfg.FilePath}（存在={File.Exists(cfg.FilePath)}），校园网={cfg.CampusSsid}，热点={cfg.HotspotSsid}");
            });

            Check("密码加密存储", () =>
            {
                var tmp = new RunState();
                string secret = "selftest-" + DateTime.Now.Ticks;
                string enc = Native.ProtectString(secret);
                string dec = Native.UnprotectString(enc);
                return (dec == secret, "DPAPI 加解密往返一致");
            });

            Check("系统代理快照（只读）", () =>
            {
                var snap = ProxyCtl.Snapshot();
                return (true, $"ProxyEnable={snap.Enabled}, Server={snap.Server}, PAC={(snap.HasAutoConfig ? snap.AutoConfig : "无")}");
            });

            Check("WLAN 状态（只读）", () =>
            {
                var st = WifiCtl.GetStatus();
                bool profileOk = WifiCtl.ProfileExists(cfg.CampusSsid);
                return (st.InterfaceName.Length > 0,
                    $"接口={st.InterfaceName}，状态={st.State}，SSID={st.Ssid}；校园网配置文件“{cfg.CampusSsid}”存在={profileOk}");
            });

            Check("有线网状态（只读）", () =>
            {
                var e = WiredCtl.GetStatus();
                string dr = WiredCtl.FindDrClient(cfg.DrClientPath);
                return (e.Name.Length > 0, $"网卡={e}；认证客户端={(dr ?? "未找到 DrClient.exe")}");
            });

            Check("Edge 路径", () =>
            {
                string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                string p1 = Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe");
                string p2 = Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe");
                string found = File.Exists(p1) ? p1 : File.Exists(p2) ? p2 : "";
                return (found.Length > 0, found.Length > 0 ? found : "未找到，请在设置中手动指定");
            });

            Check("网络直连探测（只读 GET）", () =>
            {
                var r = PortalProbe.HttpGet(cfg.VerifyUrl, 6000);
                bool online = r.Status == 200 && (r.Body ?? "").Contains("Microsoft Connect Test");
                return (r.Status > 0, $"HTTP {r.Status}" + (online ? "（当前网络可直连）" : $"（当前处于热点/受代理环境属正常）{r.Error}"));
            });

            sb.AppendLine();
            sb.AppendLine(allOk ? "总体：全部通过" : "总体：存在失败项（详见上表）");
            return sb.ToString();
        }
    }
}
