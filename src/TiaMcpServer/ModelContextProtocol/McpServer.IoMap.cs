using ModelContextProtocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        #region insight - I/O map

        // BACKLOG A7. Callers: MCP clients. Affected API: none existing - a new read-only tool.
        [McpServerTool(Name = "GetIoMap", Title = "I/O map: address, tag, module, channel", ReadOnly = true, Idempotent = true, OpenWorld = false),
         Description("Use to match wiring with the program: one line per I/O channel of the PLC's modules (central and IO devices), 'address | tags | station/module sN | note', e.g. '%I10.3 | B10_CylFwd | RTB08/DI 16x24VDC ST_1 s3 | ch3'. Tags are the %I/%Q tags of the PLC tag tables; 'Name@%IW10' = a tag that only overlaps the channel; '-' = no tag (free channel). Notes: 'chN' channel, 'chN~' channel address estimated, 'no channel' tag on a module address no channel covers, 'no channels' module without channels and tags, 'no module' tag whose address no module has. Read-only, works offline; the map is kept 10 min, so filters and pages after the first call are fast. Default 300 lines (offset/limit)")]
        public static ResponseIoMap GetIoMap(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("io: 'I' inputs, 'Q' outputs, empty both (default)")] string io = "",
            [Description("addressFrom: optional first address, e.g. '%I100.0' or '%IB100'; also sets io")] string addressFrom = "",
            [Description("addressTo: optional last address (inclusive), e.g. '%I120.7' or '%IB120'")] string addressTo = "",
            [Description("moduleRegex: optional regular expression on the 'station/module' text, e.g. 'RTB08'")] string moduleRegex = "",
            [Description("tagRegex: optional regular expression on the tag names, e.g. '^B10_'")] string tagRegex = "",
            [Description("show: 'all' (default), 'used' (lines with a tag), 'free' (channels or modules without a tag), 'orphan' (tags whose address no module has)")] string show = "all",
            [Description("offset: first line to return (default 0)")] int offset = 0,
            [Description("limit: most lines returned (default 300); 0 returns all")] int limit = ResponseCompaction.DefaultListLimit,
            [Description("exportCsv: also write all lines that pass the filters to a CSV file and return its path (default false)")] bool exportCsv = false,
            [Description("refresh: rebuild the map instead of using the one kept from an earlier call (after hardware or tag changes)")] bool refresh = false)
        {
            try
            {
                ResponseCompaction.CheckPaging(offset, limit);

                var ioFilter = (io ?? string.Empty).Trim().ToUpperInvariant();

                if (ioFilter == "E") ioFilter = "I";
                if (ioFilter == "A") ioFilter = "Q";

                if (ioFilter.Length > 0 && ioFilter != "I" && ioFilter != "Q")
                {
                    throw new McpException($"io '{io}' is not known; use 'I', 'Q' or empty.");
                }

                int? fromBit = null, toBit = null;

                if (!string.IsNullOrWhiteSpace(addressFrom))
                {
                    if (!Portal.TryParseIoAddress(addressFrom, out var fromIo, out var bit, out _))
                    {
                        throw new McpException($"addressFrom '{addressFrom}' is not an I/Q address like '%I100.0' or '%IB100'.");
                    }

                    if (ioFilter.Length > 0 && ioFilter != fromIo)
                    {
                        throw new McpException($"addressFrom '{addressFrom}' does not match io '{io}'.");
                    }

                    ioFilter = fromIo;
                    fromBit = bit;
                }

                if (!string.IsNullOrWhiteSpace(addressTo))
                {
                    if (!Portal.TryParseIoAddress(addressTo, out var toIo, out var bit, out var width))
                    {
                        throw new McpException($"addressTo '{addressTo}' is not an I/Q address like '%I120.7' or '%IB120'.");
                    }

                    if (ioFilter.Length > 0 && ioFilter != toIo)
                    {
                        throw new McpException($"addressTo '{addressTo}' does not match io/addressFrom.");
                    }

                    ioFilter = toIo;
                    toBit = bit + width - 1;
                }

                var showMode = (show ?? string.Empty).Trim().ToLowerInvariant();

                if (showMode.Length == 0)
                {
                    showMode = "all";
                }

                if (showMode != "all" && showMode != "used" && showMode != "free" && showMode != "orphan")
                {
                    throw new McpException($"show '{show}' is not known; use 'all', 'used', 'free' or 'orphan'.");
                }

                var moduleMatch = IoMapRegex(moduleRegex, nameof(moduleRegex));
                var tagMatch = IoMapRegex(tagRegex, nameof(tagRegex));

                var map = Portal.GetIoMap(softwarePath, refresh);

                var rows = map.Rows.Where(r =>
                        (ioFilter.Length == 0 || r.Io == ioFilter) &&
                        (!fromBit.HasValue || r.Bit + r.Width - 1 >= fromBit.Value) &&
                        (!toBit.HasValue || r.Bit <= toBit.Value) &&
                        (moduleMatch == null || moduleMatch.IsMatch(r.Module)) &&
                        (tagMatch == null || r.Tags.Any(t => tagMatch.IsMatch(t))) &&
                        (showMode == "all" ||
                         (showMode == "used" && !r.IsFree) ||
                         (showMode == "free" && r.IsFree) ||
                         (showMode == "orphan" && r.IsOrphan)))
                    .ToList();

                var page = ResponseCompaction.Page(rows, offset, limit);

                string? csvPath = null;

                if (exportCsv)
                {
                    csvPath = Path.Combine(Path.GetTempPath(), "tiaportal-mcp-exports", "iomap",
                        $"iomap_{FileNames.Safe(softwarePath)}_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
                    Directory.CreateDirectory(Path.GetDirectoryName(csvPath)!);

                    var sb = new StringBuilder();
                    sb.AppendLine("Address;IO;Byte;Bit;WidthBits;Tags;Module;Note");

                    foreach (var r in rows)
                    {
                        sb.Append(IoMapCsv(r.Address)).Append(';').Append(r.Io).Append(';')
                          .Append(r.Bit / 8).Append(';').Append(r.Bit % 8).Append(';').Append(r.Width).Append(';')
                          .Append(IoMapCsv(string.Join(", ", r.Tags))).Append(';').Append(IoMapCsv(r.Module)).Append(';').Append(IoMapCsv(r.Note))
                          .AppendLine();
                    }

                    File.WriteAllText(csvPath, sb.ToString(), new UTF8Encoding(true));
                }

                var free = map.Rows.Count(r => r.IsChannel && r.IsFree);

                return new ResponseIoMap
                {
                    Message = $"{rows.Count} line(s) match" +
                              ResponseCompaction.PageNote(page.Count, rows.Count, offset).Replace("regexName", "moduleRegex/tagRegex/addressFrom") +
                              $". PLC: {map.Modules} module(s), {map.Channels} channel(s) ({free} without tag), {map.IoTags} I/Q tag(s), {map.OrphanTags} tag(s) without module" +
                              (map.FromCache ? $"; map kept from {map.BuiltAt.ToLocalTime():HH:mm:ss} (refresh=true rebuilds)" : $"; built in {map.BuildMs / 1000.0:0.0} s"),
                    Lines = page.Select(r => $"{r.Address} | {(r.Tags.Count > 0 ? string.Join(", ", r.Tags) : "-")} | {r.Module}{(r.Note.Length > 0 ? " | " + r.Note : "")}").ToList(),
                    TotalCount = rows.Count,
                    Warnings = map.Warnings.Count > 0 ? map.Warnings : null,
                    CsvPath = csvPath,
                    Meta = Ok(new JsonObject
                    {
                        ["lines"] = rows.Count
                    })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error building the I/O map of '{softwarePath}': {ex.Message}", ex);
            }
        }

        private static Regex? IoMapRegex(string? pattern, string name)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                return null;
            }

            try
            {
                return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            }
            catch (ArgumentException ex)
            {
                throw new McpException($"{name} is not a valid regular expression: {ex.Message}");
            }
        }

        private static string IoMapCsv(string value) =>
            value.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;

        #endregion
    }

    public class ResponseIoMap : ResponseMessage
    {
        /// <summary>'address | tags | station/module sN | note'.</summary>
        public IEnumerable<string>? Lines { get; set; }

        public int TotalCount { get; set; }
        public IEnumerable<string>? Warnings { get; set; }
        public string? CsvPath { get; set; }
    }
}
