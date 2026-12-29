using ModelContextProtocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        // Comparing technology objects, several parameters at once, leading axes of a synchronous
        // axis, create and delete. See Portal.TechnologyObjectsEdit.cs.

        [McpServerTool(Name = "CompareTechnologyObjects", Title = "Compare technology objects", ReadOnly = true, Idempotent = true, OpenWorld = false),
         Description("Use to see how the configuration of several axes or other technology objects differs, e.g. homing and limit settings of all servo axes, in one table instead of one read per object. Rows are parameters, 'values' one per object in 'objects' order; by default only rows that differ")]
        public static ResponseTechnologyObjectCompare CompareTechnologyObjects(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("objectPaths: comma-separated names or group paths of the technology objects, e.g. 'SM118,SM134'; the first one gives the parameter names")] string objectPaths = "",
            [Description("objectRegex: optional regular expression on the object name or path, e.g. '^SM1[0-3]' or '^Servo/'")] string objectRegex = "",
            [Description("regexName: optional regular expression on the parameter name, e.g. 'Homing|PositionLimits'; narrow it for many objects (each value is a TIA call)")] string regexName = "",
            [Description("onlyDifferences: true (default) lists only parameters whose value is not the same in every object")] bool onlyDifferences = true,
            [Description("maxRows: maximum number of rows listed (default 300); 'compared' and 'same' always count all")] int maxRows = 300)
        {
            try
            {
                var result = Portal.CompareTechnologyObjects(softwarePath, SplitList(objectPaths), objectRegex, regexName, onlyDifferences, TimeSpan.FromSeconds(40));
                var limit = Math.Max(0, maxRows);
                var complete = result.StoppedReason == null;
                var differing = result.Compared - result.Same;

                var message = $"{result.Compared} parameter(s) of {result.Objects.Count} object(s) compared: {differing} differ, {result.Same} the same" +
                              (result.Rows.Count > limit ? $" (first {limit} rows listed)" : string.Empty) +
                              (complete ? "." : $" - INCOMPLETE: {result.StoppedReason}.");

                return new ResponseTechnologyObjectCompare
                {
                    Objects = result.Objects.Select(ToResponse).ToList(),
                    Compared = result.Compared,
                    Same = result.Same,
                    Rows = result.Rows.Take(limit).Select(r => new ResponseTechnologyObjectCompareRow { Name = r.Name, Values = r.Values.ToList(), Texts = r.Texts?.ToList() }).ToList(),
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
                throw new McpException($"Unexpected error comparing technology objects of '{softwarePath}': {ex.Message}", ex);
            }
        }

        [WriteTool]
        [McpServerTool(Name = "SetTechnologyObjectParameters", Title = "Set technology object parameters", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to change several parameters, on one or many technology objects, in one call, e.g. the same homing direction on all vision axes. Everything is checked before the first write; one bad name or value changes nothing. Each object is backed up first. Takes effect in the PLC only after compile and download")]
        public static ResponseTechnologyObjectParametersSet SetTechnologyObjectParameters(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("parameters: JSON object of parameter name to new value, e.g. {\"Homing.ApproachDirection\": \"Negative direction\", \"PositionLimits_SW.Active\": true}; values as in 'SetTechnologyObjectParameter' (number, true/false, meaning from 'valueText', or a PLC tag name for an address parameter)")] string parameters,
            [Description("objectPaths: comma-separated names or group paths of the technology objects, e.g. 'SM110,SM111'")] string objectPaths = "",
            [Description("objectRegex: optional regular expression on the object name or path, e.g. '^SM11[0-7]$'")] string objectRegex = "")
        {
            return Guarded(nameof(SetTechnologyObjectParameters), () =>
            {
                var result = Portal.SetTechnologyObjectParameters(softwarePath, SplitList(objectPaths), objectRegex, ParseParameterJson(parameters));
                var objects = result.Changes.Select(c => c.ObjectPath).Distinct().Count();
                var actor = result.Changes.Select(c => ActorHint(c.ParameterName)).FirstOrDefault(h => h.Length > 0) ?? string.Empty;

                return new ResponseTechnologyObjectParametersSet
                {
                    Changes = result.Changes.Select(c => new ResponseTechnologyObjectParameterChange
                    {
                        ObjectPath = c.ObjectPath,
                        ParameterName = c.ParameterName,
                        OldValue = c.OldValue,
                        NewValue = c.NewValue,
                        NewValueText = c.NewValueText
                    }).ToList(),
                    Backups = result.Backups.Count > 0 ? result.Backups.ToList() : null,
                    BackupWarnings = result.BackupWarnings.Count > 0 ? result.BackupWarnings.ToList() : null,
                    Message = $"{result.Changes.Count} parameter value(s) written on {objects} technology object(s). Compile and download for the PLC to use them. " +
                              actor + SaveHint +
                              (result.Backups.Count > 0 ? $" {result.Backups.Count} object(s) exported to the backup folder first ('backups')." : string.Empty) +
                              (result.BackupWarnings.Count > 0 ? $" {result.BackupWarnings.Count} object(s) not backed up ('backupWarnings'), e.g. not compiled yet." : string.Empty),
                    Meta = OkMeta()
                };
            });
        }

        [WriteTool]
        [McpServerTool(Name = "SetTechnologyObjectLeadingAxis", Title = "Set leading axis of a synchronous axis", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to connect or disconnect a leading value (positioning axis, synchronous axis, external encoder or leading axis proxy) to a TO_SynchronousAxis, i.e. the 'Leading value interconnection' of the synchronous axis. The axis is backed up first; 'GetTechnologyObjectParameters' with includeConnections shows the current leading axes")]
        public static ResponseTechnologyObjectLeadingAxis SetTechnologyObjectLeadingAxis(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("objectPath: name or group path of the synchronous axis (following axis), e.g. 'SyncAxis_1'")] string objectPath,
            [Description("leadingAxis: name or group path of the leading technology object, e.g. 'SM118'")] string leadingAxis,
            [Description("coupling: 'SetPoint' (default), 'ActualValue' (S7-1500T only) or 'Delayed'")] string coupling = "SetPoint",
            [Description("remove: true disconnects the leading axis instead of connecting it (default false)")] bool remove = false)
        {
            return Guarded(nameof(SetTechnologyObjectLeadingAxis), () =>
            {
                var result = Portal.SetTechnologyObjectLeadingAxis(softwarePath, objectPath, leadingAxis, coupling, remove);
                var verb = remove ? "disconnected from" : "connected to";
                var message = result.Changed
                    ? $"'{result.LeadingAxis}' {verb} '{result.ObjectPath}' as {result.Coupling} coupling. Leading values now: {Describe(result)}. Compile and download for the PLC to use it. {SaveHint}{BackupNote(result.Backup)}"
                    : $"No change: '{result.LeadingAxis}' was already {(remove ? "not connected to" : "connected to")} '{result.ObjectPath}' as {result.Coupling} coupling. Leading values: {Describe(result)}.";

                return new ResponseTechnologyObjectLeadingAxis
                {
                    ObjectPath = result.ObjectPath,
                    LeadingAxis = result.LeadingAxis,
                    Coupling = result.Coupling,
                    Changed = result.Changed,
                    SetPointCoupling = result.SetPointCoupling,
                    ActualValueCoupling = result.ActualValueCoupling,
                    DelayedCoupling = result.DelayedCoupling,
                    Backup = result.Backup.Path,
                    BackupWarning = result.Backup.Warning,
                    Message = message,
                    Meta = result.Changed ? OkMeta() : new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            });

            static string Describe(Portal.LeadingAxisChange r) =>
                $"setpoint [{string.Join(", ", r.SetPointCoupling)}]" +
                (r.ActualValueCoupling != null ? $", actual value [{string.Join(", ", r.ActualValueCoupling)}]" : string.Empty) +
                (r.DelayedCoupling != null ? $", delayed [{string.Join(", ", r.DelayedCoupling)}]" : string.Empty);
        }

        [WriteTool]
        [McpServerTool(Name = "ConnectTechnologyObjectDrive", Title = "Connect axis to drive", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to connect the drive, sensor (encoder) or torque interface of an axis or external encoder to the PROFIdrive telegram of a Startdrive drive (e.g. SINAMICS S200/G120 configured in TIA), or to disconnect it. The object is backed up first; the reply shows the connection before and after, and other axes already on that drive")]
        public static ResponseTechnologyObjectDriveConnection ConnectTechnologyObjectDrive(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("objectPath: name or group path of the axis or external encoder, e.g. 'SM118' or 'Servo/SM118'")] string objectPath,
            [Description("device: drive device name as listed by 'GetDevices', e.g. 'SINAMICS S_18'; not needed with disconnect")] string device = "",
            [Description("interfaceName: 'Drive' (default), 'Sensor[1]' (encoder of the axis, usually in the same telegram), 'Torque' or 'Encoder' for an external encoder")] string interfaceName = "Drive",
            [Description("telegram: 'Main' (default), 'Supplementary', 'Additional', 'Torque' (default for interfaceName Torque), 'Safety' or 'Edge'")] string telegram = "",
            [Description("disconnect: true removes the connection of that interface instead (default false)")] bool disconnect = false,
            [Description("allowAllModules: true connects also when TIA does not see the telegram as a standard one ('Show all modules' in TIA), default false")] bool allowAllModules = false)
        {
            return Guarded(nameof(ConnectTechnologyObjectDrive), () =>
            {
                var result = Portal.ConnectTechnologyObjectDrive(softwarePath, objectPath, interfaceName, device, telegram, disconnect, allowAllModules);
                string Where(Portal.TechnologyObjectInterfaceInfo? i) =>
                    i == null ? "?" : i.IsConnected == true ? (i.Module ?? i.InputModule ?? i.InputAddress ?? "connected") : "not connected";

                string message;
                if (!result.Changed)
                {
                    message = $"No change: {result.Interface} of '{result.ObjectPath}' is already {Where(result.Before)}.";
                }
                else
                {
                    message = (disconnect
                        ? $"{result.Interface} of '{result.ObjectPath}' disconnected (was {Where(result.Before)})."
                        : $"{result.Interface} of '{result.ObjectPath}' connected to {Where(result.After)} (was {Where(result.Before)}).") +
                        (result.OtherAxesOnDrive.Count > 0 ? $" Note: also connected to this drive: {string.Join(", ", result.OtherAxesOnDrive)}." : string.Empty) +
                        $" Compile and download for the PLC to use it. {SaveHint}{BackupNote(result.Backup)}";
                }

                return new ResponseTechnologyObjectDriveConnection
                {
                    ObjectPath = result.ObjectPath,
                    Interface = result.Interface,
                    Device = result.Device,
                    Telegram = result.Telegram,
                    Changed = result.Changed,
                    Before = result.Before == null ? null : ToResponse(result.Before),
                    After = result.After == null ? null : ToResponse(result.After),
                    OtherAxesOnDrive = result.OtherAxesOnDrive.Count > 0 ? result.OtherAxesOnDrive.ToList() : null,
                    Notes = result.Notes.Count > 0 ? result.Notes.ToList() : null,
                    Backup = result.Backup.Path,
                    BackupWarning = result.Backup.Warning,
                    Message = message,
                    Meta = result.Changed ? OkMeta() : new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            });
        }

        [WriteTool]
        [McpServerTool(Name = "CreateTechnologyObject", Title = "Create technology object", Destructive = false, Idempotent = false, OpenWorld = false),
         Description("Use to add a technology object to a PLC, e.g. a TO_SynchronousAxis or TO_PositioningAxis, with default settings; configure it afterwards with 'SetTechnologyObjectParameter(s)' and the drive in TIA Portal")]
        public static ResponseTechnologyObjectCreated CreateTechnologyObject(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("name: name of the new technology object, e.g. 'SyncAxis_1'; must not be used by a block or other technology object")] string name,
            [Description("type: system library type, e.g. 'TO_SynchronousAxis', 'TO_PositioningAxis', 'TO_SpeedAxis', 'TO_ExternalEncoder', 'TO_LeadingAxisProxy', 'TO_Cam', 'TO_OutputCam', 'TO_MeasuringInput'")] string type,
            [Description("version: technology version, e.g. '9.0'; empty takes the version of an existing technology object of the same type, else of any TO_ object in the PLC")] string version = "",
            [Description("groupPath: group under 'Technology objects', e.g. 'Servo' or 'Axes/Sync'; missing groups are created; empty = top level")] string groupPath = "")
        {
            return Guarded(nameof(CreateTechnologyObject), () =>
            {
                var result = Portal.CreateTechnologyObject(softwarePath, name, type, version, groupPath);
                return new ResponseTechnologyObjectCreated
                {
                    Object = ToResponse(result.Object),
                    CreatedGroups = result.CreatedGroups.Count > 0 ? result.CreatedGroups.ToList() : null,
                    Message = $"{result.Object.Type} V{result.Object.Version} '{result.Object.Path}' created" +
                              (result.CreatedGroups.Count > 0 ? $" (new group(s): {string.Join(", ", result.CreatedGroups)})" : string.Empty) +
                              $". It still needs a drive/encoder connection and its configuration. {SaveHint}",
                    Meta = OkMeta()
                };
            });
        }

        [WriteTool]
        [McpServerTool(Name = "DeleteTechnologyObject", Title = "Delete technology object", Destructive = true, Idempotent = false, OpenWorld = false),
         Description("Use to remove a technology object (axis, encoder, cam, ...) from a PLC. It is exported to the backup folder first; synchronous axes that used it as leading value are disconnected from it first (TIA would leave a broken link) and listed. Program blocks that call it are not changed and will not compile until fixed")]
        public static ResponseTechnologyObjectDeleted DeleteTechnologyObject(
            [Description("softwarePath: PLC software, e.g. 'PLC_1'")] string softwarePath,
            [Description("objectPath: name or group path of the technology object, as listed by 'GetTechnologyObjects'")] string objectPath)
        {
            return Guarded(nameof(DeleteTechnologyObject), () =>
            {
                var result = Portal.DeleteTechnologyObject(softwarePath, objectPath);
                return new ResponseTechnologyObjectDeleted
                {
                    Object = ToResponse(result.Object),
                    WasLeadingFor = result.WasLeadingFor.Count > 0 ? result.WasLeadingFor.ToList() : null,
                    Backup = result.Backup.Path,
                    BackupWarning = result.Backup.Warning,
                    Message = $"Technology object '{result.Object.Path}' ({result.Object.Type}) deleted" +
                              (result.WasLeadingFor.Count > 0 ? $"; it was first disconnected as leading value from {string.Join(", ", result.WasLeadingFor)}" : string.Empty) +
                              $". {SaveHint}{BackupNote(result.Backup)}",
                    Meta = OkMeta()
                };
            });
        }

        private static ResponseTechnologyObject ToResponse(Portal.TechnologyObjectInfo info) => new ResponseTechnologyObject
        {
            Path = info.Path,
            Name = info.Name,
            Type = info.Type,
            Version = info.Version
        };

        private static ResponseTechnologyObjectConnections? ToResponse(Portal.TechnologyObjectConnections? connections)
        {
            if (connections == null)
            {
                return null;
            }

            return new ResponseTechnologyObjectConnections
            {
                Interfaces = connections.Interfaces.Select(ToResponse).ToList(),
                SetPointCoupling = connections.SetPointCoupling,
                ActualValueCoupling = connections.ActualValueCoupling,
                DelayedCoupling = connections.DelayedCoupling,
                Notes = connections.Notes.Count > 0 ? connections.Notes.ToList() : null
            };
        }

        private static ResponseTechnologyObjectInterface ToResponse(Portal.TechnologyObjectInterfaceInfo i) => new ResponseTechnologyObjectInterface
        {
            Role = i.Role,
            IsConnected = i.IsConnected,
            Module = i.Module,
            InputModule = i.InputModule,
            OutputModule = i.OutputModule,
            InputAddress = i.InputAddress,
            OutputAddress = i.OutputAddress,
            Channel = i.Channel,
            Tag = i.Tag,
            DbMember = i.DbMember,
            SensorIndexInActorTelegram = i.SensorIndexInActorTelegram,
            ConnectOption = i.ConnectOption,
            Error = i.Error
        };

        private static List<string> SplitList(string text) =>
            (text ?? string.Empty).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

        /// <summary>{"name": value, ...} with string, number or true/false values, kept in order.</summary>
        private static List<KeyValuePair<string, string>> ParseParameterJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                throw new McpException("'parameters' is empty; give a JSON object, e.g. {\"Homing.ApproachDirection\": \"Negative direction\"}.");
            }

            try
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new McpException("'parameters' must be a JSON object of parameter name to value.");
                }

                var list = new List<KeyValuePair<string, string>>();
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    var value = property.Value.ValueKind switch
                    {
                        JsonValueKind.String => property.Value.GetString() ?? string.Empty,
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        JsonValueKind.Number => property.Value.GetRawText(),
                        _ => throw new McpException($"Value of '{property.Name}' must be a string, number or true/false.")
                    };
                    list.Add(new KeyValuePair<string, string>(property.Name, value));
                }

                return list;
            }
            catch (JsonException ex)
            {
                throw new McpException($"'parameters' is not valid JSON: {ex.Message}", ex);
            }
        }
    }
}
