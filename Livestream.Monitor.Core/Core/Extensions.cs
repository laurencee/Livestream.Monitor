using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Livestream.Monitor.Model.ApiClients;

namespace Livestream.Monitor.Core
{
    public static class Extensions
    {
        /// <summary> Safe with null/empty strings </summary>
        public static int ToInt(this string input)
        {
            if (string.IsNullOrWhiteSpace(input)) return 0;
            return int.Parse(input);
        }

        public static bool IsEqualTo(this string original, string value, StringComparison stringComparison = StringComparison.OrdinalIgnoreCase)
        {
            return string.Compare(original, value, stringComparison) == 0;
        }

        /// <summary> Formats a duration in total hours, e.g. "44h 12m 01s", or "0" for none. </summary>
        public static string ToTotalHoursText(this TimeSpan duration) => duration == TimeSpan.Zero
            ? "0"
            : $"{Math.Floor(duration.TotalHours):00}h {duration.Minutes:00}m {duration.Seconds:00}s";

        /// <summary> Formats a duration as a clock reads, e.g. "40:00" or "7:42:10", as video sites show lengths. </summary>
        public static string ToClockText(this TimeSpan duration) => duration.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{duration.Minutes}:{duration.Seconds:00}");

        private static readonly (long Unit, string Suffix, int MaximumDecimals)[] CountUnits =
        [
            (1_000_000_000, "B", 2),
            (1_000_000, "M", 2),
            (1_000, "K", 1),
        ];

        /// <summary>
        /// Shortens a count, e.g. "1.2K", "101K", "1.25M" or "12.3M". Each larger whole part shows one decimal fewer, so a VOD
        /// tile's length and views line stays within the tile. It is truncated rather than rounded, so it never reads higher
        /// than the count, and drops trailing zeros. The suffixes are capitals so "M" is not read as minutes beside a duration.
        /// </summary>
        public static string ToAbbreviatedCount(this long count)
        {
            foreach (var (unit, suffix, maximumDecimals) in CountUnits)
            {
                if (count < unit) continue;

                var decimals = maximumDecimals;
                for (var whole = count / unit; whole >= 10 && decimals > 0; whole /= 10) decimals--;

                var scale = 1L;
                for (var i = 0; i < decimals; i++) scale *= 10;

                var truncated = count / (unit / scale);
                return ((decimal)truncated / scale).ToString("0.##", CultureInfo.InvariantCulture) + suffix;
            }

            return count.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary> Rethrows any failed query exceptions or does nothing if no failed queries exist </summary>
        public static void EnsureAllQuerySuccess(
            this IReadOnlyCollection<LivestreamQueryResult> livestreamQueryResults,
            List<string> ignoredQueryFailures = null)
        {
            if (livestreamQueryResults.FindQueryFailure(ignoredQueryFailures) is { } failure) throw failure;
        }

        /// <summary> Combines any failed query exceptions into one, or returns null if no failed queries exist </summary>
        public static AggregateException FindQueryFailure(
            this IReadOnlyCollection<LivestreamQueryResult> livestreamQueryResults,
            List<string> ignoredQueryFailures = null)
        {
            if (ignoredQueryFailures == null) ignoredQueryFailures = new List<string>();

            var exceptions = livestreamQueryResults
                .Where(x => !x.IsSuccess &&
                            !ignoredQueryFailures.Contains(x.FailedQueryException.ExtractErrorMessage()))
                .Select(x => x.FailedQueryException)
                .Distinct() // a failed provider request shares one exception across its channels
                .ToList();

            return exceptions.Any() ? new AggregateException($"{exceptions.Count} failed query(s)", exceptions) : null;
        }

        /// <summary>
        /// Extracts the base error message and all inner messages from an <see cref="Exception"/> object. <para/>
        /// Returns a concatenated string with each exception message on a new line.
        /// An <see cref="AggregateException"/> contributes the messages of every inner exception instead of its own.
        /// </summary>
        /// <param name="skipExceptionLevels">
        /// Optional argument to ignore the message from n top level exceptions; for an aggregate it applies to each inner exception
        /// </param>
        public static string ExtractErrorMessage(this Exception exception, int skipExceptionLevels = 0)
        {
            if (exception == null) return null;

            // Report every failure of an aggregate, e.g. each failed provider of a refresh
            if (exception is AggregateException aggregateException)
            {
                var messages = aggregateException.Flatten().InnerExceptions
                    .Select(x => x.ExtractErrorMessage(skipExceptionLevels))
                    .Where(x => !string.IsNullOrEmpty(x))
                    .Distinct();

                return string.Join(Environment.NewLine, messages);
            }

            // Avoiding large recursion... just in case
            int count = 0;

            var errorMessage = String.Empty;
            if (skipExceptionLevels == 0 && !String.IsNullOrEmpty(exception.Message))
            {
                errorMessage = exception.Message;
                count++;
            }

            while (exception.InnerException != null && count <= 10)
            {
                count++;
                exception = exception.InnerException;

                if (count <= skipExceptionLevels) continue;

                if (!String.IsNullOrEmpty(exception.Message) && !errorMessage.Contains(exception.Message))
                    errorMessage = count == 1
                                       ? exception.Message
                                       : errorMessage + Environment.NewLine + exception.Message;
            }

            return errorMessage;
        }
    }
}
