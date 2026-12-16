using Microsoft.Extensions.Logging;
using Siemens.Engineering.SW.Blocks;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Callers: the FindRepeatedInstanceCalls tool. Affected API: none existing - every member here is new.
        //
        // Reads each block through the same text cache as FindInCode (ReadSearchText: memory, then
        // %TEMP%\TiaMcpServerCache\search, then an export), so a block exported for a search is not
        // exported again, and analyses the text in InstanceCallAnalyzer. Only the suspect lines leave
        // the server; the block text never does.

        public sealed class RepeatedInstanceScan
        {
            /// <summary>'path | TON #"x"[0] x8 | NW3 x8': repeats where two calls can run in the same scan, in block order.</summary>
            public List<string> Items { get; } = new List<string>();

            /// <summary>Repeats whose calls are all in exclusive SCL branches or behind a LAD EN condition (usually intended).</summary>
            public List<string> BranchItems { get; } = new List<string>();

            public int BlocksTotal { get; set; }
            public int BlocksScanned { get; set; }
            public int BlocksWithFindings { get; set; }

            /// <summary>Blocks that could not be read, with the reason.</summary>
            public List<string> Unreadable { get; } = new List<string>();

            /// <summary>Repeated '"Name"(...)' SCL calls dropped because Name is an FC, not an instance DB.</summary>
            public int FcCallsIgnored { get; set; }

            public int? NextStartAt { get; set; }
            public string? StoppedReason { get; set; }
        }

        private static readonly TimeSpan InstanceScanBudget = TimeSpan.FromSeconds(40);

        // Block list of the previous call, for 'startAt' continuations (listing ~1000 blocks is slow).
        // Typed 'object' for the same reason as SearchTargetCache: a field naming PlcBlock loads
        // Siemens.Engineering too early at start.
        private SearchTargetCache? _instanceScanTargets;

        public RepeatedInstanceScan FindRepeatedInstanceCalls(string softwarePath, string groupPath, string regexName, int startAt)
        {
            return Operation.Run(_logger, nameof(FindRepeatedInstanceCalls), PortalErrorCode.ExportFailed,
                () =>
                {
                    if (startAt < 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "'startAt' must not be negative.");
                    }

                    RequireSoftwareContainer(softwarePath);

                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var scan = new RepeatedInstanceScan();

                    BeginProgress(nameof(FindRepeatedInstanceCalls), null);

                    try
                    {
                        var key = $"{CurrentPortalId}|{softwarePath}|{groupPath}|{regexName}";
                        var cached = _instanceScanTargets;
                        List<PlcBlock> blocks;

                        if (startAt > 0 && cached != null && cached.Key == key && DateTime.UtcNow - cached.At < TimeSpan.FromMinutes(SearchListReuseMinutes))
                        {
                            blocks = (List<PlcBlock>)cached.Readable;
                        }
                        else
                        {
                            ReportProgress(0, "(listing blocks)");
                            // Data blocks hold no calls; leaving them out halves the list on a typical PLC.
                            blocks = CollectBlocks(softwarePath, groupPath, regexName).Where(b => !(b is DataBlock)).ToList();
                            _instanceScanTargets = new SearchTargetCache(key, DateTime.UtcNow, blocks);
                        }

                        scan.BlocksTotal = blocks.Count;
                        SetProgressTotal(blocks.Count);

                        // FC names, to tell '"FC"(...)' from a single-instance '"DB"(...)' call in SCL.
                        var fcNames = new HashSet<string>(blocks.OfType<FC>().Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
                        var knownNames = new HashSet<string>(blocks.Select(b => b.Name), StringComparer.OrdinalIgnoreCase);
                        var pending = new List<(int Index, string Path, InstanceCallAnalyzer.Finding Finding)>();

                        for (var i = startAt; i < blocks.Count; i++)
                        {
                            if (scan.BlocksScanned > 0 && clock.Elapsed > InstanceScanBudget)
                            {
                                scan.NextStartAt = i;
                                scan.StoppedReason = $"stopped after {InstanceScanBudget.TotalSeconds:0} s at block {i + 1} of {blocks.Count} (blocks read for the first time are exported, later calls read them from the cache)";
                                break;
                            }

                            var block = blocks[i];
                            var path = GetBlockPath(block);

                            ReportProgress(i, path);

                            if (!block.IsConsistent)
                            {
                                scan.Unreadable.Add($"{path}: inconsistent - compile the software first.");
                                continue;
                            }

                            scan.BlocksScanned++;

                            SourceTextResult text;

                            try
                            {
                                text = ReadSearchText(softwarePath, path, block, null, out _);
                            }
                            catch (Exception ex)
                            {
                                scan.Unreadable.Add($"{path}: {ex.Message}");
                                _logger?.LogDebug(ex, "Skipping '{Path}' in the repeated instance scan", path);
                                continue;
                            }

                            foreach (var finding in InstanceCallAnalyzer.FindRepeatedCalls(text.Text))
                            {
                                pending.Add((i, path, finding));
                            }
                        }

                        // An SCL '"Name"(...)' is an FC call when Name is an FC. Names outside the
                        // filter are looked up once, in one walk.
                        var unknown = pending.Where(p => p.Finding.NeedsBlockKindCheck && !knownNames.Contains(p.Finding.BareName!))
                                             .Select(p => p.Finding.BareName!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

                        if (unknown.Count > 0)
                        {
                            var regex = "^(?:" + string.Join("|", unknown.Select(Regex.Escape)) + ")$";

                            foreach (var fc in GetBlocks(softwarePath, regex).OfType<FC>())
                            {
                                fcNames.Add(fc.Name);
                            }
                        }

                        var withFindings = new HashSet<int>();

                        foreach (var (index, path, finding) in pending)
                        {
                            if (finding.NeedsBlockKindCheck && fcNames.Contains(finding.BareName!))
                            {
                                scan.FcCallsIgnored++;
                                continue;
                            }

                            if (finding.Unconditional)
                            {
                                withFindings.Add(index);
                                scan.Items.Add(path + " | " + finding.Describe());
                            }
                            else
                            {
                                scan.BranchItems.Add(path + " | " + finding.Describe());
                            }
                        }

                        scan.BlocksWithFindings = withFindings.Count;
                    }
                    finally
                    {
                        EndProgress();
                    }

                    _logger?.LogInformation(
                        "FindRepeatedInstanceCalls scanned {Count} block(s) in '{Software}': {Hits} suspect(s), {Skipped} unreadable",
                        scan.BlocksScanned, softwarePath, scan.Items.Count, scan.Unreadable.Count);

                    return scan;
                },
                ("softwarePath", softwarePath), ("groupPath", groupPath), ("regexName", regexName));
        }
    }
}
