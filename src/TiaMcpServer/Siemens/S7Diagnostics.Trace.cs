using S7CommPlusDriver;
using S7CommPlusDriver.ClientApi;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace TiaMcpServer.Siemens
{
    /// <summary>Result of <see cref="S7Diagnostics.TraceTagValues"/>: plain data, no driver types.</summary>
    public sealed class S7TraceResult
    {
        /// <summary>'Tag = value' at the first sample, in the order asked.</summary>
        public List<string> Start { get; } = new List<string>();

        /// <summary>'+1234 Tag 0->1': one line per change, in time order (ms since the first sample).</summary>
        public List<string> Events { get; } = new List<string>();

        /// <summary>Changes found after Events was full.</summary>
        public int EventsDropped { get; set; }

        /// <summary>'Tag: reason' for names that could not be read at all.</summary>
        public List<string> Errors { get; } = new List<string>();

        public int TagsTraced { get; set; }
        public int Samples { get; set; }
        public long ElapsedMs { get; set; }
        public long AverageGapMs { get; set; }
        public long MaxGapMs { get; set; }
        public string? StoppedReason { get; set; }
        public string? CsvPath { get; set; }

        /// <summary>'Tag = value' after the last sample, only for tags that changed.</summary>
        public List<string> End { get; } = new List<string>();
    }

    public partial class S7Diagnostics
    {
        // Limits of TraceTagValues. The trace polls the CPU over the same S7CommPlus connection as
        // ReadPlcTagValuesDirect, one ReadTags request per sample: a 50 ms floor and 32 tags keep
        // the load on the CPU's communication well below what an HMI puts on it, and 40 s keeps
        // one call inside the client's 60 s tool timeout.
        public const int TraceMaxTags = 32;
        public const int TraceMinIntervalMs = 50;
        public const int TraceMaxIntervalMs = 10000;
        public const int TraceMinDurationMs = 500;
        public const int TraceMaxDurationMs = 40000;
        public const int TraceMaxEvents = 1000;

        /// <summary>
        /// Reads the tags every intervalMs for durationMs and records only the samples where a value
        /// changed. Read-only. Tag names are resolved once at the start; a bad name is reported in
        /// Errors and left out. Stops early when stopTag reads stopValue (compared as text, case
        /// ignored) - a change to it, not a value it already has at the start -, when the token is cancelled, or when a read fails (e.g. the connection dropped).
        /// csvPath: when set, every sample is written there (time ms + one column per tag).
        /// </summary>
        public S7TraceResult TraceTagValues(
            IReadOnlyList<string> tagNames,
            int intervalMs,
            int durationMs,
            int maxEvents,
            string? stopTag,
            string? stopValue,
            string? csvPath,
            CancellationToken cancellationToken)
        {
            var conn = RequireConnection();
            var result = new S7TraceResult();

            var names = new List<string>();
            var tags = new List<PlcTag>();

            foreach (var name in tagNames.Select(n => (n ?? string.Empty).Trim()).Where(n => n.Length > 0).Distinct(StringComparer.Ordinal))
            {
                PlcTag? tag;

                try
                {
                    tag = WithSuppressedConsoleOut(() => conn.getPlcTagBySymbol(name));
                }
                catch (Exception ex)
                {
                    result.Errors.Add($"{name}: {ex.Message}");
                    continue;
                }

                if (tag == null)
                {
                    result.Errors.Add($"{name}: tag not found");
                    continue;
                }

                names.Add(name);
                tags.Add(tag);
            }

            result.TagsTraced = tags.Count;

            if (tags.Count == 0)
            {
                result.StoppedReason = "no tag could be resolved";
                return result;
            }

            var stopIndex = string.IsNullOrWhiteSpace(stopTag) ? -1 : names.FindIndex(n => n.Equals(stopTag!.Trim(), StringComparison.Ordinal));

            if (!string.IsNullOrWhiteSpace(stopTag) && stopIndex < 0)
            {
                result.Errors.Add($"{stopTag}: stopTag is not one of the traced tags - stop condition ignored");
            }

            StreamWriter? csv = null;

            try
            {
                if (!string.IsNullOrEmpty(csvPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(csvPath)!);
                    csv = new StreamWriter(csvPath!, false, new UTF8Encoding(true));
                    csv.WriteLine("ms;" + string.Join(";", names.Select(CsvField)));
                }

                var previous = new string?[tags.Count];
                var first = new string?[tags.Count];
                var changed = new bool[tags.Count];
                var clock = Stopwatch.StartNew();
                long startMs = -1;
                long lastSampleMs = -1;
                long gapSum = 0;
                var nextDue = 0L;

                while (true)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        result.StoppedReason = "cancelled";
                        break;
                    }

                    int res;

                    try
                    {
                        res = WithSuppressedConsoleOut(() => conn.ReadTags(tags));
                    }
                    catch (Exception ex)
                    {
                        result.StoppedReason = $"read failed after {result.Samples} sample(s): {ex.Message}";
                        break;
                    }

                    if (res != 0)
                    {
                        result.StoppedReason = $"read failed after {result.Samples} sample(s) (S7CommPlus error code {res})";
                        break;
                    }

                    var now = clock.ElapsedMilliseconds;

                    if (startMs < 0)
                    {
                        startMs = now;
                    }
                    else
                    {
                        var gap = now - lastSampleMs;
                        gapSum += gap;
                        result.MaxGapMs = Math.Max(result.MaxGapMs, gap);
                    }

                    // Time 0 is the first sample, so the event times read as 'ms after the start'.
                    var t = now - startMs;

                    lastSampleMs = now;
                    result.Samples++;

                    var stopHit = false;

                    for (var i = 0; i < tags.Count; i++)
                    {
                        var value = ValueText(tags[i]);
                        var previousBefore = previous[i];

                        if (result.Samples == 1)
                        {
                            first[i] = value;
                            result.Start.Add($"{names[i]} = {value}");
                        }
                        else if (!string.Equals(previous[i], value, StringComparison.Ordinal))
                        {
                            changed[i] = true;

                            if (result.Events.Count < maxEvents)
                            {
                                result.Events.Add($"+{t} {names[i]} {previous[i]}->{value}");
                            }
                            else
                            {
                                result.EventsDropped++;
                            }
                        }

                        previous[i] = value;

                        // Only a change to stopValue ends the trace, not a tag that already holds it at the start.
                        if (i == stopIndex && result.Samples > 1 && !string.Equals(previousBefore, value, StringComparison.Ordinal) && string.Equals(value, stopValue?.Trim(), StringComparison.OrdinalIgnoreCase))
                        {
                            stopHit = true;
                        }
                    }

                    csv?.WriteLine(t.ToString(CultureInfo.InvariantCulture) + ";" + string.Join(";", previous.Select(v => CsvField(v ?? string.Empty))));

                    if (stopHit)
                    {
                        result.StoppedReason = $"stop condition {stopTag} = {stopValue} reached";
                        break;
                    }

                    if (t + intervalMs > durationMs)
                    {
                        break;
                    }

                    // Fixed sample times (start + n * interval) so a slow read does not shift every
                    // later sample; when a read ran past the next time, the next read starts at once.
                    nextDue += intervalMs;
                    var wait = startMs + nextDue - clock.ElapsedMilliseconds;

                    if (wait > 0)
                    {
                        if (cancellationToken.WaitHandle.WaitOne((int)wait))
                        {
                            result.StoppedReason = "cancelled";
                            break;
                        }
                    }
                    else if (-wait > intervalMs)
                    {
                        // More than a whole interval behind: skip the missed times instead of
                        // firing a burst of reads to catch up.
                        nextDue = clock.ElapsedMilliseconds - startMs;
                    }
                }

                result.ElapsedMs = startMs < 0 ? 0 : lastSampleMs - startMs;
                result.AverageGapMs = result.Samples > 1 ? (long)Math.Round((double)gapSum / (result.Samples - 1)) : 0;

                for (var i = 0; i < tags.Count; i++)
                {
                    if (changed[i])
                    {
                        result.End.Add($"{names[i]} = {previous[i]}");
                    }
                }

                if (csv != null)
                {
                    result.CsvPath = csvPath;
                }
            }
            finally
            {
                csv?.Dispose();
            }

            return result;
        }

        private static string ValueText(PlcTag tag)
        {
            if (tag.Quality != PlcTagQC.TAG_QUALITY_GOOD)
            {
                return $"BAD({tag.Quality})";
            }

            // PlcTag.ToString() starts with the quality code ('C0: True'); only the value is kept.
            return QualityPrefix.Replace(tag.ToString() ?? string.Empty, string.Empty);
        }

        private static readonly System.Text.RegularExpressions.Regex QualityPrefix =
            new System.Text.RegularExpressions.Regex(@"^C\d+:\s*", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

        private static string CsvField(string value) =>
            value.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }
}
