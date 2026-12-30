using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace daydaystart
{
    /// <summary>
    /// 启动项管理：按清单启动 / 关闭程序。
    /// 进程匹配优先比对完整路径（避免误关同名进程）；路径不可读（权限）时按名称匹配。
    /// .lnk 快捷方式通过 WScript.Shell COM 解析出真实目标。
    /// </summary>
    public static class LaunchList
    {
        /// <summary>解析 .lnk 的真实目标路径；非 lnk 或解析失败返回原路径。</summary>
        private static string ResolveTarget(string path)
        {
            if (!path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return path;
            try
            {
                var wshType = Type.GetTypeFromProgID("WScript.Shell");
                if (wshType == null) return path;
                object wsh = Activator.CreateInstance(wshType);
                try
                {
                    object sc = wsh.GetType().InvokeMember("CreateShortcut",
                        System.Reflection.BindingFlags.InvokeMethod, null, wsh, new object[] { path });
                    try
                    {
                        string target = (string)sc.GetType().InvokeMember("TargetPath",
                            System.Reflection.BindingFlags.GetProperty, null, sc, null);
                        return string.IsNullOrEmpty(target) ? path : target;
                    }
                    finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(sc); }
                }
                finally { System.Runtime.InteropServices.Marshal.ReleaseComObject(wsh); }
            }
            catch { return path; }
        }

        private static string TargetPathOf(StartupItem it)
        {
            try { return Path.GetFullPath(ResolveTarget(it.Path ?? "")); }
            catch { return it.Path ?? ""; }
        }

        /// <summary>
        /// 找到与启动项对应的运行中进程。
        /// 优先按完整路径精确匹配；一个都没匹配到时按名称兜底——
        /// 覆盖商店应用（如 Win11 记事本：C:\Windows\notepad.exe 只是执行别名，
        /// 真实进程在 WindowsApps 下，路径对不上）。
        /// </summary>
        public static List<Process> FindMatching(StartupItem it)
        {
            string target = TargetPathOf(it);
            string procName = Path.GetFileNameWithoutExtension(target);
            if (string.IsNullOrEmpty(procName)) return new List<Process>();

            var byName = Process.GetProcessesByName(procName);
            var strict = new List<Process>();
            foreach (var p in byName)
            {
                try
                {
                    string main = p.MainModule?.FileName;
                    if (!string.IsNullOrEmpty(main) &&
                        string.Equals(Path.GetFullPath(main), target, StringComparison.OrdinalIgnoreCase))
                        strict.Add(p);
                }
                catch { /* 路径不可读，交给名称兜底 */ }
            }
            if (strict.Count > 0) return strict;

            // 名称兜底（商店应用别名 / 权限不可读）
            return byName.ToList();
        }

        public static bool IsRunning(StartupItem it)
        {
            var list = FindMatching(it);
            foreach (var p in list) p.Dispose();
            return list.Count > 0;
        }

        /// <summary>启动一个启动项（已在运行则跳过）。返回是否“处于运行/已启动”状态。</summary>
        public static bool Launch(StartupItem it, Action<string> log)
        {
            if (string.IsNullOrWhiteSpace(it.Path) || !File.Exists(it.Path))
            {
                log($"[启动项] 找不到“{it.Path}”，已跳过");
                return false;
            }
            if (IsRunning(it))
            {
                log($"[启动项] “{it.Name}”已在运行，跳过开启");
                return true;
            }
            try
            {
                var psi = new ProcessStartInfo(it.Path)
                {
                    UseShellExecute = true,
                    WorkingDirectory = Path.GetDirectoryName(it.Path) ?? ""
                };
                Process.Start(psi);
                log($"[启动项] 已启动“{it.Name}”");
                return true;
            }
            catch (Exception ex)
            {
                log($"[启动项] 启动“{it.Name}”失败：{ex.Message}");
                return false;
            }
        }

        /// <summary>关闭一个启动项对应的进程：先温和关闭窗口，3 秒未退出再强制结束。</summary>
        public static void Close(StartupItem it, Action<string> log)
        {
            var procs = FindMatching(it);
            if (procs.Count == 0) return;

            foreach (var p in procs)
            {
                try { p.CloseMainWindow(); } catch { }
            }

            var deadline = DateTime.UtcNow.AddSeconds(3);
            while (DateTime.UtcNow < deadline)
            {
                bool alive = false;
                foreach (var p in procs)
                {
                    try { if (!p.HasExited) alive = true; } catch { }
                }
                if (!alive) break;
                Thread.Sleep(300);
            }

            int forced = 0;
            foreach (var p in procs)
            {
                try { if (!p.HasExited) { p.Kill(); forced++; } } catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            log($"[启动项] 已关闭“{it.Name}”" + (forced > 0 ? $"（{forced} 个进程被强制结束）" : ""));
        }
    }
}
