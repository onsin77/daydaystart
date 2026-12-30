using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

namespace daydaystart
{
    public class ProbeResult
    {
        public int Status;            // 0 = 传输失败
        public string Location = "";
        public string Body = "";
        public string Error = "";
    }

    /// <summary>门户探测：通过无代理 HTTP 判断是否在线 / 找到认证页重定向地址。</summary>
    public static class PortalProbe
    {
        private static readonly int[] RedirectCodes = { 301, 302, 303, 307, 308 };

        public static ProbeResult HttpGet(string url, int timeoutMs = 6000)
        {
            var result = new ProbeResult();
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(url);
                req.Proxy = null;                 // 关键：绝不走代理
                req.AllowAutoRedirect = false;
                req.Timeout = timeoutMs;
                req.ReadWriteTimeout = timeoutMs;
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) daydaystart/1.0";
                using var resp = (HttpWebResponse)req.GetResponse();
                result.Status = (int)resp.StatusCode;
                result.Location = resp.Headers["Location"] ?? "";
                result.Body = ReadBody(resp);
            }
            catch (WebException ex)
            {
                if (ex.Response is HttpWebResponse resp)
                {
                    result.Status = (int)resp.StatusCode;
                    result.Location = resp.Headers["Location"] ?? "";
                    result.Body = ReadBody(resp);
                }
                else
                {
                    result.Error = ex.Message;
                }
            }
            catch (Exception ex)
            {
                result.Error = ex.Message;
            }
            return result;
        }

        private static string ReadBody(HttpWebResponse resp)
        {
            try
            {
                using var sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8);
                return sr.ReadToEnd();
            }
            catch { return ""; }
        }

        private static bool IsRedirect(int status) => RedirectCodes.Contains(status);

        private static string Absolute(string baseUrl, string location)
        {
            try { return new Uri(new Uri(baseUrl), location).ToString(); }
            catch { return location; }
        }

        private static bool IsVerifyOk(ProbeResult r, string verifyUrl)
        {
            if (r.Status != 200) return false;
            if (verifyUrl.Contains("connecttest.txt", StringComparison.OrdinalIgnoreCase))
                return (r.Body ?? "").Contains("Microsoft Connect Test", StringComparison.OrdinalIgnoreCase);
            return true; // 自定义验证地址：200 即视为在线
        }

        /// <summary>当前校园网是否已可直连。</summary>
        public static bool CheckOnline(string verifyUrl, out string detail)
        {
            var r = HttpGet(verifyUrl);
            if (IsVerifyOk(r, verifyUrl)) { detail = $"HTTP 200（{r.Body?.Length ?? 0} 字节）"; return true; }
            detail = r.Status == 0 ? $"探测失败：{r.Error}"
                   : r.Status == 200 ? "HTTP 200 但内容不符"
                   : $"HTTP {r.Status}" + (IsRedirect(r.Status) && !string.IsNullOrEmpty(r.Location) ? " → 仍被重定向（未认证）" : "");
            return false;
        }

        /// <summary>带重试的探测：门户重定向偶尔在关联后几秒才生效，共尝试 attempts 次。</summary>
        public static string DetectPortalUrlWithRetry(string verifyUrl, int attempts, int delayMs, out bool online)
        {
            online = false;
            for (int i = 1; i <= attempts; i++)
            {
                string url = DetectPortalUrl(verifyUrl, out online);
                if (online || url != null) return url;
                if (i < attempts) Thread.Sleep(delayMs);
            }
            return null;
        }

        /// <summary>探测认证页地址。返回 null 表示探测不到（online=true 表示已在线无需认证）。</summary>
        public static string DetectPortalUrl(string verifyUrl, out bool online)
        {
            online = false;
            var r = HttpGet(verifyUrl);
            if (IsVerifyOk(r, verifyUrl)) { online = true; return null; }

            if (IsRedirect(r.Status) && !string.IsNullOrEmpty(r.Location))
            {
                string loc = Absolute(verifyUrl, r.Location);
                if (loc.Contains("msftconnecttest.com/redirect", StringComparison.OrdinalIgnoreCase))
                {
                    // Windows NCSI 自己的跳转页，跟随一次拿真实门户
                    var r2 = HttpGet(loc);
                    if (IsRedirect(r2.Status) && !string.IsNullOrEmpty(r2.Location))
                        return Absolute(loc, r2.Location);
                }
                else
                {
                    return loc;
                }
            }

            // 备用探测源
            const string apple = "http://captive.apple.com/hotspot-detect.html";
            var r3 = HttpGet(apple);
            if (IsRedirect(r3.Status) && !string.IsNullOrEmpty(r3.Location))
                return Absolute(apple, r3.Location);

            return null;
        }
    }

    /// <summary>
    /// Edge 认证自动化。
    /// 实测要点（2026-11-12 探针）：门户页面对 UIA 完全可见（Edge 已运行/无参数/离屏均可），
    /// 但 Edge 启动时会创建多个 Chrome_WidgetWin_1 窗口（含空的辅助窗口），
    /// 且 RenderWidgetHostHWND 不存在——因此必须枚举“本次新出现的所有 Edge 窗口”逐个搜索，
    /// 绝不锁定单个窗口。凭据依赖 Edge 已保存密码的自动填充。
    /// </summary>
    public static class EdgeAuth
    {
        private static string FindEdgePath(AppConfig cfg)
        {
            if (!string.IsNullOrWhiteSpace(cfg.EdgePath) && File.Exists(cfg.EdgePath))
                return cfg.EdgePath;
            string[] candidates =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Microsoft\Edge\Application\msedge.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\Edge\Application\msedge.exe"),
            };
            return candidates.FirstOrDefault(File.Exists);
        }

        private static HashSet<int> EdgePids()
            => Process.GetProcessesByName("msedge").Select(p => p.Id).ToHashSet();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        private static uint GetWindowPid(IntPtr h) { GetWindowThreadProcessId(h, out uint pid); return pid; }

        private const string EdgeWindowClass = "Chrome_WidgetWin_1";

        /// <summary>枚举当前所有 Edge 顶层窗口句柄（可见的）。</summary>
        private static List<IntPtr> EdgeWindowHandles()
        {
            var handles = new List<IntPtr>();
            var pids = EdgePids();
            if (pids.Count == 0) return handles;
            try
            {
                var cond = new PropertyCondition(AutomationElement.ClassNameProperty, EdgeWindowClass);
                var wins = AutomationElement.RootElement.FindAll(TreeScope.Children, cond);
                foreach (AutomationElement w in wins)
                {
                    IntPtr h = new IntPtr(w.Current.NativeWindowHandle);
                    uint pid = GetWindowPid(h);
                    if (pid != 0 && pids.Contains((int)pid) && IsWindowVisible(h)) handles.Add(h);
                }
            }
            catch { }
            return handles;
        }

        /// <summary>执行认证。成功返回 true。isOnline 为上线验证回调；deadlineUtc 严格截止（回退热点前必须收工）。
        /// submit=false 时为测试模式：只发现并报告页面控件，不做任何填写/提交。</summary>
        public static bool Authenticate(AppConfig cfg, string authUrl, Action<string> log, Func<bool> isOnline, DateTime deadlineUtc, bool submit = true)
        {
            string edge = FindEdgePath(cfg);
            if (edge == null)
            {
                log("[错误] 未找到 msedge.exe，请在设置中手动指定 Edge 路径");
                return false;
            }
            var beforeHwnds = EdgeWindowHandles();
            log($"启动 Edge 打开认证页：{authUrl}" + (submit ? "" : "（测试模式：只发现控件，不提交）"));

            bool success = false;
            var thread = new Thread(() => success = AuthSta(cfg, edge, authUrl, log, isOnline, beforeHwnds, deadlineUtc, submit))
            { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            int remainMs = (int)(deadlineUtc - DateTime.UtcNow).TotalMilliseconds + 15000;
            thread.Join(Math.Max(20000, remainMs)); // 整体超时保护
            return success;
        }

        private static bool AuthSta(AppConfig cfg, string edge, string authUrl, Action<string> log,
            Func<bool> isOnline, List<IntPtr> beforeHwnds, DateTime deadlineUtc, bool submit)
        {
            try
            {
                var psi = new ProcessStartInfo(edge,
                    $"--new-window --force-renderer-accessibility --no-first-run \"{authUrl}\"")
                { UseShellExecute = false };
                Process.Start(psi);
                log("认证窗口已打开，等待页面加载…");
                Thread.Sleep(2000);

                var keywords = (cfg.ButtonKeywords ?? "")
                    .Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(k => k.Trim().ToLowerInvariant().Replace(" ", ""))
                    .Where(k => k.Length > 0).ToList();

                int attempts = 0;
                while (attempts < 3)
                {
                    if (DateTime.UtcNow >= deadlineUtc)
                    {
                        log("[提示] 已接近回退时限，停止重试");
                        break;
                    }
                    attempts++;
                    if (attempts > 1) log($"第 {attempts} 次尝试提交…");

                    var (win, edits, buttons) = WaitForPageControls(beforeHwnds, deadlineUtc, log);
                    if (win == null)
                    {
                        log("[错误] 始终未在本次打开的 Edge 窗口中找到可用输入框（页面可能加载失败）");
                        if (DateTime.UtcNow >= deadlineUtc) break;
                        Thread.Sleep(3000);
                        continue;
                    }

                    if (!submit)
                    {
                        log($"[测试] 控件发现成功：{edits.Count} 个输入框、{buttons.Count} 个按钮（含浏览器自身控件）");
                        foreach (var e in edits)
                        {
                            try
                            {
                                bool isPwd = (bool)e.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty);
                                log($"[测试]   输入框：{(isPwd ? "密码框" : "文本框")} 名称=“{e.Current.Name}”");
                            }
                            catch { }
                        }
                        return true;
                    }

                    DoFillAndSubmit(win, edits, buttons, cfg, keywords, log);
                    if (WaitOnline(isOnline, 15)) { success = true; break; }
                    if (DateTime.UtcNow >= deadlineUtc) break;
                    Thread.Sleep(3000);
                }

                if (success) log("认证请求已被受理，网络验证通过");
                else log("[警告] 多次提交后仍未验证通过");
                return success;
            }
            catch (Exception ex)
            {
                log($"[错误] Edge 自动化异常：{ex.Message}");
                return false;
            }
        }

        private static bool success;

        private static bool WaitOnline(Func<bool> isOnline, int seconds)
        {
            var deadline = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < deadline)
            {
                if (isOnline()) return true;
                Thread.Sleep(1800);
            }
            return isOnline();
        }

        /// <summary>轮询本次新打开的 Edge 窗口，直到任一窗口出现可用输入框（或超时）。</summary>
        private static (AutomationElement win, List<AutomationElement> edits, List<AutomationElement> buttons)
            WaitForPageControls(List<IntPtr> beforeHwnds, DateTime deadlineUtc, Action<string> log)
        {
            var localDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (DateTime.UtcNow < localDeadline && DateTime.UtcNow < deadlineUtc)
            {
                foreach (var hwnd in EdgeWindowHandles())
                {
                    if (beforeHwnds.Contains(hwnd)) continue; // 绝不碰用户已有窗口
                    AutomationElement w;
                    try { w = AutomationElement.FromHandle(hwnd); } catch { continue; }
                    var edits = GetUsableEdits(w);
                    var buttons = GetButtons(w);
                    if (edits.Count > 0)
                        return (w, edits, buttons);
                }
                Thread.Sleep(1500);
            }
            return (null, new List<AutomationElement>(), new List<AutomationElement>());
        }

        private static List<AutomationElement> GetUsableEdits(AutomationElement window)
        {
            var list = new List<AutomationElement>();
            var edits = FindAllSafe(window,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
            if (edits == null) return list;
            System.Windows.Rect wr;
            try { wr = window.Current.BoundingRectangle; } catch { wr = System.Windows.Rect.Empty; }
            foreach (AutomationElement e in edits)
            {
                try
                {
                    string name = Norm(e.Current.Name);
                    if (name.Length > 0 && (name.Contains("搜索") || name.Contains("search") ||
                        name.Contains("地址") || name.Contains("地址栏") || name.Contains("web地址")))
                        continue; // 浏览器地址栏/搜索框
                    if (!wr.IsEmpty)
                    {
                        var er = e.Current.BoundingRectangle;
                        if (!er.IsEmpty && er.Y < wr.Y + wr.Height * 0.12) continue; // 窗口顶部区域=浏览器 UI
                    }
                    list.Add(e);
                }
                catch { }
            }
            return list;
        }

        private static List<AutomationElement> GetButtons(AutomationElement window)
        {
            var list = new List<AutomationElement>();
            var buttons = FindAllSafe(window,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            if (buttons != null) foreach (AutomationElement b in buttons) list.Add(b);
            return list;
        }

        private static AutomationElementCollection FindAllSafe(AutomationElement root, PropertyCondition cond)
        {
            try { return root.FindAll(TreeScope.Descendants, cond); }
            catch { return null; }
        }

        private static string Norm(string s) => (s ?? "").Replace(" ", "").Replace("\u3000", "").ToLowerInvariant();

        private static bool IsEmptyValue(AutomationElement edit)
        {
            try
            {
                if (edit.TryGetCurrentPattern(ValuePattern.Pattern, out var pat))
                    return string.IsNullOrEmpty(((ValuePattern)pat).Current.Value);
            }
            catch { }
            return true;
        }

        private static void SetValue(AutomationElement edit, string value)
        {
            ((ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern)).SetValue(value);
        }

        /// <summary>用鼠标坐标点击元素中心（SetFocus 失败时的兜底，真实点击不依赖 UIA 焦点）。</summary>
        private static bool ClickElementCenter(AutomationElement el)
        {
            try
            {
                if (el.TryGetClickablePoint(out System.Windows.Point pt))
                {
                    Native.ClickPoint((int)pt.X, (int)pt.Y);
                    return true;
                }
                var r = el.Current.BoundingRectangle;
                if (!r.IsEmpty)
                {
                    Native.ClickPoint((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));
                    return true;
                }
            }
            catch { }
            return false;
        }

        private static void DoFillAndSubmit(AutomationElement window, List<AutomationElement> edits,
            List<AutomationElement> buttons, AppConfig cfg, List<string> keywords, Action<string> log)
        {
            log($"页面输入框数量：{edits.Count}");

            // 分类输入框
            AutomationElement passwordBox = null, userBox = null;
            var others = new List<AutomationElement>();
            foreach (AutomationElement e in edits)
            {
                bool isPwd = false;
                try { isPwd = (bool)e.GetCurrentPropertyValue(AutomationElement.IsPasswordProperty); } catch { }
                if (isPwd && passwordBox == null) passwordBox = e;
                else others.Add(e);
            }
            userBox = others.FirstOrDefault();

            bool filled = false;
            try
            {
                if (!string.IsNullOrEmpty(cfg.Username) && userBox != null && IsEmptyValue(userBox))
                {
                    SetValue(userBox, cfg.Username);
                    log("已填入账号");
                    filled = true;
                }
                if (!string.IsNullOrEmpty(cfg.Password))
                {
                    var target = passwordBox ?? (edits.Count >= 2 ? others.LastOrDefault() : null);
                    if (target != null && IsEmptyValue(target))
                    {
                        SetValue(target, cfg.Password);
                        log("已填入密码");
                        filled = true;
                    }
                }
            }
            catch (Exception ex) { log($"[警告] 填入凭据失败：{ex.Message}（将依赖 Edge 自动填充）"); }

            if (!filled)
                log("凭据未手动填入，依赖 Edge 已保存密码的自动填充");

            // 找提交按钮
            AutomationElement submit = null; string submitName = "";
            foreach (AutomationElement b in buttons)
            {
                string name = Norm(b.Current.Name);
                if (name.Length == 0) continue;
                if (keywords.Any(k => name.Contains(k)))
                { submit = b; submitName = b.Current.Name; break; }
            }

            // 提交策略 1：按钮 Invoke
            bool clicked = false;
            if (submit != null)
            {
                try
                {
                    if (submit.TryGetCurrentPattern(InvokePattern.Pattern, out var pat))
                    {
                        ((InvokePattern)pat).Invoke();
                        clicked = true;
                        log($"已点击按钮“{submitName}”");
                    }
                }
                catch (Exception ex) { log($"[提示] Invoke 按钮失败（{ex.Message}），改用坐标点击"); }
            }

            // 提交策略 2：按钮坐标点击
            if (!clicked && submit != null)
            {
                if (ClickElementCenter(submit))
                {
                    clicked = true;
                    log($"已用坐标点击按钮“{submitName}”");
                }
            }

            // 提交策略 3：聚焦/坐标点击输入框后发送回车
            if (!clicked)
            {
                var focusTarget = passwordBox ?? others.LastOrDefault() ?? edits[0];
                bool focused = false;
                try { focusTarget.SetFocus(); focused = true; }
                catch
                {
                    if (ClickElementCenter(focusTarget)) focused = true;
                }
                if (focused)
                {
                    Thread.Sleep(300);
                    Native.SendEnterKey();
                    log("已通过回车提交");
                    clicked = true;
                }
            }

            if (!clicked) log("[错误] 所有提交方式均失败");
        }
    }
}
