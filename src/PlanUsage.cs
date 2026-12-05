using System;
using System.Collections.Generic;
using System.Threading;

namespace CodexUsageTray
{
    class Limit
    {
        public long Percent;
        public TimeSpan? Window;
        public DateTimeOffset? ResetsAt;

        public bool HasReset(DateTimeOffset now)
        {
            return ResetsAt.HasValue && ResetsAt.Value <= now;
        }

        public TimeSpan? ElapsedAt(DateTimeOffset now)
        {
            if (!Window.HasValue || !ResetsAt.HasValue || HasReset(now)) return null;
            TimeSpan elapsed = Window.Value - (ResetsAt.Value - now);
            return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
        }
    }

    class PlanUsage
    {
        public Limit Primary, Secondary;
        public DateTimeOffset Fetched;
    }

    // Only one worker polls at a time. The refresh interval is set by the UI thread.
    class PlanUsageClient
    {
        public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(3);
        // Allow for timer jitter so a slightly early tick doesn't skip a whole minute.
        static readonly TimeSpan Slack = TimeSpan.FromSeconds(5);

        long intervalTicks = DefaultInterval.Ticks;
        DateTimeOffset lastAttempt = DateTimeOffset.MinValue, backoffUntil = DateTimeOffset.MinValue;

        public PlanUsage Last { get; private set; }
        public string Error { get; private set; }
        public TimeSpan Interval
        {
            get { return TimeSpan.FromTicks(Interlocked.Read(ref intervalTicks)); }
            set { Interlocked.Exchange(ref intervalTicks, value.Ticks); }
        }

        public void Poll(bool force)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (!force && (now < lastAttempt + Interval - Slack || now < backoffUntil)) return;
            lastAttempt = now;
            try
            {
                Last = ParseUsage(CodexAppServer.ReadRateLimits());
                Error = null;
                backoffUntil = DateTimeOffset.MinValue;
            }
            catch (PlanUsageException ex)
            {
                Error = ex.Message;
                if (ex.RetryAfter.HasValue) backoffUntil = now + ex.RetryAfter.Value;
            }
        }

        static PlanUsage ParseUsage(Dictionary<string, object> result)
        {
            var byId = CodexAppServer.ObjectAt(result, "rateLimitsByLimitId");
            var limits = CodexAppServer.ObjectAt(byId, "codex") ?? CodexAppServer.ObjectAt(result, "rateLimits");
            if (limits == null) throw new PlanUsageException("Unexpected response from Codex");

            var primary = ParseLimit(CodexAppServer.ObjectAt(limits, "primary"));
            var secondary = ParseLimit(CodexAppServer.ObjectAt(limits, "secondary"));
            if (primary == null && secondary == null)
                throw new PlanUsageException("Codex returned no quota windows for this account");

            // Keep the shorter window first when both durations are known.
            if (primary == null || (secondary != null && primary.Window > secondary.Window))
            {
                Limit first = secondary;
                secondary = primary;
                primary = first;
            }
            return new PlanUsage { Primary = primary, Secondary = secondary, Fetched = DateTimeOffset.Now };
        }

        static Limit ParseLimit(Dictionary<string, object> window)
        {
            if (window == null) return null;

            long? percent = CodexAppServer.IntegerAt(window, "usedPercent");
            if (!percent.HasValue || percent.Value < 0)
                throw new PlanUsageException("Unexpected quota percentage from Codex");

            var limit = new Limit { Percent = percent.Value };
            long? duration = CodexAppServer.IntegerAt(window, "windowDurationMins");
            if (duration > 0 && duration <= int.MaxValue)
                limit.Window = TimeSpan.FromMinutes(duration.Value);

            long? reset = CodexAppServer.IntegerAt(window, "resetsAt");
            if (reset > 0 && reset <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                limit.ResetsAt = DateTimeOffset.FromUnixTimeSeconds(reset.Value);
            return limit;
        }
    }

    class PlanUsageException : Exception
    {
        public readonly TimeSpan? RetryAfter;

        public PlanUsageException(string message, TimeSpan? retryAfter = null) : base(message)
        {
            RetryAfter = retryAfter;
        }
    }
}
