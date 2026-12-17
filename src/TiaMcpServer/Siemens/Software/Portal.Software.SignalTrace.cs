using Microsoft.Extensions.Logging;
using Siemens.Engineering;
using Siemens.Engineering.SW.Blocks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using TiaMcpServer.Siemens.SignalTrace;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Callers: the TraceSignal tool. Affected API: none existing - every member here is new.
        //
        // Static "who writes this operand, under which condition" trace over the code blocks of one
        // PLC. Needs SimaticML (wires and call parameters), which the FindInCode text cache does not
        // keep, so each FB/FC/OB is exported once as XML into %TEMP%\TiaMcpServerCache\trace\ with
        // its ModifiedDate - the same keep-until-changed scheme as the search cache - and parsed in
        // SignalTrace\*.cs (no Openness types there). Only the short trace text leaves the server.

        public sealed class SignalTraceResult
        {
            public string? Text { get; set; }
            public int BlocksTotal { get; set; }
            public int BlocksRead { get; set; }
            public int Exported { get; set; }
            public int Stale { get; set; }
            public List<string> Unreadable { get; } = new List<string>();
            public int? NextStartAt { get; set; }
            public string? StoppedReason { get; set; }
        }

        private sealed class TraceModelEntry
        {
            public TraceModelEntry(long stamp, object model)
            {
                Stamp = stamp;
                Model = model;
            }

            public long Stamp { get; }

            /// <summary>A BlockModel; an empty string for a block without code networks; else the reason TIA refused its export.</summary>
            public object Model { get; }
        }

        private static readonly TimeSpan TraceBudget = TimeSpan.FromSeconds(40);
        private readonly Dictionary<string, TraceModelEntry> _traceModels = new Dictionary<string, TraceModelEntry>(StringComparer.OrdinalIgnoreCase);
        private SearchTargetCache? _traceTargets;

        public SignalTraceResult TraceSignal(string softwarePath, string target, int maxDepth, bool includeOrder, int startAt)
        {
            return Operation.Run(_logger, nameof(TraceSignal), PortalErrorCode.ExportFailed,
                () =>
                {
                    if (string.IsNullOrWhiteSpace(target))
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "'target' is required, e.g. '\"G3U5Vision\".\"2D\".CMD.Status.VIS_Ready' or '%Q12.3'.");
                    }

                    if (startAt < 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "'startAt' must not be negative.");
                    }

                    RequireSoftwareContainer(softwarePath);

                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var result = new SignalTraceResult();
                    var models = new List<BlockModel>();

                    BeginProgress(nameof(TraceSignal), null);

                    try
                    {
                        var key = $"{CurrentPortalId}|{_project?.Path?.FullName}|{softwarePath}";
                        var cached = _traceTargets;
                        List<PlcBlock> blocks;

                        if (startAt > 0 && cached != null && cached.Key == key && DateTime.UtcNow - cached.At < TimeSpan.FromMinutes(SearchListReuseMinutes))
                        {
                            blocks = (List<PlcBlock>)cached.Readable;
                        }
                        else
                        {
                            ReportProgress(0, "(listing blocks)");
                            // Only code blocks: a DB holds no networks.
                            blocks = CollectBlocks(softwarePath, string.Empty, string.Empty).Where(b => !(b is DataBlock)).ToList();
                            _traceTargets = new SearchTargetCache(key, DateTime.UtcNow, blocks);
                        }

                        result.BlocksTotal = blocks.Count;
                        SetProgressTotal(blocks.Count);

                        // Every block is needed (the trace may run through any of them), so blocks before
                        // startAt are read too - from memory or disk, without an export.
                        for (var i = 0; i < blocks.Count; i++)
                        {
                            var block = blocks[i];
                            var path = GetBlockPath(block);

                            ReportProgress(i, path);

                            var mayExport = i >= startAt && (result.Exported == 0 || clock.Elapsed < TraceBudget);

                            if (!mayExport && i >= startAt)
                            {
                                result.NextStartAt = i;
                                result.StoppedReason = $"stopped after {TraceBudget.TotalSeconds:0} s at block {i + 1} of {blocks.Count} while exporting blocks for the first time (later calls read them from the cache)";
                                break;
                            }

                            try
                            {
                                var model = ReadTraceModel(softwarePath, path, block, i >= startAt, result);

                                if (model != null)
                                {
                                    models.Add(model);
                                }

                                result.BlocksRead++;
                            }
                            catch (Exception ex)
                            {
                                result.Unreadable.Add($"{path}: {ex.Message}");
                                _logger?.LogDebug(ex, "Skipping '{Path}' in the signal trace", path);
                            }
                        }
                    }
                    finally
                    {
                        EndProgress();
                    }

                    if (result.NextStartAt == null)
                    {
                        var text = new Tracer(models, maxDepth).Run(target);

                        if (!includeOrder)
                        {
                            var cut = text.IndexOf("\nORDER", StringComparison.Ordinal);

                            if (cut >= 0)
                            {
                                text = text.Substring(0, cut + 1);
                            }
                        }

                        result.Text = text.TrimEnd();
                    }

                    _logger?.LogInformation("TraceSignal '{Target}' in '{Software}': {Read} block(s) read, {Exported} exported, {Ms} ms",
                        target, softwarePath, result.BlocksRead, result.Exported, clock.ElapsedMilliseconds);

                    return result;
                },
                ("softwarePath", softwarePath), ("target", target));
        }

        /// <summary>
        /// The parsed SimaticML of one block: memory, then the disk cache, then an export (only when
        /// 'mayExport'). Null for a block without code networks (e.g. GRAPH, STL only).
        /// </summary>
        private BlockModel? ReadTraceModel(string softwarePath, string path, PlcBlock block, bool mayExport, SignalTraceResult result)
        {
            var stamp = block.ModifiedDate.Ticks;
            var key = $"{CurrentPortalId}|{_project?.Path?.FullName}|{softwarePath}|{path}";

            if (_traceModels.TryGetValue(key, out var hit) && hit.Stamp == stamp)
            {
                if (hit.Model is string refused && refused.Length > 0)
                {
                    throw new PortalException(PortalErrorCode.ExportFailed, refused);
                }

                return hit.Model as BlockModel;
            }

            var file = TraceXmlFile(softwarePath, path);
            var onDisk = file != null ? LoadTraceXml(file) : null;
            string xml;

            if (onDisk != null && onDisk.Value.Stamp == stamp)
            {
                xml = onDisk.Value.Xml;
            }
            else
            {
                if (!block.IsConsistent)
                {
                    if (onDisk != null)
                    {
                        result.Stale++;
                        xml = onDisk.Value.Xml;
                        goto parse;
                    }

                    throw new PortalException(PortalErrorCode.InvalidState, "inconsistent - compile the software first.");
                }

                if (!mayExport)
                {
                    throw new PortalException(PortalErrorCode.InvalidState, "not in the cache yet - call again with startAt=0.");
                }

                try
                {
                    xml = ExportBlockXml(block);
                    result.Exported++;
                }
                catch (Exception ex) when (IsOnlineRefusal(ex) && onDisk != null)
                {
                    result.Stale++;
                    xml = onDisk.Value.Xml;
                    goto parse;
                }
                catch (Exception ex) when (!IsOnlineRefusal(ex))
                {
                    // e.g. an F-block or know-how protected block: TIA refuses its export every time,
                    // so keep the reason until the block changes instead of exporting it again.
                    _traceModels[key] = new TraceModelEntry(stamp, ex.Message.Replace("\r\n\r\n", " ").Replace("\r\n", " "));
                    throw;
                }

                if (file != null)
                {
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                        File.WriteAllText(file, stamp + "\n" + xml, Encoding.UTF8);
                    }
                    catch (Exception ex)
                    {
                        _logger?.LogDebug(ex, "Trace XML of '{Path}' could not be kept on disk", path);
                    }
                }
            }

        parse:
            return ParseTraceModel(key, stamp, xml);
        }

        private BlockModel? ParseTraceModel(string key, long stamp, string xml)
        {
            var model = SimaticMl.LoadBlock(xml);
            var hasCode = model != null && model.Networks.Any(n => n.Flg != null || n.Scl != null);

            if (_traceModels.Count >= 5000)
            {
                _traceModels.Clear();
            }

            _traceModels[key] = new TraceModelEntry(stamp, hasCode ? model! : (object)string.Empty);

            return hasCode ? model : null;
        }

        private static string ExportBlockXml(PlcBlock block)
        {
            var dir = Path.Combine(Path.GetTempPath(), "TiaMcpServerCache", "trace-export", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);

            try
            {
                var file = new FileInfo(Path.Combine(dir, "block.xml"));
                block.Export(file, ExportOptions.None);

                return File.ReadAllText(file.FullName, Encoding.UTF8);
            }
            finally
            {
                try
                {
                    Directory.Delete(dir, true);
                }
                catch
                {
                    // temp folder, left for the OS
                }
            }
        }

        /// <summary>One file per block: a first line with the ModifiedDate ticks, then the SimaticML.</summary>
        private string? TraceXmlFile(string softwarePath, string path)
        {
            var search = SearchTextFile(softwarePath, path);

            if (search == null)
            {
                return null;
            }

            // Same hashed folder and file names as the search cache, under 'trace' instead of 'search'.
            var dir = Path.GetDirectoryName(search)!;
            var root = Path.GetDirectoryName(Path.GetDirectoryName(dir)!)!;

            return Path.Combine(root, "trace", Path.GetFileName(dir), Path.GetFileNameWithoutExtension(search) + ".xml");
        }

        private (long Stamp, string Xml)? LoadTraceXml(string file)
        {
            try
            {
                if (!File.Exists(file))
                {
                    return null;
                }

                var content = File.ReadAllText(file, Encoding.UTF8);
                var end = content.IndexOf('\n');

                if (end < 0 || !long.TryParse(content.Substring(0, end).Trim(), out var stamp))
                {
                    return null;
                }

                return (stamp, content.Substring(end + 1));
            }
            catch (Exception ex)
            {
                _logger?.LogDebug(ex, "Trace XML '{File}' could not be read", file);

                return null;
            }
        }
    }
}
