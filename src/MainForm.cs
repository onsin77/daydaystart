using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace daydaystart
{
    public class MainForm : Form
    {
        // ----- 配置与状态 -----
        private readonly AppConfig _cfg;
        private readonly RunState _state;

        // ----- 控件 -----
        private readonly StatusPill _pill;
        private readonly ProgressRing _ring;
        private readonly Label _lbCountdown;
        private readonly Label _lbNextDate;
        private readonly Label _lbLast;
        private readonly InputField _fHotspot, _fCampus, _fAuthUrl, _fUser, _fPwd, _fKeywords, _fTime;
        private readonly Toggle _tAutoStart, _tTask, _tWeekdays, _tDry, _tKeepProxyOff, _tFallback, _tWired;
        private readonly ModernButton _btnRun, _btnSave, _btnRestore;
        private readonly RichTextBox _logBox;
        private readonly Label _lbFooter;
        private readonly NotifyIcon _tray;
        private readonly System.Windows.Forms.Timer _uiTimer;
        private readonly Font _fontCountdown;
        private bool _wasRunning;
        private int _trayTick;
        private int _startupTick;
        private int _watchTick;

        // 启动项面板
        private readonly ListView _lvStartup;
        private readonly Label _lbStartupEmpty;
        private readonly ModernButton _btnAddApp, _btnRemoveApp, _btnOpenAll, _btnCloseAll;

        /// <summary>--ui-shot 截图模式：显示后自动截图退出</summary>
        public string ShotPath;

        public AppConfig PublicConfig => _cfg;
        public RunState PublicState => _state;

        public MainForm()
        {
            _cfg = AppConfig.Load();
            _state = RunState.Load();

            Text = "daydaystart";
            ClientSize = new Size(880, 958);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            Font = Theme.Body;
            DoubleBuffered = true;
            KeyPreview = true;

            _fontCountdown = Theme.Pick("Segoe UI Variable Display", "Segoe UI", 21f, FontStyle.Bold);

            // ===== 头部右侧状态胶囊 =====
            _pill = new StatusPill { Location = new Point(700, 20), Size = new Size(156, 30) };
            Controls.Add(_pill);

            // ===== 主卡片（下次执行）=====
            var hero = new Card
            {
                Location = new Point(24, 72),
                Size = new Size(832, 152),
                FillColor = Theme.CardHi,
                GradientBorder = true
            };
            Controls.Add(hero);

            _ring = new ProgressRing { Location = new Point(28, 24), Size = new Size(104, 104) };
            hero.Controls.Add(_ring);

            AddLabel(hero, "下次自动执行", Theme.Sub, new Point(152, 24));
            _lbCountdown = AddLabel(hero, "--:--:--", Theme.Text, new Point(152, 42), _fontCountdown);
            _lbNextDate = AddLabel(hero, "", Theme.Sub, new Point(152, 106));

            AddLabel(hero, "上次执行", Theme.Sub, new Point(578, 24));
            _lbLast = new Label
            {
                Text = "—",
                ForeColor = Theme.Sub,
                Font = Theme.Body,
                Location = new Point(578, 44),
                Size = new Size(230, 40),
                BackColor = Theme.CardHi,
                AutoEllipsis = true
            };
            hero.Controls.Add(_lbLast);

            _btnRun = new ModernButton("立即执行") { Location = new Point(676, 88), Size = new Size(132, 44) };
            _btnRun.Click += (s, e) => StartRun(true);
            hero.Controls.Add(_btnRun);

            // ===== 左卡片：网络与认证 =====
            var net = new Card { Location = new Point(24, 240), Size = new Size(500, 356) };
            Controls.Add(net);
            AddLabel(net, "网络与认证", Theme.Text, new Point(24, 14), Theme.SemiBold);

            int w = 219, col2 = 24 + w + 14;
            _fHotspot = NewField(net, "手机热点名称（SSID）", "如：王泽楷的iPhone", new Point(24, 46), w, false);
            _fCampus = NewField(net, "校园网名称（SSID）", "如：scut-student", new Point(col2, 46), w, false);
            _fAuthUrl = NewField(net, "认证页地址", "留空则自动探测", new Point(24, 122), w, false);
            _fUser = NewField(net, "认证账号（可选）", "Edge 保存的密码", new Point(col2, 122), w, false);
            _fPwd = NewField(net, "认证密码（可选）", "Edge 保存的密码", new Point(24, 198), w, true);
            _fKeywords = NewField(net, "登录按钮关键词", "登录,login,确定…", new Point(col2, 198), w, false);

            _btnRestore = new ModernButton("恢复代理", ModernButton.Kinds.Ghost) { Location = new Point(24, 286), Size = new Size(104, 42) };
            _btnRestore.Click += (s, e) =>
            {
                ProxyCtl.EnableDefault(_state);
                Logger.Log(LogKind.Ok, "已尝试恢复系统代理（启用 + 已保存的服务器值）");
            };
            _btnSave = new ModernButton("保存设置") { Location = new Point(364, 286), Size = new Size(112, 42) };
            _btnSave.Click += (s, e) => SaveSettings();
            net.Controls.Add(_btnRestore);
            net.Controls.Add(_btnSave);

            // ===== 右卡片：调度 =====
            var sched = new Card { Location = new Point(540, 240), Size = new Size(316, 356) };
            Controls.Add(sched);
            AddLabel(sched, "调度", Theme.Text, new Point(24, 14), Theme.SemiBold);

            _fTime = NewField(sched, "执行时间（北京时间）", "06:05", new Point(24, 44), 268, false);

            _tAutoStart = new Toggle("开机自启", _cfg.AutoStart);
            _tTask = new Toggle("计划任务·可唤醒", _cfg.UseScheduledTask);
            _tWeekdays = new Toggle("仅周一至周五", _cfg.WeekdaysOnly);
            _tDry = new Toggle("演练模式", _cfg.DryRun);
            _tKeepProxyOff = new Toggle("失败保持代理关", !_cfg.RestoreProxyOnFailure);
            _tFallback = new Toggle("失败回退热点", _cfg.FallbackToHotspotOnFailure);
            _tWired = new Toggle("使用有线网（关 WiFi）", _cfg.UseWired);
            int ty = 110;
            foreach (var t in new[] { _tAutoStart, _tTask, _tWeekdays, _tDry, _tKeepProxyOff, _tFallback, _tWired })
            {
                t.Location = new Point(26, ty);
                ty += 32;
            }
            sched.Controls.AddRange(new Control[] { _tAutoStart, _tTask, _tWeekdays, _tDry, _tKeepProxyOff, _tFallback, _tWired });

            // ===== 启动项卡片 =====
            var apps = NewCard(24, 612, 832, 164);
            Controls.Add(apps);
            AddLabel(apps, "启动项", Theme.Text, new Point(24, 12), Theme.SemiBold);

            _lvStartup = new ListView
            {
                View = View.Details,
                FullRowSelect = true,
                MultiSelect = true,
                HeaderStyle = ColumnHeaderStyle.None,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Input,
                ForeColor = Theme.Text,
                Font = Theme.Body,
                HideSelection = false,
                ShowGroups = false,
                Location = new Point(24, 40),
                Size = new Size(500, 108),
                TabStop = true
            };
            _lvStartup.Columns.Add("状态", 88);
            _lvStartup.Columns.Add("名称", 148);
            _lvStartup.Columns.Add("路径", 250);
            _lvStartup.DoubleClick += (s, e) =>
            {
                if (_lvStartup.SelectedItems.Count == 1 && _lvStartup.SelectedItems[0].Tag is StartupItem it)
                    LaunchList.Launch(it, m => AppendLog(m.StartsWith("[启动项]") ? LogKind.Info : LogKind.Info, m));
            };
            apps.Controls.Add(_lvStartup);

            _lbStartupEmpty = new Label
            {
                Text = "尚未添加启动项 · 点「＋ 添加程序」选择常用应用",
                ForeColor = Theme.SubDim,
                BackColor = Theme.Input,
                Font = Theme.Body,
                TextAlign = ContentAlignment.MiddleCenter,
                Location = new Point(24, 40),
                Size = new Size(500, 108),
                Visible = true,
                Cursor = Cursors.Hand
            };
            _lbStartupEmpty.Click += (s, e) => AddStartupItem();
            apps.Controls.Add(_lbStartupEmpty);

            _btnAddApp = new ModernButton("＋ 添加程序", ModernButton.Kinds.Ghost) { Location = new Point(540, 40), Size = new Size(128, 36) };
            _btnAddApp.Click += (s, e) => AddStartupItem();
            _btnRemoveApp = new ModernButton("移除所选", ModernButton.Kinds.Ghost) { Location = new Point(680, 40), Size = new Size(128, 36) };
            _btnRemoveApp.Click += (s, e) => RemoveSelectedStartupItems();
            _btnOpenAll = new ModernButton("一键开启全部") { Location = new Point(540, 86), Size = new Size(268, 40) };
            _btnOpenAll.Click += (s, e) => LaunchAllStartupItems();
            _btnCloseAll = new ModernButton("一键关闭已启动的", ModernButton.Kinds.Ghost) { Location = new Point(540, 132), Size = new Size(268, 40) };
            _btnCloseAll.Click += (s, e) => CloseAllStartupItems();
            apps.Controls.AddRange(new Control[] { _btnAddApp, _btnRemoveApp, _btnOpenAll, _btnCloseAll });

            // ===== 日志卡片 =====
            var logCard = NewCard(24, 790, 832, 128);
            Controls.Add(logCard);
            AddLabel(logCard, "运行日志", Theme.Text, new Point(24, 12), Theme.SemiBold);

            _logBox = new RichTextBox
            {
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.Input,
                ForeColor = Theme.Sub,
                Font = Theme.Mono,
                DetectUrls = false,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                Location = new Point(24, 40),
                Size = new Size(784, 76),
                TabStop = false
            };
            logCard.Controls.Add(_logBox);

            // ===== 底部状态栏 =====
            _lbFooter = AddLabel(this, "", Theme.SubDim, new Point(28, 930));
            var lbVer = AddLabel(this, "v1.3 · 关闭窗口即缩到托盘", Theme.SubDim, new Point(640, 930));
            lbVer.AutoSize = true;

            // ===== 托盘 =====
            _tray = new NotifyIcon
            {
                Icon = MakeIcon(),
                Text = "daydaystart",
                Visible = true
            };
            var menu = new ContextMenuStrip();
            menu.Items.Add("打开主界面", null, (s, e) => ShowFromTray());
            menu.Items.Add("立即执行一次", null, (s, e) => { ShowFromTray(); StartRun(true); });
            menu.Items.Add("恢复系统代理", null, (s, e) => ProxyCtl.EnableDefault(_state));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("退出", null, (s, e) => ExitApp());
            _tray.ContextMenuStrip = menu;
            _tray.DoubleClick += (s, e) => ShowFromTray();

            FormClosing += (s, e) =>
            {
                if (_exiting) return;
                e.Cancel = true;
                HideToTray();
            };
            Shown += (s, e) =>
            {
                if (Program.StartMinimized) HideToTray();
                if (ShotPath != null) DoShot();
            };

            // ===== 日志输出到界面 =====
            Logger.Sink = (kind, msg) => BeginInvoke(new Action(() => AppendLog(kind, msg)));

            // ===== 加载配置到界面 =====
            LoadFromCfg();
            RebuildStartupList();
            AppendLog(LogKind.Info, $"daydaystart 已启动 · 校园网：{_cfg.CampusSsid} · " +
                $"{(_cfg.WeekdaysOnly ? "工作日" : "每天")}（北京时间）{_cfg.RunAtBeijing} 执行");
            if (_state.LastStatus.Length > 0)
                AppendLog(_state.LastStatus == "fail" ? LogKind.Err : LogKind.Info,
                    $"上次执行：{_state.LastResult}");

            // ===== 秒级定时器：倒计时 + 调度 =====
            _uiTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _uiTimer.Tick += OnTick;
            _uiTimer.Start();
            OnTick(null, null);

            // 启动时中断自愈：上次执行若中途崩溃，先恢复网络再继续
            Task.Run(() =>
            {
                try { Thread.Sleep(2500); Runner.RecoverIfInterrupted(_cfg, _state); }
                catch { }
            });
        }

        // ---------- 界面构建辅助 ----------

        private Card NewCard(int x, int y, int w, int h) => new Card { Location = new Point(x, y), Size = new Size(w, h) };

        private static Label AddLabel(Control parent, string text, Color color, Point loc, Font font = null)
        {
            var lb = new Label
            {
                Text = text,
                ForeColor = color,
                Font = font ?? Theme.Body,
                Location = loc,
                AutoSize = true,
                BackColor = parent is Card ? Theme.Card : Color.Transparent
            };
            parent.Controls.Add(lb);
            return lb;
        }

        private static InputField NewField(Control parent, string caption, string placeholder, Point loc, int width, bool password)
        {
            var f = new InputField(caption, placeholder, password) { Location = loc, Size = new Size(width, 62) };
            parent.Controls.Add(f);
            return f;
        }

        private Icon MakeIcon()
        {
            using var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
                Theme.DrawSunrise(g, new Rectangle(0, 0, 32, 32), Theme.Bg, true);
            return Icon.FromHandle(bmp.GetHicon());
        }

        // ---------- 配置 <-> 界面 ----------

        private void LoadFromCfg()
        {
            _fHotspot.Text = _cfg.HotspotSsid;
            _fCampus.Text = _cfg.CampusSsid;
            _fAuthUrl.Text = _cfg.AuthUrl;
            _fUser.Text = _cfg.Username;
            _fPwd.Text = _cfg.Password;
            _fKeywords.Text = _cfg.ButtonKeywords;
            _fTime.Text = _cfg.RunAtBeijing;
            _tAutoStart.Checked = _cfg.AutoStart;
            _tTask.Checked = _cfg.UseScheduledTask;
            _tWeekdays.Checked = _cfg.WeekdaysOnly;
            _tDry.Checked = _cfg.DryRun;
            _tKeepProxyOff.Checked = !_cfg.RestoreProxyOnFailure;
            _tFallback.Checked = _cfg.FallbackToHotspotOnFailure;
            _tWired.Checked = _cfg.UseWired;
        }

        private void SaveSettings()
        {
            string time = _fTime.Text.Trim();
            if (!BeijingSchedule.TryParseTime(time, out int h, out int m))
            {
                MessageBox.Show(this, "执行时间格式应为 HH:mm（如 06:05）", "daydaystart",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _cfg.HotspotSsid = _fHotspot.Text.Trim();
            _cfg.CampusSsid = _fCampus.Text.Trim();
            _cfg.AuthUrl = _fAuthUrl.Text.Trim();
            _cfg.Username = _fUser.Text.Trim();
            _cfg.Password = _fPwd.Text;           // DPAPI 加密保存
            _cfg.ButtonKeywords = string.IsNullOrWhiteSpace(_fKeywords.Text)
                ? "登录,login,确定" : _fKeywords.Text.Trim();
            _cfg.RunAtBeijing = $"{h:00}:{m:00}";
            _cfg.AutoStart = _tAutoStart.Checked;
            _cfg.UseScheduledTask = _tTask.Checked;
            _cfg.WeekdaysOnly = _tWeekdays.Checked;
            _cfg.DryRun = _tDry.Checked;
            _cfg.RestoreProxyOnFailure = !_tKeepProxyOff.Checked;
            _cfg.FallbackToHotspotOnFailure = _tFallback.Checked;
            _cfg.UseWired = _tWired.Checked;
            _cfg.Save();

            TaskSchedule.ApplyAutoStart(_cfg.AutoStart);

            if (_cfg.UseScheduledTask)
            {
                bool ok = TaskSchedule.Register(_cfg, out string msg);
                Logger.Log(ok ? LogKind.Ok : LogKind.Warn, msg);
            }
            else
            {
                TaskSchedule.Unregister(out string msg);
                Logger.Log(LogKind.Info, msg);
            }

            Logger.Log(LogKind.Ok, $"设置已保存 · {(_cfg.WeekdaysOnly ? "每周一至五" : "每天")}（北京时间）{_cfg.RunAtBeijing} 执行" +
                (_cfg.DryRun ? " · 演练模式" : ""));
            UpdateStatusUI();
        }

        // ---------- 调度 ----------

        private void OnTick(object sender, EventArgs e)
        {
            // 底部时钟
            _lbFooter.Text = $"北京时间 {BeijingSchedule.NowBeijing:HH:mm:ss}   ·   " +
                             $"本地时间 {DateTime.Now:HH:mm:ss}（{TimeZoneInfo.Local.Id}）";

            BeijingSchedule.TryParseTime(_cfg.RunAtBeijing, out int h, out int m);

            if (Runner.IsRunning)
            {
                _lbCountdown.Text = "执行中…";
                _lbCountdown.ForeColor = Theme.Running;
                _lbNextDate.Text = "正在按流程切换网络并完成认证";
            }
            else
            {
                var next = BeijingSchedule.NextRunUtc(h, m, _cfg.WeekdaysOnly);
                var remain = next - DateTime.UtcNow;
                if (remain < TimeSpan.Zero) remain = TimeSpan.Zero;
                _lbCountdown.Text = $"{(int)remain.TotalHours:00}:{remain.Minutes:00}:{remain.Seconds:00}";
                _lbCountdown.ForeColor = Theme.Text;

                var bj = next + BeijingSchedule.BeijingOffset;
                string week = "日一二三四五六"[(int)bj.DayOfWeek].ToString();
                _lbNextDate.Text = $"北京时间 {bj:MM-dd}（周{week}）{bj:HH:mm}   ·   本地 {next.ToLocalTime():MM-dd HH:mm}";

                // 进度环：从上次目标到下次目标的进度
                var last = BeijingSchedule.LastTargetUtc(DateTime.UtcNow, h, m, _cfg.WeekdaysOnly);
                double total = (next - last).TotalMinutes;
                _ring.Value = total > 0 ? (float)Math.Clamp(1 - remain.TotalMinutes / total, 0, 1) : 0f;
                _ring.CenterText = remain.TotalHours >= 24
                    ? $"{(int)remain.TotalDays}天{remain.Hours:0}时"
                    : $"{(int)remain.TotalHours:00}:{remain.Minutes:00}";
            }

            // 托盘提示
            if (++_trayTick % 15 == 0)
            {
                try
                {
                    var next = BeijingSchedule.NextRunUtc(h, m, _cfg.WeekdaysOnly);
                    var remain = next - DateTime.UtcNow;
                    _tray.Text = $"daydaystart · {(_cfg.WeekdaysOnly ? "工作日 " : "每天 ")}{_cfg.RunAtBeijing}（北京时间）· " +
                                 $"还剩 {(int)remain.TotalHours}小时{remain.Minutes}分";
                }
                catch { }
            }

            UpdateStatusUI();

            // 启动项运行状态（每 2 秒刷新一次，保留列表选中）
            if (++_startupTick % 2 == 0)
            {
                try { UpdateStartupStatuses(); } catch { }
            }

            // 滞留模式监视器：校园网未认证时每 30 秒探测一次，
            // 认证成功自动恢复代理；每 10 分钟自动重试一次认证（≤6 次）
            if (++_watchTick % 30 == 0 && _state.Stranded && !Runner.IsRunning)
            {
                Task.Run(() => { try { WatchStranded(); } catch { } });
            }

            // 调度触发（含错过补偿）
            if (!Runner.IsRunning &&
                BeijingSchedule.IsDue(DateTime.UtcNow, GetHour(), GetMinute(), _cfg.MissedGraceMinutes, _state, _cfg.WeekdaysOnly))
            {
                AppendLog(LogKind.Step, "到达计划时间（或补偿窗口），自动开始执行");
                StartRun(false);
            }

            // 计划任务/第二次启动实例发来的“立即执行”信号
            if (!Runner.IsRunning && Program.RequestedRunNow)
            {
                Program.RequestedRunNow = false;
                AppendLog(LogKind.Step, "收到计划任务信号，立即开始执行");
                StartRun(false);
            }

            // 运行结束检测 → 刷新 + 气泡通知
            if (_wasRunning && !Runner.IsRunning)
            {
                RefreshLastLabel();
                string st = _state.LastStatus;
                string msg = st == "success" ? $"✅ {_state.LastResult}"
                           : st == "skipped" ? $"ℹ️ {_state.LastResult}"
                           : $"❌ {_state.LastResult}";
                _tray.BalloonTipTitle = "daydaystart";
                _tray.BalloonTipText = msg;
                _tray.BalloonTipIcon = st == "fail" ? ToolTipIcon.Warning : ToolTipIcon.Info;
                _tray.ShowBalloonTip(6000);
            }
            _wasRunning = Runner.IsRunning;
        }

        private int GetHour() { BeijingSchedule.TryParseTime(_cfg.RunAtBeijing, out int h, out _); return h; }
        private int GetMinute() { BeijingSchedule.TryParseTime(_cfg.RunAtBeijing, out _, out int m); return m; }

        private void UpdateStatusUI()
        {
            if (Runner.IsRunning) _pill.Set("执行中", Theme.Running);
            else if (_state.LastStatus == "success") _pill.Set("上次成功", Theme.Ok);
            else if (_state.LastStatus == "skipped") _pill.Set("已跳过", Theme.Sub);
            else if (_state.LastStatus == "fail") _pill.Set("上次失败", Theme.Err);
            else _pill.Set("待命", Theme.Accent);
            _btnRun.Enabled = !Runner.IsRunning;
            RefreshLastLabel();
        }

        private void RefreshLastLabel()
        {
            string when = _state.LastRunAtUtc == DateTime.MinValue ? "—" : _state.LastRunAtUtc.ToLocalTime().ToString("MM-dd HH:mm");
            _lbLast.Text = _state.LastStatus.Length == 0
                ? "—"
                : $"{when} · {(_state.LastStatus == "success" ? "✅ " : _state.LastStatus == "skipped" ? "⏭ " : "❌ ")}{_state.LastResult}";
            _lbLast.ForeColor = _state.LastStatus == "fail" ? Theme.Err : Theme.Sub;
        }

        private void StartRun(bool manual)
        {
            if (Runner.IsRunning)
            {
                AppendLog(LogKind.Warn, "已有任务在执行中");
                return;
            }
            if (manual) SaveSettingsSilent();
            UpdateStatusUI();
            Runner.RunInBackground(_cfg, _state, manual);
        }

        /// <summary>执行前静默保存当前界面配置（不弹窗、不动计划任务）。</summary>
        private void SaveSettingsSilent()
        {
            try
            {
                if (BeijingSchedule.TryParseTime(_fTime.Text.Trim(), out int h, out int m))
                    _cfg.RunAtBeijing = $"{h:00}:{m:00}";
                _cfg.HotspotSsid = _fHotspot.Text.Trim();
                _cfg.CampusSsid = _fCampus.Text.Trim();
                _cfg.AuthUrl = _fAuthUrl.Text.Trim();
                _cfg.Username = _fUser.Text.Trim();
                _cfg.Password = _fPwd.Text;
                _cfg.ButtonKeywords = string.IsNullOrWhiteSpace(_fKeywords.Text) ? "登录,login,确定" : _fKeywords.Text.Trim();
                _cfg.WeekdaysOnly = _tWeekdays.Checked;
                _cfg.DryRun = _tDry.Checked;
                _cfg.FallbackToHotspotOnFailure = _tFallback.Checked;
                _cfg.RestoreProxyOnFailure = !_tKeepProxyOff.Checked;
                _cfg.UseWired = _tWired.Checked;
                _cfg.Save();
            }
            catch { }
        }

        // ---------- 滞留模式监视 ----------

        /// <summary>
        /// 热点消失且认证失败时保持校园网连接的看护：探测到认证成功立即恢复代理；
        /// 每 10 分钟自动重试一次 Edge 认证（≤6 次）。
        /// </summary>
        private void WatchStranded()
        {
            if (PortalProbe.CheckOnline(_cfg.VerifyUrl, out _))
            {
                ProxyCtl.EnableDefault(_state);
                _state.Stranded = false;
                _state.RetryCount = 0;
                _state.Save();
                Logger.Log(LogKind.Ok, "[滞留] 检测到校园网已完成认证，代理已自动恢复");
                BeginInvoke(new Action(() =>
                {
                    _tray.BalloonTipTitle = "daydaystart";
                    _tray.BalloonTipText = "校园网已认证，代理已自动恢复";
                    _tray.BalloonTipIcon = ToolTipIcon.Info;
                    _tray.ShowBalloonTip(5000);
                }));
                UpdateStatusUI();
                return;
            }

            if (_state.RetryCount >= 6) return;
            if ((DateTime.UtcNow - _state.LastRunAtUtc).TotalMinutes < 10) return;
            _state.RetryCount++;
            _state.Save();

            if (_cfg.UseWired)
            {
                Logger.Log(LogKind.Step, $"[滞留] 自动重试有线认证（第 {_state.RetryCount}/6 次）…");
                bool okw = WiredCtl.EnsureOnline(_cfg, DateTime.UtcNow.AddSeconds(90), m => Logger.Log(LogKind.Info, m));
                if (okw && PortalProbe.CheckOnline(_cfg.VerifyUrl, out _))
                {
                    ProxyCtl.EnableDefault(_state);
                    _state.Stranded = false;
                    _state.RetryCount = 0;
                    _state.Save();
                    Logger.Log(LogKind.Ok, "[滞留] 认证成功，代理已自动恢复");
                }
                return;
            }

            string portal = !string.IsNullOrEmpty(_state.LastPortalUrl)
                ? _state.LastPortalUrl
                : PortalProbe.DetectPortalUrlWithRetry(_cfg.VerifyUrl, 2, 3000, out _);
            if (portal == null)
            {
                Logger.Log(LogKind.Warn, "[滞留] 未能获得认证页地址，10 分钟后再次尝试");
                return;
            }
            Logger.Log(LogKind.Step, $"[滞留] 自动重试认证（第 {_state.RetryCount}/6 次）…");
            bool ok = EdgeAuth.Authenticate(_cfg, portal,
                m => Logger.Log(LogKind.Info, m),
                () => PortalProbe.CheckOnline(_cfg.VerifyUrl, out _),
                DateTime.UtcNow.AddMinutes(8));
            if (ok && PortalProbe.CheckOnline(_cfg.VerifyUrl, out _))
            {
                ProxyCtl.EnableDefault(_state);
                _state.Stranded = false;
                _state.RetryCount = 0;
                _state.Save();
                Logger.Log(LogKind.Ok, "[滞留] 认证成功，代理已自动恢复");
            }
        }

        // ---------- 启动项 ----------

        /// <summary>按配置重建列表（添加/移除后调用；保留不了选中项）。</summary>
        private void RebuildStartupList()
        {
            _lvStartup.BeginUpdate();
            _lvStartup.Items.Clear();
            foreach (var it in _cfg.StartupItems)
            {
                bool run = LaunchList.IsRunning(it);
                var lvi = new ListViewItem(run ? "● 运行中" : "○ 未运行")
                {
                    ForeColor = run ? Theme.Ok : Theme.SubDim,
                    UseItemStyleForSubItems = false,
                    Tag = it
                };
                lvi.SubItems.Add(it.Name).ForeColor = Theme.Text;
                lvi.SubItems.Add(it.Path).ForeColor = Theme.Sub;
                _lvStartup.Items.Add(lvi);
            }
            _lvStartup.EndUpdate();
            _lbStartupEmpty.Visible = _cfg.StartupItems.Count == 0;
            _lbStartupEmpty.BringToFront();
        }

        /// <summary>仅刷新运行状态列（定时器用，保留选中）。</summary>
        private void UpdateStartupStatuses()
        {
            for (int i = 0; i < _lvStartup.Items.Count && i < _cfg.StartupItems.Count; i++)
            {
                var it = _cfg.StartupItems[i];
                var lvi = _lvStartup.Items[i];
                bool run = LaunchList.IsRunning(it);
                string text = run ? "● 运行中" : "○ 未运行";
                if (lvi.Text != text)
                {
                    lvi.Text = text;
                    lvi.ForeColor = run ? Theme.Ok : Theme.SubDim;
                }
            }
        }

        private void AddStartupItem()
        {
            using var dlg = new OpenFileDialog
            {
                Title = "选择要加入启动项的程序",
                Filter = "程序 (*.exe;*.lnk)|*.exe;*.lnk|所有文件 (*.*)|*.*"
            };
            if (dlg.ShowDialog(this) != DialogResult.OK) return;

            string path = dlg.FileName;
            if (_cfg.StartupItems.Any(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                AppendLog(LogKind.Warn, $"[启动项] “{Path.GetFileName(path)}”已在清单中，未重复添加");
                return;
            }
            _cfg.StartupItems.Add(new StartupItem
            {
                Name = Path.GetFileNameWithoutExtension(path),
                Path = path
            });
            _cfg.Save();
            RebuildStartupList();
            AppendLog(LogKind.Ok, $"[启动项] 已添加“{Path.GetFileNameWithoutExtension(path)}”（共 {_cfg.StartupItems.Count} 项）");
        }

        private void RemoveSelectedStartupItems()
        {
            if (_lvStartup.SelectedItems.Count == 0)
            {
                AppendLog(LogKind.Info, "[启动项] 请先在列表中选择要移除的程序");
                return;
            }
            var removing = _lvStartup.SelectedItems.Cast<ListViewItem>()
                .Select(l => (StartupItem)l.Tag).ToList();
            foreach (var it in removing) _cfg.StartupItems.Remove(it);
            _cfg.Save();
            RebuildStartupList();
            AppendLog(LogKind.Ok, $"[启动项] 已移除 {removing.Count} 项（剩 {_cfg.StartupItems.Count} 项）");
        }

        private void LaunchAllStartupItems()
        {
            if (_cfg.StartupItems.Count == 0) { AppendLog(LogKind.Info, "[启动项] 清单为空"); return; }
            AppendLog(LogKind.Step, $"[启动项] 一键开启（{_cfg.StartupItems.Count} 项）…");
            int started = 0, skipped = 0;
            foreach (var it in _cfg.StartupItems)
            {
                if (LaunchList.IsRunning(it)) { skipped++; continue; }
                if (LaunchList.Launch(it, _ => { })) started++;
            }
            AppendLog(LogKind.Ok, $"[启动项] 开启完成：新启动 {started} 项，已在运行 {skipped} 项");
        }

        private void CloseAllStartupItems()
        {
            if (_cfg.StartupItems.Count == 0) { AppendLog(LogKind.Info, "[启动项] 清单为空"); return; }
            AppendLog(LogKind.Step, "[启动项] 一键关闭（仅已启动的）…");
            int closed = 0, idle = 0;
            foreach (var it in _cfg.StartupItems)
            {
                if (!LaunchList.IsRunning(it)) { idle++; continue; }
                LaunchList.Close(it, _ => { });
                closed++;
            }
            AppendLog(LogKind.Ok, $"[启动项] 关闭完成：关闭 {closed} 项，本就未运行 {idle} 项");
        }

        // ---------- 日志 ----------

        private void AppendLog(LogKind kind, string msg)
        {
            try
            {
                _logBox.SelectionStart = _logBox.TextLength;
                _logBox.SelectionLength = 0;
                _logBox.SelectionColor = Theme.SubDim;
                _logBox.AppendText($"{DateTime.Now:HH:mm:ss}  ");

                _logBox.SelectionColor = kind switch
                {
                    LogKind.Ok => Theme.Ok,
                    LogKind.Warn => Theme.Warn,
                    LogKind.Err => Theme.Err,
                    LogKind.Step => Theme.Accent,
                    _ => Theme.Sub
                };
                _logBox.AppendText(msg + "\n");
                _logBox.SelectionStart = _logBox.TextLength;
                _logBox.ScrollToCaret();
            }
            catch { }
        }

        // ---------- 托盘 ----------

        private void HideToTray()
        {
            Hide();
            _tray.BalloonTipTitle = "daydaystart";
            _tray.BalloonTipText = "已最小化到托盘，将在北京时间 " + _cfg.RunAtBeijing + " 自动执行";
            _tray.BalloonTipIcon = ToolTipIcon.Info;
            _tray.ShowBalloonTip(2500);
        }

        private void ShowFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        private bool _exiting;

        private void ExitApp()
        {
            _exiting = true;
            _tray.Visible = false;
            _uiTimer?.Stop();
            Application.Exit();
        }

        // ---------- 截图模式 ----------

        private void DoShot()
        {
            try
            {
                Application.DoEvents();
                Thread.Sleep(700);
                Application.DoEvents();
                using var bmp = Native.CaptureWindow(this);
                bmp.Save(ShotPath, System.Drawing.Imaging.ImageFormat.Png);
                AppendLog(LogKind.Ok, "截图已保存：" + ShotPath);
            }
            catch (Exception ex)
            {
                try { File.AppendAllText(ShotPath + ".err.txt", ex.ToString()); } catch { }
            }
            finally
            {
                BeginInvoke(new Action(() => { _exiting = true; Application.Exit(); }));
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.EnableDarkTitleBar(this);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            using var b = new LinearGradientBrush(ClientRectangle, Theme.BgTop, Theme.Bg, 90f);
            g.FillRectangle(b, ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            // 头部日出图标 + 品牌名
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.DrawSunrise(g, new Rectangle(24, 14, 44, 44), Theme.Bg, true);
            TextRenderer.DrawText(g, "daydaystart", Theme.Display, new Point(82, 14), Theme.Text);
            TextRenderer.DrawText(g,
                _cfg.WeekdaysOnly ? "工作日早上自动切换校园网并完成认证" : "每天自动切换校园网并完成认证",
                Theme.Body, new Point(84, 48), Theme.Sub);
        }
    }
}
