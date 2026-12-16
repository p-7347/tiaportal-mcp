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

        [McpServerTool(Name = "FindRepeatedInstanceCalls", Title = "Find repeated instance calls", ReadOnly = true, Idempotent = true, OpenWorld = false),
         Description("Use to check a PLC for timer, counter and FB instances that one block calls more than once (e.g. eight TONs on #\"Sensor Delay\"[0]): such calls share one state, so a TON never times out. Scans every code block on the server and returns only one line per suspect: 'block path | type instance xN | NW3 xN'; clean blocks are only counted. Repeats only in different IF/CASE branches, behind a LAD EN condition or with a reset call (Execute/IN := FALSE) are counted, not listed, unless includeBranches. Still suspects: check with GetBlockSource. Shares FindInCode's text cache; stops after about 40 s with 'nextStartAt'")]
        public static ResponseRepeatedInstanceCalls FindRepeatedInstanceCalls(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: optional block group, e.g. '102_GOP3_B-Conveyor'; empty scans every block")] string groupPath = "",
            [Description("regexName: optional regular expression on the block name, e.g. '_Input$'")] string regexName = "",
            [Description("maxResults: maximum number of suspect lines returned; the rest are counted in 'more' (default 50)")] int maxResults = 50,
            [Description("includeBranches: also list repeats whose calls are all in different IF/CASE branches, behind a LAD EN condition or reset calls (Execute/IN := FALSE), marked '(branches/EN/reset)' - usually intended (default false: only counted)")] bool includeBranches = false,
            [Description("startAt: continue a scan that stopped on time: the 'nextStartAt' of the previous call with the same filters (default 0)")] int startAt = 0)
        {
            try
            {
                if (maxResults <= 0)
                {
                    throw new McpException("'maxResults' must be greater than zero.");
                }

                var scan = Portal.FindRepeatedInstanceCalls(softwarePath, groupPath, regexName, startAt);
                var all = includeBranches ? scan.Items.Concat(scan.BranchItems).ToList() : scan.Items;
                var shown = all.Take(maxResults).ToList();
                var more = all.Count - shown.Count;
                var clean = scan.BlocksScanned - scan.Unreadable.Count(u => !u.EndsWith("compile the software first.", StringComparison.Ordinal)) - scan.BlocksWithFindings;

                return new ResponseRepeatedInstanceCalls
                {
                    Message = (scan.Unreadable.Count > 0 ? $"WARNING: {scan.Unreadable.Count} block(s) could not be read, see 'unreadable'. " : string.Empty) +
                              $"{scan.Items.Count} suspect(s) in {scan.BlocksWithFindings} of {scan.BlocksScanned} block(s) scanned" +
                              (more > 0 ? $"; {more} more not shown (raise 'maxResults' or narrow the filter)" : string.Empty) +
                              (!includeBranches && scan.BranchItems.Count > 0 ? $"; {scan.BranchItems.Count} more repeat(s) only in exclusive IF/CASE branches, behind an EN condition or with a reset call not listed (includeBranches=true)" : string.Empty) +
                              ". Suspects, not proven errors: a repeat in IF/ELSE branches or in an alternative step can be intended" +
                              (scan.NextStartAt.HasValue ? $". INCOMPLETE: call again with startAt={scan.NextStartAt.Value}" : string.Empty),
                    Items = shown,
                    More = more > 0 ? more : null,
                    BranchRepeats = scan.BranchItems.Count > 0 ? scan.BranchItems.Count : null,
                    BlocksTotal = scan.BlocksTotal,
                    BlocksScanned = scan.BlocksScanned,
                    BlocksClean = clean,
                    Unreadable = scan.Unreadable.Count > 0 ? scan.Unreadable.Take(20).Concat(scan.Unreadable.Count > 20 ? new[] { $"... {scan.Unreadable.Count - 20} more" } : Array.Empty<string>()).ToList() : null,
                    FcCallsIgnored = scan.FcCallsIgnored > 0 ? scan.FcCallsIgnored : null,
                    NextStartAt = scan.NextStartAt,
                    StoppedReason = scan.StoppedReason,
                    Meta = Ok(new JsonObject
                    {
                        ["suspects"] = scan.Items.Count,
                        ["complete"] = scan.StoppedReason == null
                    })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error scanning '{softwarePath}' for repeated instance calls: {ex.Message}", ex);
            }
        }

        #endregion
    }

    public class ResponseRepeatedInstanceCalls : ResponseMessage
    {
        /// <summary>'block path | type instance xN | NWa xN, NWb xN'.</summary>
        public IEnumerable<string>? Items { get; set; }

        /// <summary>Suspects found but not listed because of maxResults.</summary>
        public int? More { get; set; }

        public int? BlocksTotal { get; set; }
        public int? BlocksScanned { get; set; }

        /// <summary>Repeats only in exclusive branches / behind EN (listed with includeBranches).</summary>
        public int? BranchRepeats { get; set; }

        /// <summary>Scanned blocks without a suspect.</summary>
        public int? BlocksClean { get; set; }

        public IEnumerable<string>? Unreadable { get; set; }

        /// <summary>Repeated '"Name"(...)' SCL calls left out because Name is an FC.</summary>
        public int? FcCallsIgnored { get; set; }

        public int? NextStartAt { get; set; }
        public string? StoppedReason { get; set; }
    }
}
