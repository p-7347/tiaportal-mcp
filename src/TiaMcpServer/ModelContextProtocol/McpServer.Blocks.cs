using Microsoft.Extensions.Logging;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.SW.Blocks;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        #region blocks

        [McpServerTool(Name = "GetBlockInfo", Title = "Get block info", ReadOnly = true, OpenWorld = false), Description("Show one program block: path, type, programming language, memory layout, consistency, know-how protection, modified date and attributes")]
        public static ResponseBlockInfo GetBlockInfo(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: path of the block relative to 'Program blocks', '/'-separated, e.g. 'Motion/Data/DB_AxisOffsets'")] string blockPath)
        {
            try
            {
                var block = Portal.GetBlock(softwarePath, blockPath);
                if (block is not null)
                {
                    var attributes = Helper.GetAttributeList(block, Helper.BlockFields);

                    return new ResponseBlockInfo
                    {
                        Path = Portal.GetBlockPath(block),
                        Message = $"Block info retrieved from '{blockPath}' in '{softwarePath}'",
                        Name = block.Name,
                        TypeName = block.GetType().Name,
                        Namespace = Helper.NullIfEmpty(block.Namespace),
                        ProgrammingLanguage = Enum.GetName(typeof(ProgrammingLanguage),block.ProgrammingLanguage),
                        MemoryLayout = Enum.GetName(typeof(MemoryLayout), block.MemoryLayout),
                        IsConsistent = block.IsConsistent,
                        HeaderName = Helper.NullIfEmpty(block.HeaderName),
                        ModifiedDate = block.ModifiedDate,
                        IsKnowHowProtected = block.IsKnowHowProtected,
                        Attributes = attributes,
                        Meta = new JsonObject
                        {
                            ["timestamp"] = DateTime.Now,
                            ["success"] = true
                        }
                    };
                }
                else
                {
                    throw new McpException($"Block not found at '{blockPath}' in '{softwarePath}'");
                }
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving block info from '{blockPath}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "GetBlocks", Title = "Get blocks", ReadOnly = true, OpenWorld = false), Description("Use to find a block's path from its name. Flat list with each block's path (the path shows its groups); for the group tree, empty groups included, use 'GetSoftwareTree' with sections 'blocks'. List the program blocks of a PLC software, optionally filtered by a name or regular expression")]
        public static ResponseBlocks GetBlocks(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("regexName: regular expression on the block name, matched anywhere ('St1' also matches St10; ^...$ for an exact name); empty finds all")] string regexName = "",
            [Description("includeAttributes: also return every Openness attribute of each block (about 30 each; reading them is most of this tool's run time). Name, path, language and consistency come either way")] bool includeAttributes = false,
            [Description("offset: number of matching blocks to skip, for paging through a large PLC. Default 0")] int offset = 0,
            [Description("limit: maximum number of blocks to return (default 300); 0 returns all. 'totalCount' in the reply is the number of matches before paging")] int limit = ResponseCompaction.DefaultListLimit,
            [Description("modifiedSince: optional date/time; only blocks changed in TIA Portal after it are returned (REQUESTS.md P6). ISO 8601, e.g. '2026-10-13T09:00:00' (no offset = local time of the server PC) or '2026-10-13T00:00:00Z'. 'modifiedDate' in the reply is UTC")] string modifiedSince = "",
            [Description("detail: 'compact' (default) leaves out name (the last part of path) and usual values (memoryLayout Optimized, isConsistent true, isKnowHowProtected false); 'full' returns every field as before")] string detail = "compact",
            [Description(ResponseCompaction.FormatDescription)] string format = "json")
        {
            try
            {
                var full = ResponseCompaction.IsFull(detail);
                var csv = ResponseCompaction.IsCsv(format);
                ResponseCompaction.CheckPaging(offset, limit);

                var list = Portal.GetBlocks(softwarePath, regexName);

                DateTime? since = null;

                if (!string.IsNullOrWhiteSpace(modifiedSince))
                {
                    if (!DateTime.TryParse(modifiedSince, System.Globalization.CultureInfo.InvariantCulture,
                            System.Globalization.DateTimeStyles.AssumeLocal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var parsed))
                    {
                        throw new McpException($"modifiedSince '{modifiedSince}' is not a date/time; use ISO 8601 such as '2026-10-13T09:00:00'.");
                    }

                    since = parsed;
                }

                var matches = list?.Where(b => b != null)
                    .Where(b => since == null || AsUtc(b.ModifiedDate) > since.Value)
                    .ToList() ?? new List<PlcBlock>();
                var page = ResponseCompaction.Page(matches, offset, limit);

                var responseList = new List<ResponseBlockInfo>();
                foreach (var block in page)
                {
                    if (block != null)
                    {
                        var attributes = includeAttributes ? Helper.GetAttributeList(block, Helper.BlockFields) : null;

                        var memoryLayout = Enum.GetName(typeof(MemoryLayout), block.MemoryLayout);

                        responseList.Add(new ResponseBlockInfo
                        {
                            Path = Portal.GetBlockPath(block),
                            Name = full ? block.Name : null,
                            TypeName = block.GetType().Name,
                            Namespace = Helper.NullIfEmpty(block.Namespace),
                            ProgrammingLanguage = Enum.GetName(typeof(ProgrammingLanguage), block.ProgrammingLanguage),
                            MemoryLayout = full ? memoryLayout : ResponseCompaction.OmitIf(memoryLayout, "Optimized"),
                            IsConsistent = full ? block.IsConsistent : ResponseCompaction.OmitIf(block.IsConsistent, true),
                            HeaderName = Helper.NullIfEmpty(block.HeaderName),
                            ModifiedDate = block.ModifiedDate,
                            IsKnowHowProtected = full ? block.IsKnowHowProtected : ResponseCompaction.OmitIf(block.IsKnowHowProtected, false),
                            Attributes = attributes,
                        });
                    }
                }

                if (list != null)
                {
                    return new ResponseBlocks
                    {
                        Message = $"Blocks with regex '{regexName}' retrieved from '{softwarePath}'" +
                                  (since != null ? $", modified after {since.Value:yyyy-MM-dd HH:mm:ss} UTC" : string.Empty) +
                                  ResponseCompaction.PageNote(responseList.Count, matches.Count, offset),
                        Items = csv ? null : responseList,
                        Csv = csv ? BlocksCsv(responseList) : null,
                        TotalCount = matches.Count,
                        Meta = new JsonObject
                        {
                            ["timestamp"] = DateTime.Now,
                            ["success"] = true
                        }
                    };
                }
                else
                {
                    throw new McpException($"Failed retrieving blocks with regex '{regexName}' in '{softwarePath}'");
                }
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving blocks with regex '{regexName}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        /// <summary>GetBlocks format 'csv': the same fields as the JSON items; with includeAttributes each attribute is a column.</summary>
        private static string BlocksCsv(IEnumerable<ResponseBlockInfo> items) => ResponseCompaction.ToCsv(
            new[] { "path", "name", "typeName", "namespace", "programmingLanguage", "memoryLayout", "isConsistent", "headerName", "modifiedDate", "isKnowHowProtected" },
            items.Select(b => (new string?[]
            {
                b.Path, b.Name, b.TypeName, b.Namespace, b.ProgrammingLanguage, b.MemoryLayout, b.IsConsistent?.ToString(), b.HeaderName,
                b.ModifiedDate.HasValue ? AsUtc(b.ModifiedDate.Value).ToString("o") : null, b.IsKnowHowProtected?.ToString()
            }, (IDictionary<string, string>?)b.Attributes?
                .Where(a => a.Name != null)
                .GroupBy(a => a.Name!)
                .ToDictionary(g => g.Key, g => g.First().Value?.ToString() ?? g.First().Error ?? string.Empty))));

        // Openness reports ModifiedDate in UTC; an Unspecified kind is taken as UTC too.
        private static DateTime AsUtc(DateTime value) =>
            value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);

        [McpServerTool(Name = "ExportXmlBlock", Title = "Export block as XML", Destructive = true, Idempotent = true, OpenWorld = false), Description("Use to get a block's full SimaticML (lossless; what 'ImportXmlBlock' and 'EditBlockNetwork' use), e.g. as the source of a network; to read code prefer 'GetBlockSource'. Writes one XML file named after the block into exportPath, below its group folders when preservePath is true. An existing file is replaced; inconsistent blocks are rejected")]
        public static ResponseExportXmlBlock ExportXmlBlock(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: path of the block relative to 'Program blocks', '/'-separated, e.g. 'Motion/Data/DB_AxisOffsets' (a bare name works only when it is unique). 'GetBlocks' or 'ResolveObjectPath' give it")] string blockPath,
            [Description("exportPath: absolute directory on the PC running this server, e.g. 'C:\\Temp\\export'; relative paths are rejected. The file is named after the block")] string exportPath,
            [Description("preservePath: preserves the path/structure of the PLC software")] bool preservePath = false)
        {
            try
            {
                var block = Portal.ExportXmlBlock(softwarePath, blockPath, exportPath, preservePath);
                if (block is not null)
                {
                    return new ResponseExportXmlBlock
                    {
                        Message = $"Block exported from '{blockPath}' to '{exportPath}'",
                        Meta = new JsonObject
                        {
                            ["timestamp"] = DateTime.Now,
                            ["success"] = true
                        }
                    };
                }
                // Should not be reachable because Portal.ExportXmlBlock throws on failure
                throw new McpException($"Failed exporting block from '{blockPath}' to '{exportPath}'");
            }
            catch (TiaMcpServer.Siemens.PortalException pex)
            {
                // Map known portal errors to sharper MCP errors and messages.
                switch (pex.Code)
                {
                    case TiaMcpServer.Siemens.PortalErrorCode.NotFound:
                        {
                            var suggestionNote = string.Empty;
                            // If the path has no '/', it may be incomplete; build suggestions using Portal's regex search and path resolver
                            if (!string.IsNullOrEmpty(blockPath) && !blockPath.Contains('/'))
                            {
                                try
                                {
                                    var escaped = Regex.Escape(blockPath);
                                    var blocks = Portal.GetBlocks(softwarePath, $"^{escaped}$");
                                    if (blocks == null || blocks.Count == 0)
                                    {
                                        blocks = Portal.GetBlocks(softwarePath, escaped);
                                    }

                                    var candidates = blocks
                                        .Take(10)
                                        .Select(b => Portal.GetBlockPath(b))
                                        .Where(p => !string.IsNullOrWhiteSpace(p))
                                        .Distinct(StringComparer.OrdinalIgnoreCase)
                                        .ToList();

                                    if (candidates.Count > 0)
                                    {
                                        suggestionNote = $" Did you mean: {string.Join(", ", candidates)}?";
                                    }
                                }
                                catch
                                {
                                    // Best-effort suggestions only
                                }
                            }

                            var msg = $"Block not found.{suggestionNote}".Trim();
                            throw new McpException(msg);
                        }

                    case TiaMcpServer.Siemens.PortalErrorCode.ExportFailed:
                        {
                            // Relay underlying portal error with concise reason; log full details
                            var reason = pex.InnerException?.Message?.Trim();
                            var msg = "Failed to export block.";
                            if (!string.IsNullOrEmpty(reason)) msg += $" Reason: {reason}";

                            Logger?.LogError(pex, "MCP ExportXmlBlock failed for {SoftwarePath} {BlockPath} -> {ExportPath}",
                                pex.Data?["softwarePath"], pex.Data?["blockPath"], pex.Data?["exportPath"]);

                            throw new McpException(msg);
                        }

                    case TiaMcpServer.Siemens.PortalErrorCode.InvalidParams:
                    case TiaMcpServer.Siemens.PortalErrorCode.InvalidState:
                        {
                            throw new McpException(pex.Message);
                        }
                }

                // Fallback
                throw new McpException(pex.Message);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error exporting block from '{blockPath}' to '{exportPath}': {ex.Message}", ex);
            }
        }

        private static string BuildBlockPathSuggestion(string softwarePath, string blockPath)
        {
            if (string.IsNullOrEmpty(blockPath) || blockPath.Contains('/')) return string.Empty;
            try
            {
                var escaped = Regex.Escape(blockPath);
                var blocks = Portal.GetBlocks(softwarePath, $"^{escaped}$");
                if (blocks == null || blocks.Count == 0)
                {
                    blocks = Portal.GetBlocks(softwarePath, escaped);
                }

                var candidates = blocks
                    .Take(10)
                    .Select(b =>
                    {
                        var name = b.Name;
                        var parts = new List<string> { name };
                        var parent = b.Parent;
                        while (parent != null)
                        {
                            if (parent is PlcBlockSystemGroup) break;
                            if (parent is PlcBlockGroup grp)
                            {
                                parts.Insert(0, grp.Name);
                                parent = grp.Parent;
                            }
                            else break;
                        }
                        if (parts.Count > 1) parts.RemoveAt(0);
                        return string.Join("/", parts);
                    })
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return candidates.Count > 0 ? $" Did you mean: {string.Join(", ", candidates)}?" : string.Empty;
            }
            catch
            {
                return string.Empty; // best effort only
            }
        }

        [WriteTool]
        [McpServerTool(Name = "ImportXmlBlock", Title = "Import block from XML", Destructive = true, Idempotent = true, OpenWorld = false), Description("Use to bring in a whole block from XML; to change one network prefer 'EditBlockNetwork'. Import one program block from an XML file into a block group; LAD/FBD parts out of flow order are sorted in a copy first. An existing block of the same name is replaced; its previous XML is saved first and returned as 'backup'. Refused when that block was changed after the file was written (e.g. an older copy of the file), unless 'allowOlderFile'")]
        public static ResponseImportXmlBlock ImportXmlBlock(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("importPath: absolute path of the .xml file on the PC running this server, e.g. one written by 'ExportXmlBlock'")] string importPath,
            [Description("groupPath: block group that receives the block, relative to 'Program blocks' and '/'-separated, e.g. 'Motion/Data'; empty string for the Program blocks root. Left out: the group of the existing block of that name, else the root")] string? groupPath = null,
            [Description("allowOlderFile: import even when the object it replaces was changed in TIA Portal after the file was written (default false: refused, an older file would undo that change)")] bool allowOlderFile = false)
        {
            WritePolicy.EnsureEnabled(nameof(ImportXmlBlock));

            try
            {
                var backup = Portal.BackupBlockReplacedByImport(softwarePath, importPath, nameof(ImportXmlBlock), allowOlderFile);

                var notes = new List<string>();
                if (Portal.ImportXmlBlock(softwarePath, groupPath, importPath, notes))
                {
                    return new ResponseImportXmlBlock
                    {
                        Backup = backup.Path,
                        BackupWarning = backup.Warning,
                        Message = $"Block imported from '{importPath}'" + (groupPath != null ? $" to '{groupPath}'" : string.Empty) +
                                  (notes.Count > 0 ? ". " + string.Join(" ", notes) : string.Empty) + BackupNote(backup),
                        Meta = new JsonObject
                        {
                            ["timestamp"] = DateTime.Now,
                            ["success"] = true
                        }
                    };
                }
                else
                {
                    throw new McpException($"Failed importing block from '{importPath}' to '{groupPath}'");
                }
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error importing block from '{importPath}' to '{groupPath}': {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "ExportXmlBlocks", Title = "Export blocks as XML", Destructive = true, Idempotent = true, OpenWorld = false), Description("Export the program blocks of a PLC software as XML files, all of them or those whose name matches a regular expression. With preservePath the group folders are recreated below exportPath. Stops after about 30-40 s with 'nextStartAt': call again with startAt=nextStartAt and the same regexName")]
        public static async Task<ResponseExportXmlBlocks> ExportXmlBlocks(
            IProgress<ProgressNotificationValue> progress,
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("exportPath: absolute directory on the PC running this server, e.g. 'C:\\Temp\\export'; relative paths are rejected. Files are named after the blocks")] string exportPath,
            [Description("regexName: regular expression on the block name, matched anywhere ('St1' also matches St10; ^...$ for an exact name); empty finds all")] string regexName = "",
            [Description("preservePath: preserves the path/structure of the PLC software")] bool preservePath = false,
            [Description("includeAttributes: return each exported object's Openness attributes (about 30 each); pass false for a large export, the files are written either way")] bool includeAttributes = true,
            [Description("startAt: continue an export that stopped on time: the 'nextStartAt' of the previous call (default 0)")] int startAt = 0)
        {
            var startTime = DateTime.Now;
            
            try
            {
                // First, get the list of blocks to determine total count
                Logger?.LogInformation($"Starting export of blocks from '{softwarePath}' to '{exportPath}'");
                
                var allBlocks = await Task.Run(() => Portal.GetBlocks(softwarePath, regexName));
                var totalBlocks = allBlocks?.Count ?? 0;

                if (totalBlocks == 0)
                {
                    progress.Report(new ProgressNotificationValue { Progress = 0, Total = 0, Message = "No blocks found to export" });
                    
                    return new ResponseExportXmlBlocks
                    {
                        Message = $"No blocks found with regex '{regexName}' in '{softwarePath}'",
                        Items = new List<ResponseBlockInfo>(),
                        Meta = new JsonObject
                        {
                            ["timestamp"] = DateTime.Now,
                            ["success"] = true,
                            ["totalBlocks"] = 0,
                            ["exportedBlocks"] = 0,
                            ["duration"] = (DateTime.Now - startTime).TotalSeconds
                        }
                    };
                }

                // Send initial progress notification
                progress.Report(new ProgressNotificationValue { Progress = 0, Total = totalBlocks, Message = $"Starting export of {totalBlocks} blocks..." });

                // Export blocks asynchronously
                var (exportedBlocks, failures, nextStartAt) = await Task.Run(() => Portal.ExportXmlBlocksPaged(softwarePath, exportPath, regexName, preservePath, startAt, TimeSpan.FromSeconds(30)));

                // Build list of inconsistent (skipped) blocks for reporting
                var inconsistentInfos = new List<ResponseBlockInfo>();
                if (allBlocks != null)
                {
                    // only the part of the list this call went through, so a paged export reports each once
                    foreach (var b in allBlocks.Skip(Math.Max(0, startAt)).Take((nextStartAt ?? totalBlocks) - Math.Max(0, startAt)))
                    {
                        if (b != null && b.IsConsistent == false)
                        {
                            var attrs = includeAttributes ? Helper.GetAttributeList(b, Helper.BlockFields) : null;
                            inconsistentInfos.Add(new ResponseBlockInfo
                            {
                                Path = Portal.GetBlockPath(b),
                                Name = b.Name,
                                TypeName = b.GetType().Name,
                                Namespace = Helper.NullIfEmpty(b.Namespace),
                                ProgrammingLanguage = Enum.GetName(typeof(ProgrammingLanguage), b.ProgrammingLanguage),
                                MemoryLayout = Enum.GetName(typeof(MemoryLayout), b.MemoryLayout),
                                IsConsistent = b.IsConsistent,
                                HeaderName = Helper.NullIfEmpty(b.HeaderName),
                                ModifiedDate = b.ModifiedDate,
                                IsKnowHowProtected = b.IsKnowHowProtected,
                                Attributes = attrs,
                            });
                        }
                    }
                }

                // Send progress update after export completion
                var exportedCount = exportedBlocks.Count;
                progress.Report(new ProgressNotificationValue { Progress = exportedCount, Total = totalBlocks, Message = $"Exported {exportedCount} of {totalBlocks} blocks" });

                var responseList = new List<ResponseBlockInfo>();

                foreach (var block in exportedBlocks)
                {
                    if (block != null)
                    {
                        var attributes = includeAttributes ? Helper.GetAttributeList(block, Helper.BlockFields) : null;

                        responseList.Add(new ResponseBlockInfo
                        {
                            Path = Portal.GetBlockPath(block),
                            Name = block.Name,
                            TypeName = block.GetType().Name,
                            Namespace = Helper.NullIfEmpty(block.Namespace),
                            ProgrammingLanguage = Enum.GetName(typeof(ProgrammingLanguage), block.ProgrammingLanguage),
                            MemoryLayout = Enum.GetName(typeof(MemoryLayout), block.MemoryLayout),
                            IsConsistent = block.IsConsistent,
                            HeaderName = Helper.NullIfEmpty(block.HeaderName),
                            ModifiedDate = block.ModifiedDate,
                            IsKnowHowProtected = block.IsKnowHowProtected,
                            Attributes = attributes,
                        });
                    }
                }

                // Send final progress notification
                progress.Report(new ProgressNotificationValue { Progress = exportedCount, Total = totalBlocks, Message = $"Export completed: {exportedCount} blocks exported successfully" });

                var duration = (DateTime.Now - startTime).TotalSeconds;
                Logger?.LogInformation($"Export completed: {exportedCount} blocks exported in {duration:F2} seconds");

                var success = failures.Count == 0;
                var paged = nextStartAt.HasValue
                    ? $" Stopped after {duration:0} s at block {nextStartAt.Value} of {totalBlocks} to stay inside the client timeout - call again with startAt={nextStartAt.Value}."
                    : string.Empty;
                return new ResponseExportXmlBlocks
                {
                    Message = (success
                        ? $"Export completed: {exportedCount} blocks with regex '{regexName}' exported from '{softwarePath}' to '{exportPath}'"
                        : $"Export completed with {failures.Count} failure(s): {exportedCount} of {totalBlocks} blocks exported from '{softwarePath}' to '{exportPath}'. First failure: {failures[0]}") + paged,
                    NextStartAt = nextStartAt,
                    Items = responseList,
                    Inconsistent = inconsistentInfos,
                    Failures = success ? null : failures,
                    Meta = new JsonObject
                    {
                        ["timestamp"] = DateTime.Now,
                        ["success"] = success,
                        ["totalBlocks"] = totalBlocks,
                        ["exportedBlocks"] = exportedCount,
                        ["inconsistentBlocks"] = inconsistentInfos.Count,
                        ["failureCount"] = failures.Count,
                        ["duration"] = duration
                    }
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                // Send error progress notification if we have a progress token
                progress.Report(new ProgressNotificationValue { Progress = 0, Total = 0, Message = $"Export failed: {ex.Message}" });
                
                Logger?.LogError(ex, $"Failed exporting blocks with '{regexName}' from '{softwarePath}' to {exportPath}");
                throw new McpException($"Unexpected error exporting blocks with '{regexName}' from '{softwarePath}' to {exportPath}: {ex.Message}", ex);
            }
        }

        #endregion

        #region source

        [McpServerTool(Name = "GetBlockInterface", Title = "Get block interface", ReadOnly = true, OpenWorld = false),
         Description("List the interface members of a block with data type and attributes. Data block: the attributes TIA Portal reports (detail 'compact', the default, leaves out Name/DataTypeName repeats, DefaultValue/Snapshot equal to StartValue and usual values such as ExternalAccessible True; 'full' lists all), no export, works on inconsistent blocks. FB, FC, OB: read from an export (block consistent, PLC offline), names as 'Static.sDone', attributes Section, Remanence (FB: Retain, NonRetain or SetInIDB = decided in each instance DB), StartValue, Comment")]
        public static ResponseBlockInterface GetBlockInterface(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: root-relative path of the block, e.g. '1_Tests/DB_Block_1' or 'Motion/FB_AxisHome'")] string blockPath,
            [Description(ResponseCompaction.DetailDescription)] string detail = "compact",
            [Description("offset: number of members to skip, for paging through a large block. Default 0")] int offset = 0,
            [Description("limit: maximum number of members to return (default 300); 0 returns all. 'totalCount' is the number before paging")] int limit = ResponseCompaction.DefaultListLimit,
            [Description(ResponseCompaction.FormatDescription)] string format = "json")
        {
            try
            {
                var full = ResponseCompaction.IsFull(detail);
                var csv = ResponseCompaction.IsCsv(format);
                ResponseCompaction.CheckPaging(offset, limit);

                var members = Portal.GetBlockInterface(softwarePath, blockPath);
                var page = ResponseCompaction.Page(members, offset, limit);
                var items = page.Select(m => new ResponseInterfaceMember
                {
                    Name = m.Name,
                    DataTypeName = m.DataTypeName,
                    Attributes = full ? m.Attributes : ResponseCompaction.CompactMemberAttributes(m.Name, m.DataTypeName, m.Attributes)
                }).ToList();

                return new ResponseBlockInterface
                {
                    Message = $"'{blockPath}' has {members.Count} member(s)" + ResponseCompaction.PageNote(page.Count, members.Count, offset),
                    Path = blockPath,
                    Items = csv ? null : items,
                    Csv = csv
                        ? ResponseCompaction.ToCsv(new[] { "name", "dataTypeName" },
                            items.Select(m => (new string?[] { m.Name, m.DataTypeName }, m.Attributes)))
                        : null,
                    TotalCount = members.Count,
                    Meta = Ok(new JsonObject { ["memberCount"] = members.Count })
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error reading the interface of '{blockPath}': {ex.Message}", ex);
            }
        }

        #endregion

        // From the former McpServerWrite.Blocks.cs:
        // Write tools for program blocks, PLC data types and their groups.
        //
        // Callers: registered by Program.BuildTools() under '--allow-write'; also invoked
        // directly by the write test class. Affected API: additive - a partial of McpServer; the tools are marked [WriteTool].
        // No file I/O; changes are in memory until SaveProject / SaveSession.
        //
        // Openness offers no generic "create block" and no move/copy, so the creation surface here
        // is CreateFB and CreateInstanceDB only - anything else arrives through ImportXmlBlock.

        // From the former McpServerWrite.MoveCopy.cs:
        // Write tools that copy or move program blocks and PLC data types between groups.
        //
        // Callers: registered by Program.BuildTools() under '--allow-write'; also invoked
        // directly by the write test class. Affected API: additive - a partial of McpServer; the tools are marked [WriteTool].
        // File I/O: none of its own; Portal writes and removes a temporary XML per call.
        //
        // Openness exposes no move or copy operation for these objects, so each tool is composed
        // from export, import and (for a move) deleting the source. The tool descriptions say so,
        // because the composition is observable: the object must be consistent, and its block
        // number travels with it, so importing into the same PLC can collide.

        #region groups (write)

        [WriteTool]
        [McpServerTool(Name = "CreateBlockGroup", Title = "Create block group", Destructive = true, OpenWorld = false),
         Description("Create a group below the Program blocks root of the PLC software")]
        public static ResponseCreated CreateBlockGroup(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("parentGroupPath: root-relative path of the parent group; empty creates directly below Program blocks")] string parentGroupPath,
            [Description("name: name of the new group, without a slash")] string name)
        {
            return Guarded(nameof(CreateBlockGroup), () =>
            {
                Portal.CreateBlockGroup(softwarePath, parentGroupPath, name);
                return Created("Block group", name, JoinPath(parentGroupPath, name));
            });
        }

        [WriteTool]
        [McpServerTool(Name = "DeleteBlockGroup", Title = "Delete block group", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Delete a block group and everything inside it. Every block in it is saved first as XML into one folder (subgroups as subfolders), returned as 'backup', for re-import with 'ImportXmlBlock'; inconsistent blocks cannot be exported and are named in 'backupWarning'. The Program blocks system group itself cannot be deleted")]
        public static ResponseDeleted DeleteBlockGroup(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: root-relative path of the group to delete, e.g. Common/CarrierRegister")] string groupPath)
        {
            var backup = BackupFirst(nameof(DeleteBlockGroup), () => Portal.BackupBlockGroup(softwarePath, groupPath, nameof(DeleteBlockGroup)));

            return Guarded(nameof(DeleteBlockGroup), () =>
            {
                Portal.DeleteBlockGroup(softwarePath, groupPath);
                return WithBackup(Deleted("Block group", groupPath), backup);
            });
        }

        #endregion

        #region blocks and types (write)

        [WriteTool]
        [McpServerTool(Name = "EditBlockNetwork", Title = "Replace, insert or delete a network", Destructive = true, Idempotent = false, OpenWorld = false),
         Description("Use to replace, insert or delete one network of a block instead of editing the whole block XML: the new network comes from an XML file (e.g. another block's export) or SCL text ('sclFile'). LAD/FBD parts are put into the flow order TIA requires and IDs renumbered; the block is backed up first; 'previewFile' only writes the edited XML. An inconsistent block is compiled on its own first. The whole block is re-imported, so its interface timestamp changes: an FB's instance DBs recompile and may be reinitialized at the next download")]
        public static ResponseNetworkEdit EditBlockNetwork(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: root-relative path of the block, e.g. Motion/FB_AxisHome")] string blockPath,
            [Description("action: 'replace', 'insert' (before networkIndex; the network count appends at the end) or 'delete'")] string action,
            [Description("networkIndex: 0-based network number in the block (network 1 in TIA is 0), as 'GetNetworkSource' numbers them")] int networkIndex,
            [Description("networkFile: for replace/insert, absolute path of an XML file holding the network (<SW.Blocks.CompileUnit>), e.g. a block export")] string networkFile = "",
            [Description("sourceNetworkIndex: which network of networkFile to take, 0-based (default 0)")] int sourceNetworkIndex = 0,
            [Description("previewFile: optional absolute path; the edited block XML is written there and nothing is imported")] string previewFile = "",
            [Description("sclFile: for replace/insert, instead of networkFile: absolute path of a text file with the SCL statements of the new network ('#' names refer to this block's interface). TIA compiles it in a scratch FB that is deleted again, also in preview")] string sclFile = "",
            [Description("title: optional network title for replace/insert, e.g. 'Camera : Result Check'. Empty (default) keeps the replaced network's title and comment when the new network has none (an SCL network never has)")] string title = "",
            [Description("addStatics: optional new Static members (FB only) added in the same import, as SCL declarations, e.g. 'sDone : Bool; sCnt : Int := 0; aOld : Array[1..2] of Bool'; a leading RETAIN (or SetInIDB) makes one retentive: 'RETAIN sZero : Real'. The new network can use them right away. For Structs or other sections use 'EditBlockInterface'")] string addStatics = "",
            [Description("compile: compile the block right after the change and return the compiler result in 'compile' (default false), so the next edit does not find it inconsistent. The change stays even if the compile reports errors")] bool compile = false)
        {
            WritePolicy.EnsureEnabled(nameof(EditBlockNetwork));

            try
            {
                if (!string.IsNullOrWhiteSpace(networkFile))
                {
                    Operation.RequireAbsolutePath(networkFile, nameof(networkFile));
                }

                if (!string.IsNullOrWhiteSpace(previewFile))
                {
                    Operation.RequireAbsolutePath(previewFile, nameof(previewFile));
                }

                if (!string.IsNullOrWhiteSpace(sclFile))
                {
                    Operation.RequireAbsolutePath(sclFile, nameof(sclFile));
                }

                var result = Portal.EditBlockNetwork(softwarePath, blockPath, action, networkIndex, networkFile, sourceNetworkIndex, previewFile, sclFile, title, addStatics);
                return NetworkEdited(result, action, networkIndex, title, string.Empty, compile, softwarePath);
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error editing a network of '{blockPath}': {ex.Message}", ex);
            }
        }

        [WriteTool]
        [McpServerTool(Name = "CopyNetwork", Title = "Copy a network to another block", Destructive = true, Idempotent = false, OpenWorld = false),
         Description("Use to copy one network into another block (or the same one) with names replaced, e.g. a Station1 network rolled out to Station2 with 'Station1'->'Station2'. LAD, FBD and SCL; replacements are literal, in order, over the whole network incl. title and comment, and the reply counts each one. Inserts or replaces like 'EditBlockNetwork'; 'addStatics' adds Static members the copy needs; 'previewFile' writes the edited XML without importing. Inconsistent blocks are compiled on their own first")]
        public static ResponseNetworkEdit CopyNetwork(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("sourceBlockPath: root-relative path of the block to copy from, e.g. 'Vision/Station1_Camera_Interface'")] string sourceBlockPath,
            [Description("sourceNetworkIndex: 0-based network number in the source block (network 1 in TIA is 0)")] int sourceNetworkIndex,
            [Description("targetBlockPath: root-relative path of the block to copy into")] string targetBlockPath,
            [Description("networkIndex: 0-based position in the target: the network to replace, or the one to insert before (the network count appends at the end)")] int networkIndex,
            [Description("action: 'insert' (default) or 'replace'")] string action = "insert",
            [Description("renames: optional JSON object of text to replace in the copied network, applied in order, e.g. '{\"Station1\":\"Station2\",\"Camera1\":\"Camera2\"}'")] string renames = "",
            [Description("addStatics: optional new Static members of the target FB, as SCL declarations, e.g. 'sDone : Bool; aOld : Array[1..2] of Bool'")] string addStatics = "",
            [Description("title: optional title for the copied network; empty keeps the source network's title")] string title = "",
            [Description("previewFile: optional absolute path; the edited target block XML is written there and nothing is imported")] string previewFile = "",
            [Description("compile: compile the block right after the change and return the compiler result in 'compile' (default false), so the next edit does not find it inconsistent. The change stays even if the compile reports errors")] bool compile = false)
        {
            WritePolicy.EnsureEnabled(nameof(CopyNetwork));

            try
            {
                if (!string.IsNullOrWhiteSpace(previewFile))
                {
                    Operation.RequireAbsolutePath(previewFile, nameof(previewFile));
                }

                var pairs = string.IsNullOrWhiteSpace(renames) ? new List<KeyValuePair<string, string>>() : ParsePropertyObject(renames);
                var result = Portal.CopyNetwork(softwarePath, sourceBlockPath, sourceNetworkIndex, targetBlockPath, action, networkIndex, pairs, addStatics, previewFile, title);
                var counts = result.Renamed.Count == 0
                    ? string.Empty
                    : " Replaced: " + string.Join(", ", result.Renamed.Select(r => $"'{r.Key}' x{r.Value}")) + "." +
                      (result.Renamed.Any(r => r.Value == 0) ? " A replacement with x0 did not occur in the network; check its spelling." : string.Empty);

                return NetworkEdited(result, action, networkIndex, title, $" Copied from network {sourceNetworkIndex} of '{sourceBlockPath}'.{counts}", compile, softwarePath);
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error copying a network to '{targetBlockPath}': {ex.Message}", ex);
            }
        }

        private static ResponseNetworkEdit NetworkEdited(Portal.NetworkEditResult result, string action, int networkIndex, string title, string extra,
            bool compile = false, string softwarePath = "")
        {
            var (compiled, compileError) = CompileAfterEdit(compile && result.PreviewFile == null,
                () => Portal.CompileCodeBlock(softwarePath, result.BlockPath));

            var verb = action.Trim().ToLowerInvariant() switch
            {
                "delete" => "deleted",
                "insert" => "inserted",
                _ => "replaced"
            };

            var message = result.PreviewFile != null
                ? $"Preview: network {networkIndex} {verb} in '{result.BlockPath}' ({result.NetworksBefore} -> {result.NetworksAfter} networks), written to '{result.PreviewFile}'. Nothing was imported."
                : $"Network {networkIndex} {verb} in '{result.BlockPath}' ({result.NetworksBefore} -> {result.NetworksAfter} networks). " +
                  (compiled != null
                      ? $"Compiled: {compiled.State}, {compiled.ErrorCount} error(s), {compiled.WarningCount} warning(s)" + (compiled.State == CompilerResultState.Error ? "; the change was kept, fix the errors listed in 'compile'. " : ". ")
                      : compileError != null ? $"Not compiled: {compileError} " : "Compile the block to check it ('CompileCodeBlock' or 'compile' true). ") + SaveHint;

            if (result.CompiledFirst.Count > 0)
            {
                message += $" Compiled first because it was inconsistent: {string.Join(", ", result.CompiledFirst.Select(n => $"'{n}'"))}.";
            }

            if (result.PartsReordered > 0)
            {
                message += $" {result.PartsReordered} LAD/FBD part(s) were moved into flow order.";
            }

            if (result.SclCompiled)
            {
                message += " The SCL text compiled in a scratch FB, which was deleted again.";
            }

            if (result.TitleSet)
            {
                message += $" Network title set to '{title}'.";
            }
            else if (result.TextsKept.Count > 0)
            {
                message += $" Kept the replaced network's {string.Join(" and ", result.TextsKept.Select(t => t.ToLowerInvariant()))}.";
            }

            if (result.StaticsAdded.Count > 0)
            {
                message += $" Static member(s) added: {string.Join(", ", result.StaticsAdded)}.";
            }

            if (result.PreviewFile == null)
            {
                message += " NOTE: the whole block was re-imported, so its interface timestamp changed even if no member did: " +
                           "instance DBs of an FB must be recompiled and their actual values may be reset to start values at the next download. " +
                           "For a running machine where that matters, make the change in the TIA editor instead.";
            }

            message += extra;

            var backup = new Portal.BackupResult { Path = result.Backup, Warning = result.BackupWarning };

            return new ResponseNetworkEdit
            {
                BlockPath = result.BlockPath,
                Action = verb,
                NetworkIndex = networkIndex,
                NetworksBefore = result.NetworksBefore,
                NetworksAfter = result.NetworksAfter,
                PartsReordered = result.PartsReordered,
                Backup = result.Backup,
                BackupWarning = result.BackupWarning,
                PreviewFile = result.PreviewFile,
                Compile = compiled == null ? null : BuildCompileResponse(compiled, result.BlockPath),
                Message = message + BackupNote(backup),
                Meta = result.PreviewFile != null
                    ? new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                    : OkMeta()
            };
        }

        [WriteTool]
        [McpServerTool(Name = "EditBlockInterface", Title = "Add, change or delete a block interface member", Destructive = true, Idempotent = false, OpenWorld = false),
         Description("Use to add, change or delete interface variables of an FB, FC, OB or global DB (Input, Output, InOut, Static, Temp, Constant) instead of editing the block XML, e.g. a new Static Bool before a network uses it. Exported, changed, backed up and imported again; several members in one call with 'moreMembers'; 'previewFile' only writes the edited XML. Instance DBs follow their FB. The block must be consistent; compile it afterwards or pass 'compile' true")]
        public static ResponseInterfaceEdit EditBlockInterface(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: root-relative path of the block, e.g. Motion/FB_AxisHome")] string blockPath,
            [Description("action: 'add', 'update' (change data type, start value or comment) or 'delete'")] string action,
            [Description("section: Input, Output, InOut, Static, Temp or Constant (Return: an FC's return type, update only), e.g. 'Static'")] string section,
            [Description("memberPath: the member inside the section, '.'-separated into Structs, e.g. 'bNew' or 'aux.bNew'; quote a name that contains dots, e.g. 'S.\"command.Busy\"'")] string memberPath,
            [Description("dataType: required for add, optional for update, e.g. 'Bool', 'Int', 'Array[1..10] of Int', '\"UDT_Axis\"', 'Struct', 'TON_TIME'")] string dataType = "",
            [Description("startValue: optional start value (constant value for Constant), e.g. 'false', '10', '1.5'")] string startValue = "",
            [Description("comment: optional member comment, e.g. 'Homing done'")] string comment = "",
            [Description("afterMember: add only, optional name of the member to insert after (same level), e.g. 'Result_Data_Quantity'; empty appends at the end")] string afterMember = "",
            [Description("previewFile: optional absolute path; the edited block XML is written there and nothing is imported")] string previewFile = "",
            [Description("moreMembers: optional JSON array of further member edits done in the same import, one object each with the fields above, e.g. '[{\"memberPath\":\"bDone\",\"dataType\":\"Bool\"},{\"action\":\"delete\",\"section\":\"Temp\",\"memberPath\":\"tOld\"}]'; an item without action or section uses this call's")] string moreMembers = "",
            [Description("compile: compile the block right after the change and return the compiler result in 'compile' (default false). The change stays even if the compile reports errors")] bool compile = false,
            [Description("retain: add/update, optional 'Retain', 'NonRetain' or 'SetInIDB' (FB member: decided in each instance DB) for a top-level Input, Output, InOut or Static member; empty leaves it as it is. Also a 'retain' field in 'moreMembers'")] string retain = "")
        {
            WritePolicy.EnsureEnabled(nameof(EditBlockInterface));

            try
            {
                if (!string.IsNullOrWhiteSpace(previewFile))
                {
                    Operation.RequireAbsolutePath(previewFile, nameof(previewFile));
                }

                var result = Portal.EditBlockInterface(softwarePath, blockPath, action, section, memberPath, dataType, startValue, comment, afterMember, previewFile,
                    ParseMoreMembers(moreMembers), retain);
                var (compiled, compileError) = CompileAfterEdit(compile && result.PreviewFile == null,
                    () => Portal.CompileCodeBlock(softwarePath, result.BlockPath));
                return InterfaceEdited(result, action, "block",
                    compiled == null
                        ? "Compile the block ('CompileCodeBlock'); callers of an FB/FC and code using a deleted member may need it too."
                        : "Callers of an FB/FC and code using a deleted member may need a compile too.",
                    compiled, compileError);
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error editing the interface of '{blockPath}': {ex.Message}", ex);
            }
        }

        [WriteTool]
        [McpServerTool(Name = "EditTypeInterface", Title = "Add, change or delete a UDT member", Destructive = true, Idempotent = false, OpenWorld = false),
         Description("Use to add, change or delete members of a PLC data type (UDT) instead of editing the type XML. Exported, changed, backed up and imported again; several members with 'moreMembers'; 'compile' true compiles the type too; 'previewFile' only writes the edited XML. Blocks and DBs using the type stay inconsistent until compiled")]
        public static ResponseInterfaceEdit EditTypeInterface(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("typePath: root-relative path of the type in 'PLC data types', e.g. 'Servo/UDT_Origin'")] string typePath,
            [Description("action: 'add', 'update' (change data type, start value or comment) or 'delete'")] string action,
            [Description("memberPath: the member, '.'-separated into Structs, e.g. 'OriginOffset' or 'Speed.Creep'; quote a name that contains dots, e.g. '\"command.Busy\"'")] string memberPath,
            [Description("dataType: required for add, optional for update, e.g. 'Real', 'Bool', 'Array[1..10] of Int', '\"UDT_Axis\"', 'Struct'")] string dataType = "",
            [Description("startValue: optional default value, e.g. '2.0', 'false'")] string startValue = "",
            [Description("comment: optional member comment, e.g. 'Offset after homing [mm]'")] string comment = "",
            [Description("afterMember: add only, optional name of the member to insert after (same level), e.g. 'OriginOffset'; empty appends at the end")] string afterMember = "",
            [Description("previewFile: optional absolute path; the edited type XML is written there and nothing is imported")] string previewFile = "",
            [Description("moreMembers: optional JSON array of further member edits done in the same import, one object each with the fields above, e.g. '[{\"memberPath\":\"Speed\",\"dataType\":\"Real\"},{\"action\":\"delete\",\"memberPath\":\"Old\"}]'; an item without action uses this call's")] string moreMembers = "",
            [Description("compile: compile the type right after the change and return the compiler result in 'compile' (default false). Blocks using the type still need a compile")] bool compile = false)
        {
            WritePolicy.EnsureEnabled(nameof(EditTypeInterface));

            try
            {
                if (!string.IsNullOrWhiteSpace(previewFile))
                {
                    Operation.RequireAbsolutePath(previewFile, nameof(previewFile));
                }

                var result = Portal.EditTypeInterface(softwarePath, typePath, action, memberPath, dataType, startValue, comment, afterMember, previewFile,
                    ParseMoreMembers(moreMembers));
                var (compiled, compileError) = CompileAfterEdit(compile && result.PreviewFile == null,
                    () => Portal.CompileType(softwarePath, result.BlockPath));
                return InterfaceEdited(result, action, "type", "Compile the PLC software ('CompileSoftware') so the blocks and DBs using the type are updated.",
                    compiled, compileError);
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error editing type '{typePath}': {ex.Message}", ex);
            }
        }

        /// <summary>The 'moreMembers' JSON array of an interface edit tool; empty gives none.</summary>
        private static List<Portal.InterfaceEditSpec>? ParseMoreMembers(string moreMembers)
        {
            if (string.IsNullOrWhiteSpace(moreMembers))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<List<Portal.InterfaceEditSpec>>(moreMembers,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                    ?? new List<Portal.InterfaceEditSpec>();
            }
            catch (JsonException ex)
            {
                throw new McpException(
                    $"'moreMembers' is not a JSON array of member edits ({ex.Message}). Example: " +
                    "[{\"memberPath\":\"bDone\",\"dataType\":\"Bool\"},{\"action\":\"delete\",\"memberPath\":\"tOld\"}]", ex);
            }
        }

        /// <summary>
        /// The optional compile after an interface edit. The edit is already imported, so a
        /// refused compile is reported with the edit instead of failing the call.
        /// </summary>
        private static (CompilerResult? Result, string? Error) CompileAfterEdit(bool compile, Func<CompilerResult?> run)
        {
            if (!compile)
            {
                return (null, null);
            }

            try
            {
                var result = run();
                return (result, result == null ? "TIA Portal returned no compiler result." : null);
            }
            catch (PortalException ex)
            {
                return (null, ex.Message);
            }
        }

        private static ResponseInterfaceEdit InterfaceEdited(Portal.InterfaceEditResult result, string action, string what, string compileHint,
            CompilerResult? compiled = null, string? compileError = null)
        {
            var verb = action.Trim().ToLowerInvariant() switch
            {
                "add" => "added",
                "delete" => "deleted",
                _ => "updated"
            };

            var change = result.Before != null && result.After != null
                ? $"'{result.Before}' -> '{result.After}'"
                : $"'{result.After ?? result.Before}'";

            var section = result.Section == "None" ? "Member" : $"{result.Section} member";

            var edited = result.Edits.Count > 1
                ? $"{result.Edits.Count} member edits in {what} '{result.BlockPath}': " +
                  string.Join("; ", result.Edits.Select(e => $"{e.Action} {(e.Section == "None" ? string.Empty : e.Section + " ")}" +
                      (e.Before != null && e.After != null ? $"'{e.Before}' -> '{e.After}'" : $"'{e.After ?? e.Before}'")))
                : $"{section} {change} {verb} in {what} '{result.BlockPath}'";

            var compileResponse = compiled == null ? null : BuildCompileResponse(compiled, result.BlockPath);
            var compileNote = compiled == null
                ? (compileError == null ? compileHint : $"Not compiled: {compileError} {compileHint}")
                : $"Compiled: {compiled.State}, {compiled.ErrorCount} error(s), {compiled.WarningCount} warning(s)" +
                  (compiled.State == CompilerResultState.Error ? "; the change was kept, fix the errors listed in 'compile'. " : ". ") + compileHint;

            var message = result.PreviewFile != null
                ? $"Preview: {edited}, written to '{result.PreviewFile}'. Nothing was imported."
                : $"{edited}. {compileNote} {SaveHint}";

            if (result.CompiledFirst)
            {
                message += $" '{result.BlockPath}' was inconsistent and was compiled first.";
            }

            var backup = new Portal.BackupResult { Path = result.Backup, Warning = result.BackupWarning };

            return new ResponseInterfaceEdit
            {
                BlockPath = result.BlockPath,
                Action = verb,
                Section = result.Section,
                MemberPath = result.MemberPath,
                Before = result.Before,
                After = result.After,
                Backup = result.Backup,
                BackupWarning = result.BackupWarning,
                PreviewFile = result.PreviewFile,
                Edits = result.Edits.Count > 1 ? result.Edits : null,
                Compile = compileResponse,
                Message = message + BackupNote(backup),
                Meta = result.PreviewFile != null
                    ? new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                    : OkMeta()
            };
        }

        [WriteTool]
        [McpServerTool(Name = "DeleteBlock", Title = "Delete block", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Delete a program block. Its XML is saved first and returned as 'backup', for re-import with 'ImportXmlBlock'. Know-how protected blocks are rejected: remove the protection in TIA Portal first")]
        public static ResponseDeleted DeleteBlock(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: root-relative path of the block, e.g. 1_Tests/FC_Block_1")] string blockPath)
        {
            return Guarded(nameof(DeleteBlock), () =>
            {
                var backup = Portal.BackupBlock(softwarePath, blockPath, nameof(DeleteBlock));
                Portal.DeleteBlock(softwarePath, blockPath);
                return WithBackup(Deleted("Block", blockPath), backup);
            });
        }

        [WriteTool]
        [McpServerTool(Name = "RenameBlock", Title = "Rename block", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Rename a program block. Know-how protected blocks are rejected")]
        public static ResponseRenamed RenameBlock(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: root-relative path of the block, e.g. 1_Tests/FC_Block_1")] string blockPath,
            [Description("newName: the new block name, without a slash")] string newName)
        {
            return Guarded(nameof(RenameBlock), () =>
            {
                Portal.RenameBlock(softwarePath, blockPath, newName);
                return Renamed("Block", blockPath, newName, ReplaceLeaf(blockPath, newName));
            });
        }

        [WriteTool]
        [McpServerTool(Name = "CreateFB", Title = "Create function block", Destructive = true, OpenWorld = false),
         Description("Create an empty function block. Openness has no generic create-block operation: FB and instance DB are the only kinds creatable without importing XML")]
        public static ResponseCreated CreateFB(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: root-relative block group that receives the FB; empty uses the Program blocks root")] string groupPath,
            [Description("name: name of the new function block, without a slash")] string name,
            [Description("language: programming language such as LAD (default), FBD, STL, SCL or GRAPH")] string language = "LAD",
            [Description("autoNumber: let TIA Portal assign the block number (default true)")] bool autoNumber = true,
            [Description("number: explicit block number, used only when autoNumber is false")] int number = 0)
        {
            return Guarded(nameof(CreateFB), () =>
            {
                var block = Portal.CreateFB(softwarePath, groupPath, name, autoNumber, number, language);
                return Created("FB", block.Name, JoinPath(groupPath, block.Name));
            });
        }

        [WriteTool]
        [McpServerTool(Name = "CreateInstanceDB", Title = "Create instance data block", Destructive = true, OpenWorld = false),
         Description("Create an instance data block for an existing function block")]
        public static ResponseCreated CreateInstanceDB(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("groupPath: root-relative block group that receives the DB; empty uses the Program blocks root")] string groupPath,
            [Description("name: name of the new instance data block, without a slash")] string name,
            [Description("instanceOfName: name of the function block this instance DB belongs to")] string instanceOfName,
            [Description("autoNumber: let TIA Portal assign the block number (default true)")] bool autoNumber = true,
            [Description("number: explicit block number, used only when autoNumber is false")] int number = 0)
        {
            return Guarded(nameof(CreateInstanceDB), () =>
            {
                var block = Portal.CreateInstanceDB(softwarePath, groupPath, name, instanceOfName, autoNumber, number);
                return Created("InstanceDB", block.Name, JoinPath(groupPath, block.Name));
            });
        }

        #endregion

        #region move copy (write)

        [WriteTool]
        [McpServerTool(Name = "CopyBlock", Title = "Copy block", Destructive = true, OpenWorld = false),
         Description("Copy a program block into another block group of the same PLC software. Implemented as export plus import because Openness has no copy operation, so the block must be consistent and keeps its block number")]
        public static ResponseCreated CopyBlock(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: root-relative path of the block to copy, e.g. 1_Tests/FC_Block_1")] string blockPath,
            [Description("targetGroupPath: root-relative block group that receives the copy; empty means the Program blocks root")] string targetGroupPath,
            [Description("overwrite: replace a block of the same name already in the target group (default false)")] bool overwrite = false)
        {
            return Guarded(nameof(CopyBlock), () =>
            {
                var block = Portal.CopyBlock(softwarePath, blockPath, targetGroupPath, overwrite);
                var newPath = JoinPath(targetGroupPath, block.Name);

                return new ResponseCreated
                {
                    Kind = "Block",
                    Name = block.Name,
                    Path = newPath,
                    Message = $"Block '{blockPath}' copied to '{newPath}'. {SaveHint}",
                    Meta = OkMeta()
                };
            });
        }

        [WriteTool]
        [McpServerTool(Name = "MoveBlock", Title = "Move block", Destructive = true, OpenWorld = false),
         Description("Move a program block into another block group of the same PLC software. Implemented as export, import and deleting the original; the original is only removed after the import succeeds")]
        public static ResponseRenamed MoveBlock(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("blockPath: root-relative path of the block to move, e.g. 1_Tests/FC_Block_1")] string blockPath,
            [Description("targetGroupPath: root-relative block group that receives the block; empty means the Program blocks root")] string targetGroupPath,
            [Description("overwrite: replace a block of the same name already in the target group (default false)")] bool overwrite = false)
        {
            return Guarded(nameof(MoveBlock), () =>
            {
                var block = Portal.MoveBlock(softwarePath, blockPath, targetGroupPath, overwrite);
                var newPath = JoinPath(targetGroupPath, block.Name);

                return new ResponseRenamed
                {
                    Kind = "Block",
                    OldPath = blockPath,
                    NewName = block.Name,
                    NewPath = newPath,
                    Message = $"Block '{blockPath}' moved to '{newPath}'. {SaveHint}",
                    Meta = OkMeta()
                };
            });
        }

        #endregion
    }
}
