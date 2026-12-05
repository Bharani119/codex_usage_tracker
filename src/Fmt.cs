using System;
using System.Globalization;

namespace CodexUsageTray
{
    static class Fmt
    {
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static string Percent(double value)
        {
            return Math.Round(value).ToString(Inv);
        }

        public static string ResetTime(Limit limit, DateTimeOffset now)
        {
            DateTimeOffset reset = limit.ResetsAt.Value;
            DateTime local = reset.LocalDateTime;
            bool showDay = limit.Window >= TimeSpan.FromDays(1) || local.Date != now.LocalDateTime.Date;
            string day = reset - now < TimeSpan.FromDays(6) ? "ddd" : "d MMM";
            return showDay ? local.ToString(day) + " " + local.ToString("t") : local.ToString("t");
        }

        public static string WindowName(TimeSpan? window, string fallback)
        {
            if (!window.HasValue) return fallback;
            long minutes = (long)window.Value.TotalMinutes;
            if (minutes == 7 * 24 * 60) return "Weekly";
            if (minutes % (24 * 60) == 0) return (minutes / (24 * 60)).ToString(Inv) + "-day";
            if (minutes % 60 == 0) return (minutes / 60).ToString(Inv) + "-hour";
            return minutes.ToString(Inv) + "-minute";
        }

        public static string Duration(TimeSpan time, bool roundUp)
        {
            long minutes = (long)(roundUp ? Math.Ceiling(time.TotalMinutes) : time.TotalMinutes);
            if (minutes >= 24 * 60)
            {
                long days = minutes / (24 * 60), hours = minutes / 60 % 24;
                return hours == 0 ? days.ToString(Inv) + "d" : string.Format(Inv, "{0}d {1:00}h", days, hours);
            }
            if (minutes >= 60)
            {
                long hours = minutes / 60, remainder = minutes % 60;
                return remainder == 0 ? hours.ToString(Inv) + "h" : string.Format(Inv, "{0}h {1:00}m", hours, remainder);
            }
            return minutes.ToString(Inv) + "m";
        }
    }
}
