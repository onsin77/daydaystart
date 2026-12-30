using System;
using Microsoft.Win32;

namespace daydaystart
{
    public class ProxySnapshot
    {
        public bool Enabled;
        public string Server = "";
        public string Override = "";
        public string AutoConfig = "";
        public bool HasAutoConfig;
        public override string ToString() => $"ProxyEnable={Enabled}, ProxyServer={Server}, PAC={(HasAutoConfig ? AutoConfig : "无")}";
    }

    /// <summary>
    /// 系统代理开关（HKCU\...\Internet Settings）。
    /// 校园网认证页无法经代理打开，因此认证前临时关闭、完成后精确还原。
    /// </summary>
    public static class ProxyCtl
    {
        private const string KeyPath = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";

        public static ProxySnapshot Snapshot()
        {
            var snap = new ProxySnapshot();
            using (var key = Registry.CurrentUser.OpenSubKey(KeyPath))
            {
                if (key == null) return snap;
                snap.Enabled = ((int)(key.GetValue("ProxyEnable", 0) ?? 0)) == 1;
                snap.Server = (key.GetValue("ProxyServer") as string) ?? "";
                snap.Override = (key.GetValue("ProxyOverride") as string) ?? "";
                snap.AutoConfig = (key.GetValue("AutoConfigURL") as string) ?? "";
                snap.HasAutoConfig = !string.IsNullOrEmpty(snap.AutoConfig);
            }
            return snap;
        }

        /// <summary>关闭系统代理（保留 ProxyServer 值；PAC 临时移除，还原时恢复）。</summary>
        public static void Disable(ProxySnapshot snap)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(KeyPath, true))
            {
                if (key == null) throw new InvalidOperationException("无法打开注册表 Internet Settings");
                key.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
                if (snap.HasAutoConfig)
                {
                    try { key.DeleteValue("AutoConfigURL", false); } catch { }
                }
            }
            Native.NotifyProxyChanged();
        }

        /// <summary>按快照还原系统代理。</summary>
        public static void Restore(ProxySnapshot snap)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(KeyPath, true))
            {
                if (key == null) return;
                key.SetValue("ProxyEnable", snap.Enabled ? 1 : 0, RegistryValueKind.DWord);
                if (snap.HasAutoConfig) key.SetValue("AutoConfigURL", snap.AutoConfig, RegistryValueKind.String);
            }
            Native.NotifyProxyChanged();
        }

        /// <summary>手动恢复：把代理设回“启用 + 已知服务器值”（用于失败后的托盘操作）。</summary>
        public static void EnableDefault(RunState state)
        {
            using (var key = Registry.CurrentUser.OpenSubKey(KeyPath, true))
            {
                if (key == null) return;
                key.SetValue("ProxyEnable", 1, RegistryValueKind.DWord);
                if (!string.IsNullOrEmpty(state.SavedProxyServer))
                    key.SetValue("ProxyServer", state.SavedProxyServer, RegistryValueKind.String);
                if (!string.IsNullOrEmpty(state.SavedAutoConfig))
                    key.SetValue("AutoConfigURL", state.SavedAutoConfig, RegistryValueKind.String);
            }
            Native.NotifyProxyChanged();
        }

        /// <summary>仅读取当前是否启用（界面显示用）。</summary>
        public static bool IsEnabled() => Snapshot().Enabled;
    }
}
