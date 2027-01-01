using ModelContextProtocol;
using ModelContextProtocol.Server;
using System;
using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        // Offline drive parameters of Startdrive drives. See Portal.Drives.cs.

        [McpServerTool(Name = "GetDriveParameters", Title = "Get drive parameters", ReadOnly = true, Idempotent = true, OpenWorld = false),
         Description("Use to read SINAMICS drive parameters (p/r numbers) of the offline project, for one drive or side by side for several, e.g. 'p1082' max speed of every servo drive. Works for drives configured with Startdrive (S200, S210, S120, G120, ...), not GSD drives. Pick drives by device name, regex, or by axis (technology object) name; parameters by list or regex. Reads only")]
        public static ResponseDriveParameters GetDriveParameters(
            [Description("parameters: comma-separated parameter names, e.g. 'p1082,p2000,r945[0]'; or leave empty and use 'regexName'")] string parameters = "",
            [Description("devicePaths: comma-separated drive device names, e.g. 'SINAMICS S_1,SINAMICS S_2'")] string devicePaths = "",
            [Description("deviceRegex: optional regular expression on drive device names, e.g. '^SINAMICS S_'")] string deviceRegex = "",
            [Description("axes: comma-separated technology object names whose connected drive to read, e.g. 'SM118,SM134' (needs softwarePath)")] string axes = "",
            [Description("softwarePath: PLC software for 'axes', e.g. 'PLC_1'")] string softwarePath = "",
            [Description("regexName: regular expression on parameter name or description, used when 'parameters' is empty, e.g. '^p10[0-9][0-9]' or 'torque limit'; scans the first drive")] string regexName = "",
            [Description("onlyDifferences: with several drives, true lists only parameters that differ (default false)")] bool onlyDifferences = false,
            [Description("maxRows: maximum number of rows listed (default 300)")] int maxRows = 300)
        {
            try
            {
                var result = Portal.GetDriveParameters(softwarePath, SplitList(devicePaths), deviceRegex, SplitList(axes), SplitList(parameters), regexName,
                    onlyDifferences, 5000, TimeSpan.FromSeconds(40));
                var limit = Math.Max(0, maxRows);
                var complete = result.StoppedReason == null;

                var message = $"{result.Compared} parameter(s) of {result.Drives.Count} drive(s) read" +
                              (result.Drives.Count > 1 ? $": {result.Compared - result.Same} differ, {result.Same} the same" : string.Empty) +
                              (result.Rows.Count > limit ? $" (first {limit} rows listed)" : string.Empty) +
                              (complete ? "." : $" - INCOMPLETE: {result.StoppedReason}.");

                return new ResponseDriveParameters
                {
                    Drives = result.Drives.ToList(),
                    Compared = result.Compared,
                    Same = result.Same,
                    Rows = result.Rows.Take(limit).Select(r => new ResponseDriveParameterRow
                    {
                        Name = r.Name,
                        Text = r.Text,
                        Unit = r.Unit,
                        Min = r.Min,
                        Max = r.Max,
                        Values = r.Values.ToList(),
                        Texts = r.Texts?.ToList()
                    }).ToList(),
                    Notes = result.Notes.Count > 0 ? result.Notes.ToList() : null,
                    StoppedReason = result.StoppedReason,
                    Message = message,
                    Meta = new JsonObject
                    {
                        ["timestamp"] = DateTime.Now,
                        ["success"] = true,
                        ["complete"] = complete
                    }
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error reading drive parameters: {ex.Message}", ex);
            }
        }

        [WriteTool]
        [McpServerTool(Name = "SetDriveParameters", Title = "Set drive parameters (offline)", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to change SINAMICS drive parameters (p numbers) in the OFFLINE project, on one drive or the same values on many, e.g. p1082 max speed of every servo drive. Startdrive drives only (S200, S210, S120, G120, ...). Every value is checked on every drive first (type, min/max, enum); one problem = nothing changed. Old values go to a .tsv file in the backup folder. Nothing is written to a drive online and nothing is downloaded")]
        public static ResponseDriveParametersSet SetDriveParameters(
            [Description("parameters: JSON object of parameter name to new value, e.g. {\"p1082\": 1500, \"p1121[0]\": 0.5}; enum parameters also take the label text shown by 'GetDriveParameters'")] string parameters,
            [Description("devicePaths: comma-separated drive device names, e.g. 'SINAMICS S_1,SINAMICS S_2'")] string devicePaths = "",
            [Description("deviceRegex: optional regular expression on drive device names, e.g. '^SINAMICS S_'")] string deviceRegex = "",
            [Description("axes: comma-separated technology object names whose connected drive to change, e.g. 'SM118' (needs softwarePath)")] string axes = "",
            [Description("softwarePath: PLC software for 'axes', e.g. 'PLC_1'")] string softwarePath = "")
        {
            return Guarded(nameof(SetDriveParameters), () =>
            {
                var result = Portal.SetDriveParameters(softwarePath, SplitList(devicePaths), deviceRegex, SplitList(axes), ParseParameterJson(parameters), TimeSpan.FromSeconds(40));
                var changed = result.Changes.Where(c => c.Changed).ToList();
                var message = changed.Count == 0
                    ? $"No change: the {result.Changes.Count} value(s) on {result.Drives.Count} drive(s) were already as given."
                    : $"{changed.Count} value(s) written on {changed.Select(c => c.Drive).Distinct().Count()} drive(s) in the offline project" +
                      (result.Changes.Count > changed.Count ? $" ({result.Changes.Count - changed.Count} already as given)" : string.Empty) +
                      $". Download the drive for it to use them. {SaveHint}{BackupNote(result.Backup)}" +
                      (result.Notes.Count > 0 ? " Notes: " + string.Join(" ", result.Notes) : string.Empty);

                return new ResponseDriveParametersSet
                {
                    Drives = result.Drives.ToList(),
                    Changes = changed.Take(300).Select(c => new ResponseDriveParameterChange
                    {
                        Drive = c.Drive,
                        Name = c.Name,
                        OldValue = c.OldValue,
                        NewValue = c.NewValue,
                        NewText = c.NewText
                    }).ToList(),
                    Unchanged = result.Changes.Count - changed.Count,
                    Notes = result.Notes.Count > 0 ? result.Notes.ToList() : null,
                    Backup = result.Backup.Path,
                    BackupWarning = result.Backup.Warning,
                    Message = message,
                    Meta = changed.Count > 0 ? OkMeta() : new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            });
        }
    }
}
