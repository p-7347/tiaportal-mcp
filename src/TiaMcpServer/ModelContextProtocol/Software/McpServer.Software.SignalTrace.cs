using ModelContextProtocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        #region insight

        [McpServerTool(Name = "TraceSignal", Title = "Trace who writes a signal", ReadOnly = true, Idempotent = true, OpenWorld = false),
         Description("Use to find why a bit or value is (not) set: who writes a global operand, through FB Output/InOut parameters into the called FB, and under which condition. Returns a short text: each writer 'W1 block NW4 \"title\" [LAD] = operand' with its rung as 'IF a / & b' lines (FB locals replaced by the caller's actuals, common prefixes as @1), the call path, direct readers, and with includeOrder the scan order (OB1#seq) flagging a reader that runs before the writer (sees last scan's value) and the last writer that wins. LAD/FBD/SCL; STL, pointers/ANY/PEEK and HMI writes are not seen. Exports each code block once as XML into a cache kept until the block changes; the first call on a PLC stops after about 40 s with 'nextStartAt'")]
        public static ResponseSignalTrace TraceSignal(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("target: the operand to trace as written in TIA, e.g. '\"G3U5Vision\".\"2D\".CMD.Status.VIS_Ready', '\"Tag_1\"', '%Q12.3' or '\"DB\".arr[5]'")] string target,
            [Description("maxDepth: how many FB call levels to follow into (default 6)")] int maxDepth = 6,
            [Description("includeOrder: add the ORDER section, writers and readers in static scan order with 1-scan-late reads flagged (default true)")] bool includeOrder = true,
            [Description("startAt: continue a first call that stopped on time while exporting: the 'nextStartAt' of the previous call (default 0)")] int startAt = 0)
        {
            try
            {
                if (maxDepth < 1 || maxDepth > 20)
                {
                    throw new McpException("'maxDepth' must be between 1 and 20.");
                }

                var trace = Portal.TraceSignal(softwarePath, target, maxDepth, includeOrder, startAt);
                var complete = trace.NextStartAt == null;

                return new ResponseSignalTrace
                {
                    Message = (trace.Unreadable.Count > 0 ? $"WARNING: {trace.Unreadable.Count} block(s) could not be read and are not in the trace, see 'unreadable'. " : string.Empty) +
                              (trace.Stale > 0 ? $"{trace.Stale} block(s) traced from an older export (PLC online or block inconsistent). " : string.Empty) +
                              (complete
                                  ? $"Traced over {trace.BlocksRead} code block(s)" + (trace.Exported > 0 ? $" ({trace.Exported} exported now, the rest from the cache)" : string.Empty) + ". Static analysis: check a finding in the block before calling it a bug"
                                  : $"INCOMPLETE: {trace.Exported} block(s) exported into the cache, call again with startAt={trace.NextStartAt}"),
                    Trace = trace.Text,
                    BlocksTotal = trace.BlocksTotal,
                    Unreadable = trace.Unreadable.Count > 0 ? trace.Unreadable.Take(20).Concat(trace.Unreadable.Count > 20 ? new[] { $"... {trace.Unreadable.Count - 20} more" } : Array.Empty<string>()).ToList() : null,
                    NextStartAt = trace.NextStartAt,
                    StoppedReason = trace.StoppedReason,
                    Meta = Ok(new JsonObject
                    {
                        ["complete"] = complete
                    })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error tracing '{target}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        #endregion
    }

    public class ResponseSignalTrace : ResponseMessage
    {
        /// <summary>The trace text: writers with conditions, readers, ORDER. Null while the cache is still being built.</summary>
        public string? Trace { get; set; }

        public int? BlocksTotal { get; set; }

        public IEnumerable<string>? Unreadable { get; set; }

        public int? NextStartAt { get; set; }
        public string? StoppedReason { get; set; }
    }
}
