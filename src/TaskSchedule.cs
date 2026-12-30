using System;
using System.Diagnostics;
using System.Text;

namespace daydaystart
{
    /// <summary>
    /// 系统计划任务：以 UTC 固定时刻触发（如 22:05Z ≡ 北京 06:05），
    /// 不受本机时区/夏令时影响，且支持从睡眠中唤醒电脑。
    /// </summary>
    public static class TaskSchedule
    {
        private const string TaskName = "daydaystart";

        private static (int code, string output) RunPS(string script)
        {
            string b64 = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo("powershell.exe",
                $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand {b64}")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(60000);
            return (p.ExitCode, output.Trim());
        }

        private static string BuildScript(AppConfig cfg)
        {
            if (!BeijingSchedule.TryParseTime(cfg.RunAtBeijing, out int hour, out int minute))
            { hour = 6; minute = 5; }
            // 下一次触发点（北京工作日早上 → UTC 22:05Z 左右），作为 StartBoundary（Z 后缀 = UTC，不受本机时区/夏令时影响）
            DateTime utc = BeijingSchedule.UtcTargetFor(DateTime.UtcNow.AddMilliseconds(1), hour, minute, cfg.WeekdaysOnly);
            string isoZ = utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

            // 北京周一至周五 06:05 = UTC 周日至周四 22:05Z（本机为西半球时区，UTC 星期与本地星期在该时刻一致）
            string triggerLine = cfg.WeekdaysOnly
                ? "$tr = New-ScheduledTaskTrigger -Weekly -DaysOfWeek Sunday,Monday,Tuesday,Wednesday,Thursday -At ([datetime]'2026-01-01T00:00:00')"
                : "$tr = New-ScheduledTaskTrigger -Daily -At ([datetime]'2026-01-01T00:00:00')";
            string desc = cfg.WeekdaysOnly
                ? "daydaystart：工作日（周一至周五）北京时间早上自动切换校园网并认证"
                : "daydaystart：每天北京时间自动切换校园网并认证";

            string exe = Environment.ProcessPath ?? AppContext.BaseDirectory + "daydaystart.exe";
            exe = exe.Replace("'", "''");

            return $@"
$ErrorActionPreference = 'Stop'
$exe = '{exe}'
$act = New-ScheduledTaskAction -Execute $exe -Argument '--run-now --silent' -WorkingDirectory (Split-Path $exe)
{triggerLine}
$tr.StartBoundary = '{isoZ}'
$tr.ExecutionTimeLimit = 'PT2H'
$set = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -WakeToRun
Register-ScheduledTask -TaskName '{TaskName}' -Action $act -Trigger $tr -Settings $set -Description '{desc}' -Force | Out-Null
Write-Output 'OK'
";
        }

        public static bool IsRegistered()
        {
            try
            {
                var (code, output) = RunPS(
                    $"if (Get-ScheduledTask -TaskName '{TaskName}' -ErrorAction SilentlyContinue) {{ Write-Output 'YES' }} else {{ Write-Output 'NO' }}");
                return output.Contains("YES");
            }
            catch { return false; }
        }

        public static bool Register(AppConfig cfg, out string message)
        {
            try
            {
                var (code, output) = RunPS(BuildScript(cfg));
                message = code == 0 && output.Contains("OK") ? "已注册系统计划任务（可从睡眠唤醒）" : "注册计划任务失败：" + output;
                return code == 0 && output.Contains("OK");
            }
            catch (Exception ex)
            {
                message = "注册计划任务异常：" + ex.Message;
                return false;
            }
        }

        public static bool Unregister(out string message)
        {
            try
            {
                RunPS($"Unregister-ScheduledTask -TaskName '{TaskName}' -Confirm:$false -ErrorAction SilentlyContinue");
                message = "已移除系统计划任务";
                return true;
            }
            catch (Exception ex)
            {
                message = "移除计划任务异常：" + ex.Message;
                return false;
            }
        }

        /// <summary>开机自启（HKCU Run 键）。</summary>
        public static void ApplyAutoStart(bool on)
        {
            try
            {
                using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                if (k == null) return;
                if (on) k.SetValue("daydaystart", $"\"{System.Windows.Forms.Application.ExecutablePath}\" --minimized");
                else { try { k.DeleteValue("daydaystart", false); } catch { } }
            }
            catch { }
        }
    }
}
