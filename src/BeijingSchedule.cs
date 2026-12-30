using System;
using System.Globalization;

namespace daydaystart
{
    /// <summary>
    /// 以 UTC+8（北京固定无夏令时）为基准的调度。
    /// 触发点换算为 UTC 后是固定的 HH:mm（如 06:05 → 22:05Z），
    /// 因此无论本机处于什么时区/夏令时，都精确对应北京时间。
    /// </summary>
    public static class BeijingSchedule
    {
        public static readonly TimeSpan BeijingOffset = TimeSpan.FromHours(8);

        public static DateTime NowBeijing => DateTime.UtcNow + BeijingOffset;

        /// <summary>解析 "HH:mm"（北京时间），失败返回 null。</summary>
        public static bool TryParseTime(string text, out int hour, out int minute)
        {
            hour = 6; minute = 5;
            if (string.IsNullOrWhiteSpace(text)) return false;
            var m = System.Text.RegularExpressions.Regex.Match(text.Trim(), @"^(\d{1,2})[:：](\d{1,2})$");
            if (!m.Success) return false;
            int h = int.Parse(m.Groups[1].Value), mi = int.Parse(m.Groups[2].Value);
            if (h < 0 || h > 23 || mi < 0 || mi > 59) return false;
            hour = h; minute = mi;
            return true;
        }

        /// <summary>该 UTC 目标时刻对应的北京日期是否为周六/周日。</summary>
        public static bool IsWeekendBeijing(DateTime utcTarget)
        {
            var dow = (utcTarget + BeijingOffset).DayOfWeek;
            return dow == DayOfWeek.Saturday || dow == DayOfWeek.Sunday;
        }

        /// <summary>给定 UTC 时间对应的下一次触发 UTC 时刻（跳过已过时刻；weekdaysOnly 时跳过北京的周末）。</summary>
        public static DateTime UtcTargetFor(DateTime utcNow, int hour, int minute, bool weekdaysOnly)
        {
            // 北京 HH:mm → UTC = 北京 - 8h（可跨天，Date 归一化后等价）
            double targetUtcHours = hour - 8.0 + minute / 60.0;
            // 注意：加到当天 00:00Z 上可能落在前一天（如北京 06:05 → 前一天 22:05Z），需循环推进
            var t = utcNow.Date.AddHours(targetUtcHours);
            while (t <= utcNow || (weekdaysOnly && IsWeekendBeijing(t))) t = t.AddDays(1);
            return t;
        }

        /// <summary>下一次执行（UTC）。</summary>
        public static DateTime NextRunUtc(int hour, int minute, bool weekdaysOnly)
            => UtcTargetFor(DateTime.UtcNow, hour, minute, weekdaysOnly);

        /// <summary>最近一次已到来的目标时刻（UTC；weekdaysOnly 时向前跳过周末目标）。</summary>
        public static DateTime LastTargetUtc(DateTime utcNow, int hour, int minute, bool weekdaysOnly)
        {
            var next = UtcTargetFor(utcNow.AddMilliseconds(1), hour, minute, weekdaysOnly); // 严格大于 now 的
            var t = next.AddDays(-1);
            while (weekdaysOnly && IsWeekendBeijing(t)) t = t.AddDays(-1);
            return t;
        }

        /// <summary>
        /// 是否应当触发执行（含错过补偿）：now 落在 [target, target+grace] 内，
        /// 且该目标对应的北京日期尚未执行过。
        /// </summary>
        public static bool IsDue(DateTime utcNow, int hour, int minute, int graceMinutes, RunState state, bool weekdaysOnly)
        {
            var target = LastTargetUtc(utcNow, hour, minute, weekdaysOnly);
            if (utcNow < target || utcNow > target.AddMinutes(graceMinutes)) return false;
            string beijingDate = BeijingDateOf(target);
            return !string.Equals(beijingDate, state.LastRunBeijingDate, StringComparison.Ordinal);
        }

        /// <summary>目标时刻对应的北京日期（用于 LastRunBeijingDate 比对）。</summary>
        public static string BeijingDateOf(DateTime utcTarget)
            => (utcTarget + BeijingOffset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
