using ModelContextProtocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        #region direct plc (S7CommPlus) - value trace

        // BACKLOG A5. Callers: MCP clients. Affected API: none existing - a new read-only tool on
        // the ConnectPlcDirect connection; ReadPlcTagValuesDirect is unchanged.
        [McpServerTool(Name = "TracePlcTagValuesDirect", Title = "Trace PLC tag changes (S7CommPlus)", ReadOnly = true, Idempotent = false, OpenWorld = false),
         Description("EXPERIMENTAL. Read-only. Reads up to 32 tags from the CPU connected with 'ConnectPlcDirect' every intervalMs (min 50) for durationMs (max 40000) and returns only the changes: 'start' (first values), 'events' ('+1234 Tag 0->1', ms after the first sample) and 'end' (last value of each tag that changed). Use to see WHEN signals change (a step that hangs, two sensors on together) - one ReadPlcTagValuesDirect call only shows a moment. Polling: a pulse shorter than the gap between samples ('maxGapMs') can be missed. For longer than 40 s call again. Tag names as in ReadPlcTagValuesDirect")]
        public static ResponseS7Trace TracePlcTagValuesDirect(
            [Description("tagNames: symbolic tag names, dotted without outer quotes, at most 32, e.g. [\"Station1_Auto.Step\", \"AxisInterface.Axis[18].\\\"S->P\\\".\\\"command.Done\\\"\"]")] string[] tagNames,
            [Description("intervalMs: time between samples in ms, 50-10000 (default 100)")] int intervalMs = 100,
            [Description("durationMs: how long to trace in ms, 500-40000 (default 10000)")] int durationMs = 10000,
            [Description("maxEvents: most change lines returned, 1-1000 (default 200); the rest are only counted in 'eventsDropped' (and are in the CSV)")] int maxEvents = 200,
            [Description("stopTag: optional - one of tagNames; the trace ends as soon as it changes to stopValue (not when it already has it at the start)")] string stopTag = "",
            [Description("stopValue: value of stopTag that ends the trace, compared as text, case ignored (e.g. 'True', '950')")] string stopValue = "",
            [Description("exportCsv: also write every sample (ms + one column per tag) to a CSV file and return its path (default false)")] bool exportCsv = false,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var names = (tagNames ?? Array.Empty<string>()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();

                if (names.Count == 0)
                {
                    throw new McpException("'tagNames' is empty.");
                }

                if (names.Count > S7Diagnostics.TraceMaxTags)
                {
                    throw new McpException($"At most {S7Diagnostics.TraceMaxTags} tags per trace ({names.Count} given) - each sample reads every tag from the CPU.");
                }

                if (intervalMs < S7Diagnostics.TraceMinIntervalMs || intervalMs > S7Diagnostics.TraceMaxIntervalMs)
                {
                    throw new McpException($"'intervalMs' must be {S7Diagnostics.TraceMinIntervalMs}-{S7Diagnostics.TraceMaxIntervalMs}.");
                }

                if (durationMs < S7Diagnostics.TraceMinDurationMs || durationMs > S7Diagnostics.TraceMaxDurationMs)
                {
                    throw new McpException($"'durationMs' must be {S7Diagnostics.TraceMinDurationMs}-{S7Diagnostics.TraceMaxDurationMs} (one call must end before the client's tool timeout; call again to trace longer).");
                }

                if (maxEvents < 1 || maxEvents > S7Diagnostics.TraceMaxEvents)
                {
                    throw new McpException($"'maxEvents' must be 1-{S7Diagnostics.TraceMaxEvents}.");
                }

                if (!string.IsNullOrWhiteSpace(stopTag) && string.IsNullOrEmpty(stopValue))
                {
                    throw new McpException("'stopValue' is needed with 'stopTag'.");
                }

                string? csvPath = null;

                if (exportCsv)
                {
                    csvPath = Path.Combine(Path.GetTempPath(), "tiaportal-mcp-exports", "trace",
                        $"trace_{DateTime.Now:yyyyMMdd_HHmmss_fff}.csv");
                }

                var trace = S7Diagnostics.TraceTagValues(names, intervalMs, durationMs, maxEvents,
                    string.IsNullOrWhiteSpace(stopTag) ? null : stopTag, stopValue, csvPath, cancellationToken);

                var changes = trace.Events.Count + trace.EventsDropped;

                return new ResponseS7Trace
                {
                    Message = $"Traced {trace.TagsTraced} tag(s) for {trace.ElapsedMs} ms: {trace.Samples} sample(s), " +
                              $"{changes} change(s)" +
                              (trace.EventsDropped > 0 ? $" ({trace.EventsDropped} not listed - raise maxEvents{(csvPath != null ? " or read the CSV" : " or use exportCsv")})" : string.Empty) +
                              (trace.Errors.Count > 0 ? $"; {trace.Errors.Count} tag(s) not traced, see 'errors'" : string.Empty) +
                              (trace.StoppedReason != null ? $"; stopped: {trace.StoppedReason}" : string.Empty) +
                              (trace.Samples > 1 ? $". Pulses shorter than about {trace.MaxGapMs} ms can be missed" : string.Empty),
                    Start = trace.Start,
                    Events = trace.Events,
                    EventsDropped = trace.EventsDropped > 0 ? trace.EventsDropped : null,
                    End = trace.End.Count > 0 ? trace.End : null,
                    Errors = trace.Errors.Count > 0 ? trace.Errors : null,
                    Samples = trace.Samples,
                    ElapsedMs = trace.ElapsedMs,
                    AvgGapMs = trace.Samples > 1 ? trace.AverageGapMs : null,
                    MaxGapMs = trace.Samples > 1 ? trace.MaxGapMs : null,
                    StoppedReason = trace.StoppedReason,
                    CsvPath = trace.CsvPath,
                    Meta = Ok(new JsonObject
                    {
                        ["changes"] = changes
                    })
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error tracing PLC tag values: {ex.Message}", ex);
            }
        }

        #endregion
    }

    public class ResponseS7Trace : ResponseMessage
    {
        /// <summary>'Tag = value' at the first sample.</summary>
        public IEnumerable<string>? Start { get; set; }

        /// <summary>'+ms Tag old->new', ms after the first sample.</summary>
        public IEnumerable<string>? Events { get; set; }

        public int? EventsDropped { get; set; }

        /// <summary>'Tag = value' after the last sample, only tags that changed.</summary>
        public IEnumerable<string>? End { get; set; }

        public IEnumerable<string>? Errors { get; set; }

        public int Samples { get; set; }
        public long ElapsedMs { get; set; }
        public long? AvgGapMs { get; set; }
        public long? MaxGapMs { get; set; }
        public string? StoppedReason { get; set; }
        public string? CsvPath { get; set; }
    }
}
