using ModelContextProtocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpServer.Siemens;
using Siemens.Engineering.HmiUnified.HmiAlarm;
using Siemens.Engineering.HmiUnified.HmiAlarm.HmiAlarmCommon;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        #region hmi tag tables

        [McpServerTool(Name = "GetHmiTagTables", Title = "Get HMI tag tables", ReadOnly = true, OpenWorld = false), Description("Get a list of HMI tag tables from a device's HMI software (Unified Comfort/Advanced Panels only - classic WinCC Comfort/Basic panels aren't supported by this tool). A table inside a tag table group also shows its 'path' (groups and name). Read-only: there's no export tool for HMI tag tables, this Openness version doesn't expose one.")]
        public static ResponseHmiTagTables GetHmiTagTables(
            [Description("softwarePath: HMI software, e.g. 'HMI_1/HMI_RT_1'")] string softwarePath,
            [Description("regexName: defines the name or regular expression to find the tag table. Use empty string (default) to find all")] string regexName = "")
        {
            try
            {
                var list = Portal.GetHmiTagTables(softwarePath, regexName);

                var responseList = list
                    .Where(table => table != null)
                    .Select(table =>
                    {
                        var path = Portal.HmiTagTablePath(table);
                        return new ResponseHmiTagTableInfo { Name = table.Name, Path = path == table.Name ? null : path };
                    })
                    .ToList();

                return new ResponseHmiTagTables
                {
                    Message = $"HMI tag tables with regex '{regexName}' retrieved from '{softwarePath}'",
                    Items = responseList,
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving HMI tag tables with regex '{regexName}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "GetHmiTags", Title = "Get HMI tags", ReadOnly = true, OpenWorld = false), Description("Get a list of tags from a specific HMI tag table (Unified Comfort/Advanced Panels only), including address/PLC-link/connection info")]
        public static ResponseHmiTags GetHmiTags(
            [Description("softwarePath: HMI software, e.g. 'HMI_1/HMI_RT_1'")] string softwarePath,
            [Description("tagTablePath: full path to the HMI tag table, e.g. 'Group/Subgroup/Name' (single names allowed at root level)")] string tagTablePath,
            [Description("regexName: defines the name or regular expression to find the tag. Use empty string (default) to find all")] string regexName = "",
            [Description("detail: 'compact' (default) leaves out hmiDataType equal to dataType, an empty address or comment and the usual values (accessMode SymbolicAccess, acquisitionMode CyclicOnUse, scope System, tagType Simple); 'full' returns every field as before")] string detail = "compact",
            [Description("offset: number of matching tags to skip, for paging. Default 0")] int offset = 0,
            [Description("limit: maximum number of tags to return (default 300); 0 returns all. 'totalCount' is the number of matches before paging")] int limit = ResponseCompaction.DefaultListLimit,
            [Description(ResponseCompaction.FormatDescription)] string format = "json")
        {
            try
            {
                var full = ResponseCompaction.IsFull(detail);
                var csv = ResponseCompaction.IsCsv(format);
                ResponseCompaction.CheckPaging(offset, limit);

                var list = Portal.GetHmiTags(softwarePath, tagTablePath, regexName)
                    .Where(tag => tag != null)
                    .ToList();
                var page = ResponseCompaction.Page(list, offset, limit);

                var responseList = page
                    .Select(tag =>
                    {
                        var accessMode = tag.AccessMode.ToString();
                        var acquisitionMode = tag.AcquisitionMode.ToString();
                        var scope = tag.Scope.ToString();
                        var tagType = tag.TagType.ToString();
                        var comment = Helper.FirstText(tag.Comment);

                        return new ResponseHmiTagInfo
                        {
                            Name = tag.Name,
                            DataType = tag.DataType,
                            HmiDataType = full || tag.HmiDataType != tag.DataType ? tag.HmiDataType : null,
                            Address = full ? tag.Address : ResponseCompaction.OmitEmpty(tag.Address),
                            Connection = tag.Connection,
                            PlcName = tag.PlcName,
                            PlcTag = tag.PlcTag,
                            AccessMode = full ? accessMode : ResponseCompaction.OmitIf(accessMode, "SymbolicAccess"),
                            AcquisitionMode = full ? acquisitionMode : ResponseCompaction.OmitIf(acquisitionMode, "CyclicOnUse"),
                            Scope = full ? scope : ResponseCompaction.OmitIf(scope, "System"),
                            TagType = full ? tagType : ResponseCompaction.OmitIf(tagType, "Simple"),
                            Comment = full ? comment : ResponseCompaction.OmitEmpty(comment)
                        };
                    })
                    .ToList();

                return new ResponseHmiTags
                {
                    Message = $"HMI tags with regex '{regexName}' retrieved from tag table '{tagTablePath}' in '{softwarePath}'" +
                              ResponseCompaction.PageNote(responseList.Count, list.Count, offset),
                    Items = csv ? null : responseList,
                    Csv = csv
                        ? ResponseCompaction.ToCsv(
                            new[] { "name", "dataType", "hmiDataType", "address", "connection", "plcName", "plcTag", "accessMode", "acquisitionMode", "scope", "tagType", "comment" },
                            responseList.Select(t => new string?[]
                            {
                                t.Name, t.DataType, t.HmiDataType, t.Address, t.Connection, t.PlcName, t.PlcTag,
                                t.AccessMode, t.AcquisitionMode, t.Scope, t.TagType, t.Comment
                            }))
                        : null,
                    TotalCount = list.Count,
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving HMI tags from '{tagTablePath}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        #endregion

        #region hmi screens/alarms/text lists

        [McpServerTool(Name = "GetHmiScreens", Title = "Get HMI screens", ReadOnly = true, OpenWorld = false), Description("Use to list the screens of an HMI. Get a list of screens in a device's HMI software (Unified Comfort/Advanced Panels only)")]
        public static ResponseHmiScreens GetHmiScreens(
            [Description("softwarePath: HMI software, e.g. 'HMI_1/HMI_RT_1'")] string softwarePath,
            [Description("regexName: defines the name or regular expression to find the screen. Use empty string (default) to find all")] string regexName = "")
        {
            try
            {
                var list = Portal.GetHmiScreens(softwarePath, regexName);

                var responseList = list
                    .Where(screen => screen != null)
                    .Select(screen => new ResponseHmiScreenInfo
                    {
                        Name = screen.Name,
                        // An empty display name comes back as '<body><p/></body>': left out, like a missing one
                        DisplayName = string.IsNullOrEmpty(TiaMcpServer.Siemens.Portal.PlainText(Helper.FirstText(screen.DisplayName))) ? null : Helper.FirstText(screen.DisplayName),
                        DisplayText = TiaMcpServer.Siemens.Portal.PlainText(Helper.FirstText(screen.DisplayName)),
                        ScreenNumber = screen.ScreenNumber,
                        Width = screen.Width,
                        Height = screen.Height,
                        Group = TiaMcpServer.Siemens.Portal.HmiScreenGroupOf(screen)
                    })
                    .ToList();

                return new ResponseHmiScreens
                {
                    Message = $"HMI screens with regex '{regexName}' retrieved from '{softwarePath}'",
                    Items = responseList,
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving HMI screens with regex '{regexName}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        private static readonly TimeSpan AlarmBudget = TimeSpan.FromSeconds(40);

        /// <summary>
        /// Reads alarms from 'offset' on until about 40 s have passed. Every alarm property is a call into
        /// TIA Portal; an unfiltered list of a big HMI ran past the client's timeout and the server was cut off.
        /// </summary>
        private static (List<ResponseHmiAlarmInfo> Items, int? Next) AlarmPage<T>(List<T> alarms, int offset, Func<T, ResponseHmiAlarmInfo> read)
        {
            if (offset < 0)
            {
                throw new McpException("'offset' must not be negative.");
            }

            var clock = System.Diagnostics.Stopwatch.StartNew();
            var items = new List<ResponseHmiAlarmInfo>();

            for (var i = offset; i < alarms.Count; i++)
            {
                if (items.Count > 0 && clock.Elapsed > AlarmBudget)
                {
                    return (items, i);
                }

                items.Add(read(alarms[i]));
            }

            return (items, null);
        }

        [McpServerTool(Name = "GetHmiDiscreteAlarms", Title = "Get HMI discrete alarms", ReadOnly = true, OpenWorld = false), Description("Get a list of discrete (bit-triggered) alarms from a device's HMI software (Unified Comfort/Advanced Panels only). A long list stops after about 40 s with 'nextOffset'; call again with offset=nextOffset for the rest")]
        public static ResponseHmiAlarms GetHmiDiscreteAlarms(
            [Description("softwarePath: HMI software, e.g. 'HMI_1/HMI_RT_1'")] string softwarePath,
            [Description("regexName: regular expression on the alarm name; empty finds all")] string regexName = "",
            [Description("offset: continue a list that stopped on time: the 'nextOffset' of the previous call with the same regexName (default 0)")] int offset = 0)
        {
            try
            {
                var list = Portal.GetHmiDiscreteAlarms(softwarePath, regexName).Where(alarm => alarm != null).ToList();

                var (responseList, next) = AlarmPage(list, offset, alarm => new ResponseHmiAlarmInfo
                    {
                        Name = alarm.Name,
                        EventText = Helper.FirstText(alarm.EventText),
                        InfoText = Helper.FirstText(alarm.InfoText),
                        AlarmClass = alarm.AlarmClass,
                        Area = alarm.Area,
                        Priority = alarm.Priority,
                        TriggerAddress = alarm.TriggerBitAddress
                    });

                return new ResponseHmiAlarms
                {
                    Message = $"HMI discrete alarms with regex '{regexName}' retrieved from '{softwarePath}': {responseList.Count} of {list.Count}" +
                              (offset > 0 ? $" from offset {offset}" : string.Empty) +
                              (next.HasValue ? $". Stopped after about 40 s to stay inside the client timeout - call again with offset={next.Value} for the rest, or narrow 'regexName'" : string.Empty),
                    Items = responseList,
                    Total = list.Count,
                    NextOffset = next,
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving HMI discrete alarms with regex '{regexName}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "GetHmiAnalogAlarms", Title = "Get HMI analog alarms", ReadOnly = true, OpenWorld = false), Description("Get a list of analog (limit-triggered) alarms from a device's HMI software (Unified Comfort/Advanced Panels only). A long list stops after about 40 s with 'nextOffset'; call again with offset=nextOffset for the rest")]
        public static ResponseHmiAlarms GetHmiAnalogAlarms(
            [Description("softwarePath: HMI software, e.g. 'HMI_1/HMI_RT_1'")] string softwarePath,
            [Description("regexName: regular expression on the alarm name; empty finds all")] string regexName = "",
            [Description("offset: continue a list that stopped on time: the 'nextOffset' of the previous call with the same regexName (default 0)")] int offset = 0)
        {
            try
            {
                var list = Portal.GetHmiAnalogAlarms(softwarePath, regexName).Where(alarm => alarm != null).ToList();

                var (responseList, next) = AlarmPage(list, offset, alarm => new ResponseHmiAlarmInfo
                    {
                        Name = alarm.Name,
                        EventText = Helper.FirstText(alarm.EventText),
                        InfoText = Helper.FirstText(alarm.InfoText),
                        AlarmClass = alarm.AlarmClass,
                        Area = alarm.Area,
                        Priority = alarm.Priority,
                        TriggerAddress = alarm.TriggerAddress,
                        Condition = alarm.Condition.ToString()
                    });

                return new ResponseHmiAlarms
                {
                    Message = $"HMI analog alarms with regex '{regexName}' retrieved from '{softwarePath}': {responseList.Count} of {list.Count}" +
                              (offset > 0 ? $" from offset {offset}" : string.Empty) +
                              (next.HasValue ? $". Stopped after about 40 s to stay inside the client timeout - call again with offset={next.Value} for the rest, or narrow 'regexName'" : string.Empty),
                    Items = responseList,
                    Total = list.Count,
                    NextOffset = next,
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving HMI analog alarms with regex '{regexName}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        [McpServerTool(Name = "GetHmiAlarmClasses", Title = "Get HMI alarm classes", ReadOnly = true, OpenWorld = false), Description("Use to list the alarm classes defined in an HMI software. Get a list of alarm classes (Unified Comfort/Advanced Panels only), including priority, state machine, acknowledgment and state colors")]
        public static ResponseHmiAlarmClasses GetHmiAlarmClasses(
            [Description("softwarePath: HMI software, e.g. 'HMI_1/HMI_RT_1'")] string softwarePath,
            [Description("regexName: defines the name or regular expression to find the alarm class. Use empty string (default) to find all")] string regexName = "")
        {
            try
            {
                var list = Portal.GetHmiAlarmClasses(softwarePath, regexName);

                var responseList = list
                    .Where(alarmClass => alarmClass != null)
                    .Select(alarmClass => new ResponseHmiAlarmClassInfo
                    {
                        Name = alarmClass.Name,
                        Id = alarmClass.Id,
                        IsSystem = alarmClass.IsSystem,
                        Priority = alarmClass.Priority,
                        StateMachine = alarmClass.StateMachine.ToString(),
                        Log = alarmClass.Log,
                        CommonAlarmClass = alarmClass.CommonAlarmClass,
                        RaisedState = ToAlarmStateInfo(alarmClass.RaisedState),
                        AcknowledgedState = ToAlarmStateInfo(alarmClass.AcknowledgedState),
                        ClearedState = ToAlarmStateInfo(alarmClass.ClearedState),
                        AcknowledgedClearedState = ToAlarmStateInfo(alarmClass.AcknowledgedClearedState)
                    })
                    .ToList();

                return new ResponseHmiAlarmClasses
                {
                    Message = $"HMI alarm classes with regex '{regexName}' retrieved from '{softwarePath}'",
                    Items = responseList,
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving HMI alarm classes with regex '{regexName}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        private static ResponseHmiAlarmStateInfo? ToAlarmStateInfo(AlarmStatusVisuals? visuals)
        {
            if (visuals == null) return null;
            try
            {
                return new ResponseHmiAlarmStateInfo
                {
                    BackColor = FormatAlarmColor(visuals.BackColor),
                    TextColor = FormatAlarmColor(visuals.TextColor),
                    Flashing = visuals.Flashing
                };
            }
            catch
            {
                return null;
            }
        }

        private static string? FormatAlarmColor(System.Drawing.Color color)
        {
            if (color.IsEmpty) return null;
            return color.A == 255
                ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
                : $"#{color.A:X2}{color.R:X2}{color.G:X2}{color.B:X2}";
        }

        [McpServerTool(Name = "GetHmiTextLists", Title = "Get HMI text lists", ReadOnly = true, OpenWorld = false), Description("Use to list the text lists of a WinCC Unified HMI and, with includeEntries, their entries (value or range and text per language). Without includeEntries only the names are returned, as before")]
        public static ResponseHmiTextLists GetHmiTextLists(
            [Description("softwarePath: HMI software, e.g. 'HMI_1/HMI_RT_1'")] string softwarePath,
            [Description("regexName: defines the name or regular expression to find the text list. Use empty string (default) to find all")] string regexName = "",
            [Description("includeEntries: also read each list's entries and settings (default false: names only). Narrow with regexName; the entries come from a text list export, which takes a few seconds")] bool includeEntries = false,
            [Description("limit: with includeEntries, most entries returned per list (default 300; 0 = all). 'entryCount' always gives the full number")] int limit = ResponseCompaction.DefaultListLimit,
            [Description("exportPath: with includeEntries, optional absolute folder on the PC running this server to keep the exported text list files in, e.g. 'C:\\Temp\\TextLists'")] string exportPath = "")
        {
            try
            {
                if (includeEntries)
                {
                    ResponseCompaction.CheckPaging(0, limit);
                    if (!string.IsNullOrWhiteSpace(exportPath))
                    {
                        Operation.RequireAbsolutePath(exportPath, nameof(exportPath));
                    }

                    var content = Portal.GetHmiTextListEntries(softwarePath, regexName, limit, exportPath);
                    var cut = content.Lists.Where(l => l.EntryCount > (l.Entries?.Count ?? 0)).Select(l => l.Name).ToList();
                    var missing = content.Lists.Where(l => l.Entries == null).Select(l => l.Name).ToList();

                    return new ResponseHmiTextLists
                    {
                        Message = $"{content.Lists.Count} HMI text list(s) with entries from '{softwarePath}'" +
                                  (cut.Count > 0 ? $"; entries cut at {limit} for {string.Join(", ", cut.Take(10))} (limit 0 returns all)" : string.Empty) +
                                  (missing.Count > 0 ? $"; no entries found for {string.Join(", ", missing.Take(10))}{(missing.Count > 10 ? ", ..." : string.Empty)}" : string.Empty),
                        Items = content.Lists.Select(l => new ResponseHmiTextListInfo
                        {
                            Name = l.Name,
                            Attributes = l.Attributes?.Count > 0 ? l.Attributes : null,
                            EntryCount = l.EntryCount,
                            Entries = l.Entries,
                            Source = l.Source
                        }).ToList(),
                        ExportFiles = content.ExportFiles.Count > 0 ? content.ExportFiles : null,
                        ExportText = content.ExportText,
                        Notes = content.Notes.Count > 0 ? content.Notes : null,
                        Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                    };
                }

                var list = Portal.GetHmiTextLists(softwarePath, regexName);

                var responseList = list
                    .Where(textList => textList != null)
                    .Select(textList => new ResponseHmiTextListInfo { Name = textList.Name })
                    .ToList();

                return new ResponseHmiTextLists
                {
                    Message = $"HMI text lists with regex '{regexName}' retrieved from '{softwarePath}'",
                    Items = responseList,
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error retrieving HMI text lists with regex '{regexName}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        #endregion
    }
}
