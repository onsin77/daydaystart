using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace daydaystart
{
    /// <summary>启动项清单条目（手动一键开启/关闭，与定时任务无关）。</summary>
    public class StartupItem
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
    }

    /// <summary>用户配置，持久化到 %APPDATA%\daydaystart\config.json。</summary>
    public class AppConfig
    {
        public string HotspotSsid { get; set; } = "王泽楷的iPhone";
        public string CampusSsid { get; set; } = "scut-student";

        /// <summary>认证页地址；留空则自动探测（302 重定向）。</summary>
        public string AuthUrl { get; set; } = "";

        /// <summary>认证账号；留空则依赖 Edge 已保存的自动填充。</summary>
        public string Username { get; set; } = "";

        /// <summary>认证密码，DPAPI 加密后存于 PasswordEnc；留空依赖 Edge 自动填充。</summary>
        public string PasswordEnc { get; set; } = "";

        /// <summary>提交按钮匹配关键词（逗号分隔，不区分大小写）。</summary>
        public string ButtonKeywords { get; set; } = "登录,login,log in,sign in,确定,connect,认证,上线";

        /// <summary>每日执行时间（北京时间 HH:mm）。</summary>
        public string RunAtBeijing { get; set; } = "06:05";

        /// <summary>仅周一至周五执行（周六、周日跳过）。</summary>
        public bool WeekdaysOnly { get; set; } = true;

        /// <summary>错过执行（睡眠/关机）后的补偿窗口（分钟）。</summary>
        public int MissedGraceMinutes { get; set; } = 180;

        /// <summary>认证失败时是否仍然恢复代理（false = 保持关闭，便于手动完成认证）。</summary>
        public bool RestoreProxyOnFailure { get; set; } = false;

        /// <summary>认证失败时自动回退到手机热点保持联网（补偿窗口内还会自动重试，最多 3 次）。</summary>
        public bool FallbackToHotspotOnFailure { get; set; } = true;

        /// <summary>有线模式：断开热点后关闭 WiFi，改走有线网（以太网），并等待/触发有线认证。</summary>
        public bool UseWired { get; set; } = false;

        /// <summary>有线认证客户端路径（学校 Dr.COM 的 DrClient.exe）；留空自动探测。</summary>
        public string DrClientPath { get; set; } = "";

        /// <summary>注册系统计划任务（UTC 固定触发，可从睡眠唤醒电脑）。</summary>
        public bool UseScheduledTask { get; set; } = true;

        /// <summary>开机自启（HKCU Run 键，托盘常驻调度兜底）。</summary>
        public bool AutoStart { get; set; } = true;

        /// <summary>演练模式：不实际断网/切网/提交，只走流程。</summary>
        public bool DryRun { get; set; } = false;

        /// <summary>启动项清单（手动一键开启/关闭）。</summary>
        public List<StartupItem> StartupItems { get; set; } = new();

        /// <summary>Edge 路径；留空自动探测。</summary>
        public string EdgePath { get; set; } = "";

        /// <summary>联网验证探测地址（可直连时的标志响应）。</summary>
        public string VerifyUrl { get; set; } = "http://www.msftconnecttest.com/connecttest.txt";

        [JsonIgnore]
        public string Password
        {
            get { try { return Native.UnprotectString(PasswordEnc); } catch { return ""; } }
            set => PasswordEnc = string.IsNullOrEmpty(value) ? "" : Native.ProtectString(value);
        }

        // ---------------- 存取 ----------------

        [JsonIgnore] public string ConfigDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "daydaystart");

        [JsonIgnore] public string FilePath => Path.Combine(ConfigDir, "config.json");

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static AppConfig Load()
        {
            try
            {
                string path = new AppConfig().FilePath;
                if (File.Exists(path))
                {
                    var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(path), JsonOpts);
                    if (cfg != null) return cfg;
                }
            }
            catch { /* 损坏则用默认 */ }
            return new AppConfig();
        }

        public void Save()
        {
            Directory.CreateDirectory(ConfigDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOpts));
        }
    }

    /// <summary>运行状态（上次执行结果等），持久化到 state.json。</summary>
    public class RunState
    {
        public string LastRunBeijingDate { get; set; } = "";   // yyyy-MM-dd（北京日期）
        public DateTime LastRunAtUtc { get; set; } = DateTime.MinValue;
        public string LastResult { get; set; } = "";          // 摘要文本
        public string LastStatus { get; set; } = "";          // success / fail / ""

        // 代理快照（关闭代理前保存，供“恢复代理”使用）
        public string SavedProxyServer { get; set; } = "";
        public string SavedAutoConfig { get; set; } = "";
        public bool SavedProxyEnabled { get; set; }

        // 中断自愈：执行期间标记；若进程崩溃/断电，下次启动按此恢复网络
        public bool InFlight { get; set; }
        public bool SwitchedAway { get; set; }

        // 滞留模式：热点已消失且认证未通过 → 保持校园网连接，程序自动重试认证
        public bool Stranded { get; set; }

        // 上次探测到的认证页地址（门户稳定，可直接复用，省去探测失败的风险）
        public string LastPortalUrl { get; set; } = "";

        // 认证失败回退热点后的自动重试计数（成功清零）
        public int RetryCount { get; set; }

        [JsonIgnore] public string FilePath => Path.Combine(new AppConfig().ConfigDir, "state.json");

        private static readonly JsonSerializerOptions JsonOpts = new()
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static RunState Load()
        {
            try
            {
                string path = new RunState().FilePath;
                if (File.Exists(path))
                {
                    var st = JsonSerializer.Deserialize<RunState>(File.ReadAllText(path), JsonOpts);
                    if (st != null) return st;
                }
            }
            catch { }
            return new RunState();
        }

        public void Save()
        {
            Directory.CreateDirectory(new AppConfig().ConfigDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOpts));
        }
    }
}
