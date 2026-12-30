using System;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace daydaystart
{
    public enum LogKind { Info, Ok, Warn, Err, Step }

    public static class Logger
    {
        /// <summary>UI 日志接收器（MainForm 设置）。</summary>
        public static Action<LogKind, string> Sink;

        public static void Log(LogKind kind, string msg)
        {
            Sink?.Invoke(kind, msg);
            try
            {
                string dir = Path.Combine(new AppConfig().ConfigDir, "logs");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, $"{DateTime.Now:yyyy-MM-dd}.log"),
                    $"{DateTime.Now:HH:mm:ss} [{kind}] {msg}\r\n");
            }
            catch { }
        }
    }

    /// <summary>一次“切换+认证”的结果。</summary>
    public class SwitchOutcome
    {
        public bool SwitchedAway;   // 是否已离开原网络（热点已断开）
        public bool Online;         // 最终是否验证在线
        public string Summary = "";
    }

    /// <summary>
    /// 执行一次完整流程：
    /// 热点守卫 → 预检校园网可见 → 保存代理快照 → 关闭代理 → 断开热点/连接校园网 →
    /// 探测认证页 → Edge 自动认证 → 验证上线 → 按策略恢复代理。
    /// 任一环节失败且已离开热点 → 自动回退热点保持联网，并在补偿窗口内自动重试（≤3 次）。
    /// 进程中断（崩溃/断电）时由 InFlight 标记在下次启动时自愈。
    /// </summary>
    public static class Runner
    {
        public static volatile bool IsRunning;

        /// <summary>
        /// 跨进程执行互斥：计划任务与托盘程序会在同一秒各自触发一个进程，
        /// 10 分钟去重是"先读后写"存在竞态（2026-11-09 曾因此双开并发、
        /// 后启动的进程把代理快照成"已关闭"并恢复成关闭）。
        /// 命名互斥体在两个进程之间真正互斥。
        /// </summary>
        private static bool TryAcquireExecLock(out Mutex mutex)
        {
            mutex = new Mutex(false, @"Global\daydaystart-exec");
            try
            {
                return mutex.WaitOne(TimeSpan.Zero); // 拿不到说明另一进程在执行
            }
            catch (AbandonedMutexException)
            {
                return true; // 上一个进程崩溃遗留，锁已归我们
            }
        }

        public static void Execute(AppConfig cfg, RunState state, bool manual)
        {
            if (IsRunning) { Logger.Log(LogKind.Warn, "已有任务在执行中，跳过本次触发"); return; }
            if (!TryAcquireExecLock(out var execMutex))
            {
                Logger.Log(LogKind.Warn, "另一进程正在执行（计划任务与托盘同时触发），本次跳过");
                return;
            }
            IsRunning = true;
            bool dry = cfg.DryRun;
            try
            {
                // 双调度去重：计划任务与常驻程序可能同时触发
                if (!manual && state.LastRunAtUtc != DateTime.MinValue &&
                    (DateTime.UtcNow - state.LastRunAtUtc).TotalMinutes < 10)
                {
                    Logger.Log(LogKind.Warn, "10 分钟内已执行过，跳过（防止重复执行）");
                    return;
                }

                int hour, minute;
                if (!BeijingSchedule.TryParseTime(cfg.RunAtBeijing, out hour, out minute))
                { hour = 6; minute = 5; }

                var now = DateTime.UtcNow;
                var lastTarget = BeijingSchedule.LastTargetUtc(now, hour, minute, cfg.WeekdaysOnly);
                // 标记“今天的 06:05 已执行”：定时/补偿执行总是对应最近一个已到期的目标时刻；
                // 手动执行仅当北京时间已过当天触发点时才标记（清晨 04:00 手动执行不算完成当天 06:05）
                if (!manual)
                {
                    state.LastRunBeijingDate = BeijingSchedule.BeijingDateOf(lastTarget);
                }
                else
                {
                    var bj = BeijingSchedule.NowBeijing;
                    if (bj.Hour * 60 + bj.Minute >= hour * 60 + minute)
                        state.LastRunBeijingDate = bj.ToString("yyyy-MM-dd");
                }
                state.LastRunAtUtc = now;
                state.Save();

                Logger.Log(LogKind.Step, $"—— 开始执行（{(manual ? "手动" : "定时")}{(dry ? " · 演练模式" : "")}，" +
                                         $"目标北京时间 {cfg.RunAtBeijing}）——");

                bool success = false;
                bool skipped = false;
                bool rolledBack = false;
                SwitchOutcome outcome = null;
                string summary = "";
                var snap = ProxyCtl.Snapshot();
                try
                {
                    if (dry)
                    {
                        RunDry(cfg, state);
                        summary = "演练完成（未做任何实际变更）";
                        success = true;
                    }
                    else
                    {
                        // 0) 热点守卫：当前不在配置的手机热点上 → 不执行任何后续自动任务
                        var nowNet = WifiCtl.GetStatus();
                        // 兜底重试：偶发瞬态（关联抖动 / netsh 偶发返回空）时再等几秒重读，避免误判跳过
                        for (int tryNo = 1; tryNo <= 3 && !nowNet.Connected; tryNo++)
                        {
                            Logger.Log(LogKind.Warn, $"[守卫] 第 {tryNo} 次读取 WLAN 状态为未连接（State=“{nowNet.State}”），2 秒后重试…");
                            Thread.Sleep(2000);
                            nowNet = WifiCtl.GetStatus();
                        }
                        string hotspot = (cfg.HotspotSsid ?? "").Trim();
                        bool onHotspot = string.IsNullOrEmpty(hotspot) ||
                            (nowNet.Connected && nowNet.Ssid.Equals(hotspot, StringComparison.OrdinalIgnoreCase));
                        if (!onHotspot)
                        {
                            summary = nowNet.Connected
                                ? $"当前网络是“{nowNet.Ssid}”，不是热点“{hotspot}”，已跳过"
                                : $"WLAN 未连接（状态=“{nowNet.State}”，SSID=“{nowNet.Ssid}”），已跳过";
                            Logger.Log(LogKind.Warn, "[跳过] " + summary + "（未改动网络与代理）");
                            var diag = Diag.Dump(cfg, nowNet.Connected ? "skip-other-network" : "skip-wlan-disconnected");
                            if (diag != null) Logger.Log(LogKind.Info, "已保存诊断快照：" + diag);
                            success = true;
                            skipped = true;
                        }

                        if (!skipped)
                        {
                            Logger.Log(LogKind.Info, $"热点检查通过（当前在“{nowNet.Ssid}”上）");
                            state.InFlight = true;
                            state.Save();

                            // 1) 关闭系统代理
                            Logger.Log(LogKind.Step, $"记录系统代理快照：{snap}");
                            state.SavedProxyEnabled = snap.Enabled;
                            state.SavedProxyServer = snap.Server;
                            state.SavedAutoConfig = snap.AutoConfig;
                            state.Save();
                            if (snap.Enabled || snap.HasAutoConfig)
                            {
                                ProxyCtl.Disable(snap);
                                Logger.Log(LogKind.Ok, "系统代理已临时关闭");
                            }
                            else
                            {
                                Logger.Log(LogKind.Info, "系统代理本就未启用，无需关闭");
                            }

                            WarnTunAdapter();

                            // 2) 切换 + 认证
                            outcome = RunSwitchAndAuth(cfg, state);
                            state.SwitchedAway = outcome.SwitchedAway;
                            state.Save();
                            success = outcome.Online;
                            summary = outcome.Summary;

                            // 3) 兜底：认证/连接失败且已离开热点 → 回退热点保持联网
                            if (!success && outcome.SwitchedAway && cfg.FallbackToHotspotOnFailure)
                            {
                                string hs = (cfg.HotspotSsid ?? "").Trim();
                                // iOS 热点在无客户端约 90 秒后自动关闭：先看热点还在不在，
                                // 不在就绝不断开校园网，进入滞留模式（程序自动重试认证）
                                if (!string.IsNullOrEmpty(hs) && WifiCtl.NetworkVisible(hs))
                                {
                                    if (RollbackToHotspot(cfg, state))
                                    {
                                        rolledBack = true;
                                        summary += "；已自动回退热点保持联网";
                                    }
                                }
                                else
                                {
                                    state.Stranded = true;
                                    state.Save();
                                    Logger.Log(LogKind.Warn, "[兜底] 手机热点已不可见（约 90 秒自动关闭）：" +
                                        "保持校园网连接并自动重试认证，认证成功后会自动恢复代理");
                                    summary += "；热点已消失，保持校园网连接并将自动重试认证";
                                }
                            }

                            // 4) 代理恢复策略
                            if (rolledBack)
                            {
                                // 回退时已还原代理
                            }
                            else if (success || !outcome.SwitchedAway || cfg.RestoreProxyOnFailure)
                            {
                                // 成功 / 未离开原网络（失败也恢复，否则热点+无代理=断网）/ 用户要求总是恢复
                                ProxyCtl.Restore(snap);
                                Logger.Log(LogKind.Ok, $"系统代理已恢复（{snap.Server}）");
                            }
                            else
                            {
                                Logger.Log(LogKind.Warn, "认证未成功，系统代理保持关闭；" +
                                    "完成认证后可在本程序点击“恢复代理”");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    summary = "执行异常：" + ex.Message;
                    Logger.Log(LogKind.Err, summary);
                    success = false;
                    try
                    {
                        // 未离开原网络时总是恢复代理（否则热点+无代理=断网）
                        if (!dry && !state.SwitchedAway) ProxyCtl.Restore(snap);
                        else if (!dry && cfg.RestoreProxyOnFailure) ProxyCtl.Restore(snap);
                    }
                    catch { }
                }
                finally
                {
                    state.InFlight = false;
                    state.Save();
                }

                // 结果标记 + 补偿重试：任何失败（未动网络的误判 / 已回退热点）都在补偿窗口内重试，≤3 次
                bool switched = outcome != null && outcome.SwitchedAway;
                if (!success && !skipped && (!switched || rolledBack))
                {
                    if (state.RetryCount < 3)
                    {
                        state.LastRunBeijingDate = "";
                        state.RetryCount++;
                        summary += $"；将在补偿窗口内自动重试（第 {state.RetryCount}/3 次）";
                    }
                    else
                    {
                        summary += "；已达重试上限，不再自动重试";
                    }
                }
                if (success && !rolledBack) state.RetryCount = 0;
                state.LastStatus = skipped ? "skipped" : success ? "success" : "fail";
                state.LastResult = summary;
                state.Save();

                Logger.Log(skipped ? LogKind.Warn : success ? LogKind.Ok : LogKind.Err,
                    $"—— 执行结束：{(skipped ? "已跳过" : success ? "成功" : "失败")} · {summary} ——");
            }
            finally
            {
                IsRunning = false;
                try { execMutex.ReleaseMutex(); } catch { }
                execMutex.Dispose();
            }
        }

        /// <summary>WiFi 切换 + 认证主流程（真实模式）。</summary>
        private static SwitchOutcome RunSwitchAndAuth(AppConfig cfg, RunState state)
        {
            var outcome = new SwitchOutcome();
            string campus = (cfg.CampusSsid ?? "").Trim();
            // 认证截止时间：断开热点后 ~80 秒（iOS 热点 90 秒自动关闭）；未切换路径给 6 分钟
            var authDeadline = DateTime.UtcNow.AddMinutes(6);

            // ---- 网络切换 ----
            if (cfg.UseWired)
            {
                // 有线模式：断开热点 → 关闭 WiFi → 等以太网就绪
                var stw = WifiCtl.GetStatus();
                Logger.Log(LogKind.Info, $"当前 WLAN 状态：{stw}");
                if (stw.Connected)
                {
                    Logger.Log(LogKind.Step, $"断开当前无线网络 {stw.Ssid}…");
                    WifiCtl.Disconnect(stw.InterfaceName);
                    Thread.Sleep(1500);
                }
                outcome.SwitchedAway = true; // 已断开热点：此后任何失败都走回退
                // 与无线一致：iOS 热点约 90 秒自动关闭，认证要在 80 秒内收工，否则无法回退热点
                authDeadline = DateTime.UtcNow.AddSeconds(80);
                Logger.Log(LogKind.Info, $"进程权限：{(WiredCtl.IsAdministrator() ? "管理员" : "普通（DrClient 需要管理员权限，可能弹 UAC 框）")}");

                // 关闭 WiFi 自动连接（禁用接口自动配置；需管理员权限，失败则靠下面的轮询保持断开）
                if (!string.IsNullOrEmpty(stw.InterfaceName))
                {
                    string ac = WifiCtl.SetAutoConfig(stw.InterfaceName, false);
                    if (ac.Contains("权限") || ac.Contains("permission", StringComparison.OrdinalIgnoreCase))
                        Logger.Log(LogKind.Warn, "关闭 WiFi 自动连接需要管理员权限（忽略），将轮询确保 WiFi 保持断开");
                }

                Logger.Log(LogKind.Step, "等待有线网（以太网）就绪…");
                if (!WiredCtl.WaitReady(30, m => Logger.Log(LogKind.Info, m), EnsureWifiOff))
                {
                    outcome.Summary = "有线网未就绪（网线未插 / 网卡被禁用 / 没拿到 IPv4）";
                    Logger.Log(LogKind.Err, "[错误] " + outcome.Summary);
                    outcome.Online = false;
                    return outcome;
                }
                Logger.Log(LogKind.Ok, $"有线网已就绪：{WiredCtl.Describe()}");
                Diag.Dump(cfg, "wired-ready");
            }
            else if (string.IsNullOrEmpty(campus))
            {
                Logger.Log(LogKind.Warn, "未配置校园网名称（SSID），跳过 WiFi 切换，直接尝试认证");
            }
            else
            {
                var st = WifiCtl.GetStatus();
                Logger.Log(LogKind.Info, $"当前 WLAN 状态：{st}");

                if (st.Connected && st.Ssid.Equals(campus, StringComparison.OrdinalIgnoreCase))
                {
                    Logger.Log(LogKind.Info, $"已在校园网 {campus} 上，无需切换");
                }
                else
                {
                    // 预检：校园网不可见不再放弃——凌晨 Wi-Fi 省电会让扫描列表过期，
                    // 连续三天早晨误判"不可见"。netsh connect 自带扫描寻网，且失败有回退热点兜底。
                    if (!WifiCtl.NetworkVisible(campus))
                    {
                        Logger.Log(LogKind.Warn, $"[预检] 校园网“{campus}”不在扫描列表中" +
                            "（休眠期间扫描过期所致的可能性大），仍尝试连接；若连接失败会自动回退热点");
                    }
                    if (!WifiCtl.ProfileExists(campus))
                    {
                        outcome.Summary = $"系统中没有校园网“{campus}”的配置文件，请先手动连接一次";
                        Logger.Log(LogKind.Err, "[错误] " + outcome.Summary);
                        outcome.Online = false;
                        return outcome;
                    }
                    if (st.Connected)
                    {
                        Logger.Log(LogKind.Step, $"断开当前网络 {st.Ssid}…");
                        WifiCtl.Disconnect(st.InterfaceName);
                        Thread.Sleep(2000);
                    }
                    outcome.SwitchedAway = true; // 从这里开始：热点已断，任何失败都要兜底
                    // iOS 热点在无客户端约 90 秒后自动关闭：认证必须在断开热点后 ~80 秒内收工，
                    // 这样回退热点才是可靠的
                    authDeadline = DateTime.UtcNow.AddSeconds(80);

                    Logger.Log(LogKind.Step, $"连接校园网 {campus}…");
                    WifiCtl.Connect(campus);
                    if (!WifiCtl.WaitForSsid(campus, 45, m => Logger.Log(LogKind.Info, m)))
                    {
                        Logger.Log(LogKind.Warn, $"第一次连接 {campus} 未成功，重试一次…");
                        var st2 = WifiCtl.GetStatus();
                        if (st2.Connected) WifiCtl.Disconnect(st2.InterfaceName);
                        Thread.Sleep(1500);
                        WifiCtl.Connect(campus);
                        if (!WifiCtl.WaitForSsid(campus, 25, m => Logger.Log(LogKind.Info, m)))
                        {
                            outcome.Summary = $"连接校园网 {campus} 两次尝试均超时";
                            Logger.Log(LogKind.Err, "[错误] " + outcome.Summary);
                            return outcome; // SwitchedAway=true → 触发回退热点
                        }
                    }
                }
            }

            // ---- 认证 ----
            if (cfg.UseWired)
                return AuthenticateWired(cfg, outcome, authDeadline);

            bool online;
            string portal = null;
            if (string.IsNullOrWhiteSpace(cfg.AuthUrl))
            {
                Logger.Log(LogKind.Step, "探测认证页地址（302 重定向，最多 3 次）…");
                portal = PortalProbe.DetectPortalUrlWithRetry(cfg.VerifyUrl, 3, 5000, out online);
                if (online)
                {
                    outcome.Summary = "校园网已可直连，无需认证";
                    Logger.Log(LogKind.Ok, summaryLine(outcome));
                    outcome.Online = true;
                    return outcome;
                }
                if (portal == null && !string.IsNullOrEmpty(state.LastPortalUrl))
                {
                    portal = state.LastPortalUrl;
                    Logger.Log(LogKind.Warn, $"探测失败，使用上次保存的认证页地址：{portal}");
                }
                if (portal == null)
                {
                    outcome.Summary = "未能自动探测到认证页地址（重试 3 次仍未果），请在设置中填写认证页 URL";
                    Logger.Log(LogKind.Err, "[错误] " + outcome.Summary);
                    outcome.Online = false;
                    return outcome;
                }
                Logger.Log(LogKind.Ok, $"认证页：{portal}");
            }
            else
            {
                portal = cfg.AuthUrl.Trim();
                Logger.Log(LogKind.Info, $"使用配置的认证页：{portal}");
                online = PortalProbe.CheckOnline(cfg.VerifyUrl, out _);
                if (online)
                {
                    outcome.Summary = "校园网已可直连，无需认证";
                    Logger.Log(LogKind.Ok, summaryLine(outcome));
                    outcome.Online = true;
                    return outcome;
                }
            }

            // 记住门户地址：门户 URL 长期稳定，下次即使探测失败也能直接使用
            if (state.LastPortalUrl != portal)
            {
                state.LastPortalUrl = portal;
                state.Save();
            }

            Logger.Log(LogKind.Step, "打开 Edge 完成自动认证…");
            bool ok = EdgeAuth.Authenticate(cfg, portal,
                m => Logger.Log(LogKind.Info, m),
                () => PortalProbe.CheckOnline(cfg.VerifyUrl, out _),
                authDeadline);

            if (ok)
            {
                PortalProbe.CheckOnline(cfg.VerifyUrl, out string detail);
                outcome.Summary = "已连接校园网并通过认证";
                outcome.Online = true;
                Logger.Log(LogKind.Ok, $"上线验证通过（{detail}）");
                return outcome;
            }

            outcome.Summary = "Edge 自动认证未通过";
            Logger.Log(LogKind.Err, "[错误] " + outcome.Summary);
            outcome.Online = false;
            return outcome;
        }

        private static string summaryLine(SwitchOutcome o) => o.Summary;

        /// <summary>确保 WiFi 保持断开：若 Windows 又自动连上 WiFi，就再断一次。</summary>
        private static void EnsureWifiOff()
        {
            try
            {
                var s = WifiCtl.GetStatus();
                if (s.Connected)
                {
                    Logger.Log(LogKind.Warn, $"检测到 WiFi 又连上了 {s.Ssid}，再次断开");
                    WifiCtl.Disconnect(s.InterfaceName);
                }
            }
            catch { }
        }

        /// <summary>有线模式认证：已在线则免认证；否则等 Dr.COM 客户端自动登录上线。</summary>
        private static SwitchOutcome AuthenticateWired(AppConfig cfg, SwitchOutcome outcome, DateTime deadlineUtc)
        {
            if (PortalProbe.CheckOnline(cfg.VerifyUrl, out string detail))
            {
                outcome.Summary = "已通过有线网并完成认证";
                outcome.Online = true;
                Logger.Log(LogKind.Ok, $"上线验证通过（{detail}）");
                Diag.Dump(cfg, "wired-ok");
                return outcome;
            }

            Logger.Log(LogKind.Step, "等待有线认证客户端（Dr.COM）完成登录…");
            bool ok = WiredCtl.EnsureOnline(cfg, deadlineUtc,
                m => Logger.Log(LogKind.Info, m), EnsureWifiOff);

            if (ok && PortalProbe.CheckOnline(cfg.VerifyUrl, out detail))
            {
                outcome.Summary = "已通过有线网并完成认证";
                outcome.Online = true;
                Logger.Log(LogKind.Ok, $"上线验证通过（{detail}）");
                Diag.Dump(cfg, "wired-ok");
                return outcome;
            }

            outcome.Summary = "有线网认证未通过";
            Logger.Log(LogKind.Err, "[错误] " + outcome.Summary);
            var df = Diag.Dump(cfg, "wired-fail");
            if (df != null) Logger.Log(LogKind.Info, "已保存诊断快照：" + df);
            outcome.Online = false;
            return outcome;
        }

        /// <summary>兜底：断开校园网、连回热点、还原代理。返回是否成功。</summary>
        private static bool RollbackToHotspot(AppConfig cfg, RunState state)
        {
            Logger.Log(LogKind.Step, "[兜底] 认证未通过，回退到手机热点保持联网…");
            try
            {
                var st = WifiCtl.GetStatus();
                if (st.Connected) WifiCtl.Disconnect(st.InterfaceName);
                // 有线模式可能关过 WiFi 自动配置：回退热点前先恢复（无管理员权限时会静默失败）
                if (!string.IsNullOrEmpty(st.InterfaceName)) WifiCtl.SetAutoConfig(st.InterfaceName, true);

                string hotspot = (cfg.HotspotSsid ?? "").Trim();
                if (hotspot.Length == 0 || !WifiCtl.ProfileExists(hotspot))
                {
                    Logger.Log(LogKind.Err, $"[兜底] 热点配置文件“{hotspot}”不存在，无法自动回退；请手动连接热点");
                    return false;
                }
                WifiCtl.Connect(hotspot);
                if (!WifiCtl.WaitForSsid(hotspot, 30))
                {
                    Logger.Log(LogKind.Err, "[兜底] 30 秒内未能连回热点，请手动检查网络");
                    return false;
                }
                ProxyCtl.EnableDefault(state);
                Logger.Log(LogKind.Ok, "[兜底] 已回到热点并还原代理，网络已恢复");
                return true;
            }
            catch (Exception ex)
            {
                Logger.Log(LogKind.Err, "[兜底] 回退异常：" + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 中断自愈：上次执行把 InFlight 标记留在了状态里（进程崩溃/断电），
        /// 启动时检查当前网络——不可直连且已离开热点 → 自动回热点 + 还原代理。
        /// </summary>
        public static void RecoverIfInterrupted(AppConfig cfg, RunState state)
        {
            if (!state.InFlight || IsRunning) return;
            if (!TryAcquireExecLock(out var m)) return; // 另一进程正在执行，勿搅局
            try
            {
                Logger.Log(LogKind.Warn, "检测到上次执行未正常收尾，开始网络自愈检查…");
                try
                {
                    bool online = PortalProbe.CheckOnline(cfg.VerifyUrl, out _);
                    if (online)
                    {
                        Logger.Log(LogKind.Ok, "当前网络可直连，无需恢复");
                    }
                    else if (state.SwitchedAway)
                    {
                        Logger.Log(LogKind.Step, "校园网未认证成功，自动回退热点…");
                        if (RollbackToHotspot(cfg, state))
                            Logger.Log(LogKind.Ok, "中断自愈完成，网络已恢复");
                    }
                    else
                    {
                        Logger.Log(LogKind.Info, "网络当前不可直连且未切换过网络，保持现状（可能需要手动认证）");
                    }
                }
                catch (Exception ex)
                {
                    Logger.Log(LogKind.Err, "自愈检查异常：" + ex.Message);
                }
                finally
                {
                    state.InFlight = false;
                    state.SwitchedAway = false;
                    state.Save();
                }
            }
            finally
            {
                try { m.ReleaseMutex(); } catch { }
                m.Dispose();
            }
        }

        /// <summary>演练模式：只读取状态并打印将要执行的动作。</summary>
        private static void RunDry(AppConfig cfg, RunState state)
        {
            var st = WifiCtl.GetStatus();
            Logger.Log(LogKind.Info, $"[演练] 当前 WLAN：{st}");
            string hotspot = (cfg.HotspotSsid ?? "").Trim();
            bool onHotspot = string.IsNullOrEmpty(hotspot) ||
                (st.Connected && st.Ssid.Equals(hotspot, StringComparison.OrdinalIgnoreCase));
            Logger.Log(onHotspot ? LogKind.Info : LogKind.Warn, onHotspot
                ? "[演练] 热点检查：当前在手机热点上，正式执行将继续"
                : $"[演练] 热点检查：当前不在热点“{hotspot}”上 → 正式执行将跳过全部操作");
            Logger.Log(LogKind.Info, $"[演练] 将断开：{(st.Connected ? st.Ssid : "（无）")}");
            if (cfg.UseWired)
            {
                var eth = WiredCtl.GetStatus();
                Logger.Log(LogKind.Info, $"[演练] 有线模式：断开热点后将关闭 WiFi、改走以太网（当前：{eth}）");
                Logger.Log(LogKind.Info, $"[演练] 有线认证客户端：{WiredCtl.FindDrClient(cfg.DrClientPath) ?? "未找到 DrClient.exe（[警告]）"}");
            }
            else
            {
                Logger.Log(LogKind.Info, $"[演练] 将连接：{cfg.CampusSsid}" +
                    (string.IsNullOrEmpty(cfg.CampusSsid) ? "" :
                        WifiCtl.ProfileExists(cfg.CampusSsid) ? "（配置文件存在）" : "（[警告] 配置文件不存在！）"));
                Logger.Log(LogKind.Info, $"[演练] 校园网可见性预检：{(WifiCtl.NetworkVisible(cfg.CampusSsid) ? "可见 ✓" : "不可见（正式执行将放弃且不动热点）")}");
            }

            var snap = ProxyCtl.Snapshot();
            Logger.Log(LogKind.Info, $"[演练] 将临时关闭系统代理（{snap}），完成后恢复；" +
                $"认证失败将{(cfg.FallbackToHotspotOnFailure ? "回退热点并自动重试（≤3 次）" : "保持现状等待手动处理")}");

            if (string.IsNullOrWhiteSpace(cfg.AuthUrl))
                Logger.Log(LogKind.Info, "[演练] 认证页：留空 → 到时自动探测重定向地址");
            else
                Logger.Log(LogKind.Info, $"[演练] 认证页：{cfg.AuthUrl.Trim()}");

            Logger.Log(LogKind.Info, $"[演练] Edge 认证：打开页面 → 依赖自动填充{(cfg.Password == "" && cfg.Username == "" ? "（未配置账号密码，依赖浏览器保存的密码）" : "并填入已配置的账号密码")} → 点击“{cfg.ButtonKeywords.Split(',')[0]}”");
        }

        /// <summary>检测 Clash/mihomo TUN 虚拟网卡（会接管全局流量，影响认证）。</summary>
        private static void WarnTunAdapter()
        {
            try
            {
                var tun = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n =>
                {
                    string s = (n.Name + " " + n.Description).ToLowerInvariant();
                    return n.NetworkInterfaceType == NetworkInterfaceType.Unknown &&
                           (s.Contains("mihomo") || s.Contains("clash") || s.Contains("meta") || s.Contains("wintun") || s.Contains("tun"));
                });
                if (tun != null)
                    Logger.Log(LogKind.Warn, $"检测到代理 TUN 虚拟网卡“{tun.Name}”：若认证页打不开，" +
                        "请在代理软件中关闭 TUN/虚拟网卡模式后重试");
            }
            catch { }
        }

        public static void RunInBackground(AppConfig cfg, RunState state, bool manual)
        {
            Task.Run(() =>
            {
                try { Execute(cfg, state, manual); }
                catch (Exception ex) { Logger.Log(LogKind.Err, "后台执行失败：" + ex.Message); }
            });
        }
    }
}
