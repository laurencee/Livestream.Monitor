using System;
using System.Globalization;

namespace Livestream.Monitor.Core
{
    /// <summary> How long ago something happened, in its largest whole unit, e.g. "15m ago", "12d ago" or "2y ago". </summary>
    public readonly record struct RelativeAge(int Count, RelativeAgeUnit Unit)
    {
        // Days run to a month so they match the clip periods; there are no weeks.
        private const int DaysBeforeMonths = 30;
        private const int MonthsPerYear = 12;

        public static RelativeAge Between(DateTimeOffset time, DateTimeOffset now)
        {
            // A time slightly ahead of now, from clock skew, also reads as just now.
            var elapsed = now - time;
            if (elapsed < TimeSpan.FromMinutes(1)) return new RelativeAge(0, RelativeAgeUnit.Now);
            if (elapsed < TimeSpan.FromHours(1)) return new RelativeAge((int)elapsed.TotalMinutes, RelativeAgeUnit.Minute);
            if (elapsed < TimeSpan.FromDays(1)) return new RelativeAge((int)elapsed.TotalHours, RelativeAgeUnit.Hour);
            if (elapsed < TimeSpan.FromDays(DaysBeforeMonths)) return new RelativeAge((int)elapsed.TotalDays, RelativeAgeUnit.Day);

            // Whole calendar months in local time, so a year turns over on the anniversary.
            var localTime = time.ToLocalTime();
            var localNow = now.ToLocalTime();
            var months = (localNow.Year - localTime.Year) * MonthsPerYear + localNow.Month - localTime.Month;
            if (localNow.Day < localTime.Day || localNow.Day == localTime.Day && localNow.TimeOfDay < localTime.TimeOfDay) months--;

            months = Math.Max(1, months);
            return months < MonthsPerYear
                ? new RelativeAge(months, RelativeAgeUnit.Month)
                : new RelativeAge(months / MonthsPerYear, RelativeAgeUnit.Year);
        }

        public override string ToString() => Unit switch
        {
            RelativeAgeUnit.Now => "Just now",
            RelativeAgeUnit.Minute => Ago("m"),
            RelativeAgeUnit.Hour => Ago("h"),
            RelativeAgeUnit.Day => Ago("d"),
            RelativeAgeUnit.Month => Ago("mo"),
            _ => Ago("y"),
        };

        private string Ago(string suffix) => string.Create(CultureInfo.InvariantCulture, $"{Count}{suffix} ago");
    }

    public enum RelativeAgeUnit
    {
        Now,
        Minute,
        Hour,
        Day,
        Month,
        Year,
    }
}
