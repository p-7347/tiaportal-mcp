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
        // Hardware configuration attributes: compare, set, copy; plug, delete, change type.
        // Rules and live evidence: Portal.DeviceItemWrite.cs / Portal.DeviceItemPlug.cs.

        [McpServerTool(Name = "CompareDeviceItems", Title = "Compare device items", ReadOnly = true, OpenWorld = false),
         Description("Use to see how the hardware settings of several modules of the same type differ, e.g. all F-DI or DI modules, in one table: module, submodule (fail-safe parameters), channel and address attributes. Rows 'scope.attribute' (item, sub, ch<n>, addr<i>), one value per module; '(ro)' = not changeable right now. By default only rows that differ. Read-only")]
        public static ResponseDeviceCompare CompareDeviceItems(
            [Description("deviceItemPaths: comma-separated device item paths as in GetDeviceItemInfo / GetIoMap, e.g. 'RDB1-1/F-DI 8x24VDC HF_2,RDB1-2/F-DI 8x24VDC HF_2'")] string deviceItemPaths,
            [Description("include: which parts to compare, comma-separated from item, sub, channels, addresses (default 'item,sub,channels')")] string include = "",
            [Description("regexName: optional regular expression on the attribute name, e.g. 'InputDelay|Failsafe_'")] string regexName = "",
            [Description("onlyDifferences: true (default) lists only rows that are not the same on every module")] bool onlyDifferences = true,
            [Description("maxRows: maximum number of rows listed (default 300)")] int maxRows = 300)
        {
            try
            {
                var result = Portal.CompareDeviceItems(SplitList(deviceItemPaths), include, regexName, onlyDifferences);
                var limit = maxRows <= 0 ? int.MaxValue : maxRows;
                return new ResponseDeviceCompare
                {
                    Items = result.Items,
                    Compared = result.Compared,
                    Same = result.Same,
                    Rows = result.Rows.Take(limit).Select(r => new ResponseDeviceCompareRow { Key = r.Key, Values = r.Values.ToList() }).ToList(),
                    Warnings = result.Warnings.Count > 0 ? result.Warnings : null,
                    Message = $"{result.Compared} attribute(s) compared on {result.Items.Count} module(s): {result.Compared - result.Same} differ, {result.Same} same" +
                              (result.Rows.Count > limit ? $" (first {limit} rows listed)." : "."),
                    Meta = new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error comparing device items: {ex.Message}", ex);
            }
        }

        [WriteTool]
        [McpServerTool(Name = "SetDeviceItemAttributes", Title = "Set device item attributes", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to change hardware settings in the offline project: module, submodule, channel, address, IP node or IO connector attributes, on one or several modules. confirm=false (default) only shows old -> new and the problems; confirm=true writes. Everything is checked first (one problem = nothing changed), old values go to a JSON backup, values are read back. A read-only attribute names the switch to set first (can be in the same call), e.g. PnDeviceNameAutoGeneration=false before PnDeviceName, ParameterSettings=0 before a channel's InputDelay. Fail-safe attributes need the safety login in TIA; F-I/O channel parameters are refused (they crash TIA). Nothing is downloaded")]
        public static ResponseDeviceWrite SetDeviceItemAttributes(
            [Description("deviceItemPaths: comma-separated device item paths, e.g. 'ET 200SP station_1/DI 16x24VDC ST_1'; for target node/ioconnector a device or interface path as in GetNetworkInterfaceInfo")] string deviceItemPaths,
            [Description("attributes: JSON object of attribute name to new value, e.g. {\"ParameterSettings\": 0, \"InputDelay\": 5}; names as shown by CompareDeviceItems / GetDeviceItemInfo")] string attributes,
            [Description("target: item (default), sub, sub:<name>, channel:<n> / channel:0-3 / channel:*, address:<i> / address:*, node, ioconnector")] string target = "item",
            [Description("confirm: false (default) previews only; true writes")] bool confirm = false,
            [Description("softwarePath: PLC software, e.g. 'PLC_1'; with a StartAddress change it lists the PLC tags left on the old address")] string softwarePath = "")
        {
            var values = ParseParameterJson(attributes).Select(p => new KeyValuePair<string, object?>(p.Key, p.Value)).ToList();
            var paths = SplitList(deviceItemPaths);

            if (!confirm)
            {
                WritePolicy.EnsureEnabled(nameof(SetDeviceItemAttributes));
                return DeviceWriteResponse(RunPortal(() => Portal.SetDeviceItemAttributes(paths, target, values, false, softwarePath)), false);
            }

            return Guarded(nameof(SetDeviceItemAttributes), () =>
            {
                var result = Portal.SetDeviceItemAttributes(paths, target, values, true, softwarePath);
                ThrowOnProblems(result);
                return DeviceWriteResponse(result, true);
            });
        }

        [WriteTool]
        [McpServerTool(Name = "CopyDeviceItemSettings", Title = "Copy device item settings", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to give modules the same settings as one source module of the same type and version, e.g. every DI module like the first one. Copies only changeable attributes that differ; per-module values are never copied (name, comment, addresses, F-destination address, F-I/O DB, PN name/number, IP). confirm=false (default) previews; confirm=true writes with a JSON backup and read-back. Fail-safe attributes need the safety login in TIA; F-I/O channel parameters are skipped (they crash TIA). Nothing is downloaded")]
        public static ResponseDeviceWrite CopyDeviceItemSettings(
            [Description("sourcePath: device item path of the module to copy from")] string sourcePath,
            [Description("targetPaths: comma-separated device item paths of the modules to change")] string targetPaths,
            [Description("include: parts to copy, comma-separated from item, sub, channels, addresses (addresses = process image only); default 'item,sub,channels'")] string include = "",
            [Description("regexName: optional regular expression on the attribute name to copy only some, e.g. 'InputDelay'")] string regexName = "",
            [Description("confirm: false (default) previews only; true writes")] bool confirm = false)
        {
            var targets = SplitList(targetPaths);

            if (!confirm)
            {
                WritePolicy.EnsureEnabled(nameof(CopyDeviceItemSettings));
                return DeviceWriteResponse(RunPortal(() => Portal.CopyDeviceItemSettings(sourcePath, targets, include, regexName, false)), false);
            }

            return Guarded(nameof(CopyDeviceItemSettings), () =>
            {
                var result = Portal.CopyDeviceItemSettings(sourcePath, targets, include, regexName, true);
                ThrowOnProblems(result);
                return DeviceWriteResponse(result, true);
            });
        }

        [WriteTool]
        [McpServerTool(Name = "PlugDeviceItem", Title = "Plug device item", Destructive = true, Idempotent = false, OpenWorld = false),
         Description("Use to plug a new module into a rack or station, e.g. a DI module into a free ET 200SP slot. TIA checks the slot and type first (CanPlugNew); addresses are assigned by TIA and listed. confirm=false (default) only checks. TIA also accepts layouts its compile later rejects (e.g. behind the server module), so compile afterwards")]
        public static ResponsePlugDeviceItem PlugDeviceItem(
            [Description("containerPath: the rack, e.g. 'ET 200SP station_1/Rack_0'")] string containerPath,
            [Description("typeIdentifier: from FindHardwareCatalogEntries, e.g. 'OrderNumber:6ES7 131-6BH01-0BA0/V0.0'")] string typeIdentifier,
            [Description("name: name of the new module")] string name,
            [Description("positionNumber: slot number")] int positionNumber,
            [Description("confirm: false (default) only checks; true plugs")] bool confirm = false)
        {
            Portal.PlugResult Run() => Portal.PlugDeviceItem(containerPath, typeIdentifier, name, positionNumber, confirm);
            var result = confirm ? Guarded(nameof(PlugDeviceItem), Run) : RunChecked(nameof(PlugDeviceItem), Run);
            return new ResponsePlugDeviceItem
            {
                Executed = result.Executed,
                Name = result.Name,
                TypeIdentifier = result.TypeIdentifier,
                Position = result.Position,
                Addresses = result.Addresses.Count > 0 ? result.Addresses : null,
                Message = result.Executed
                    ? $"'{result.Name}' plugged at position {result.Position}. Compile the hardware to check the layout. {SaveHint}"
                    : $"'{typeIdentifier}' can be plugged at position {positionNumber} (TIA check). Call again with confirm=true to plug.",
                Meta = result.Executed ? OkMeta() : new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
            };
        }

        [WriteTool]
        [McpServerTool(Name = "DeleteDeviceItem", Title = "Delete device item", Destructive = true, Idempotent = false, OpenWorld = false),
         Description("Use to remove a module from a rack or station. confirm=false (default) shows the module, its addresses and (with softwarePath) the PLC tags on them, which stay behind as tags without module; confirm=true deletes after writing a JSON snapshot of its settings. Built-in items cannot be deleted")]
        public static ResponseDeleteDeviceItem DeleteDeviceItem(
            [Description("deviceItemPath: path of the module, e.g. 'ET 200SP station_1/DI 16x24VDC ST_1'")] string deviceItemPath,
            [Description("confirm: false (default) previews only; true deletes")] bool confirm = false,
            [Description("softwarePath: PLC software, e.g. 'PLC_1', to list the tags on the module's addresses")] string softwarePath = "")
        {
            Portal.DeleteItemResult Run() => Portal.DeleteDeviceItem(deviceItemPath, confirm, softwarePath);
            var result = confirm ? Guarded(nameof(DeleteDeviceItem), Run) : RunChecked(nameof(DeleteDeviceItem), Run);
            return new ResponseDeleteDeviceItem
            {
                Executed = result.Executed,
                Name = result.Name,
                TypeIdentifier = result.TypeIdentifier,
                Position = result.Position,
                Addresses = result.Addresses.Count > 0 ? result.Addresses : null,
                Tags = result.Tags.Count > 0 ? result.Tags : null,
                Backup = result.Backup,
                Message = (result.Executed
                              ? $"'{result.Name}' deleted. Settings snapshot: {result.Backup ?? "(not written)"}. {SaveHint}"
                              : $"Would delete '{result.Name}' ({result.TypeIdentifier}) at position {result.Position}. Call again with confirm=true.") +
                          (result.Tags.Count > 0 ? $" {result.Tags.Count} PLC tag(s) on its addresses stay behind without module." : string.Empty) +
                          (result.Note != null ? " " + result.Note : string.Empty),
                Meta = result.Executed ? OkMeta() : new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
            };
        }

        [WriteTool]
        [McpServerTool(Name = "ChangeDeviceItemType", Title = "Change device item type", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to replace a module by another article number or firmware version of the same family, like 'Change device' in TIA, e.g. 'OrderNumber:6ES7 131-6BH00-0BA0/V1.1'. confirm=false (default) shows the current type and addresses; confirm=true saves the module's parameters (incl. submodules and channels) as a JSON 'backup', changes and lists the addresses after. TIA refuses unknown types and other families")]
        public static ResponseChangeDeviceItemType ChangeDeviceItemType(
            [Description("deviceItemPath: path of the module")] string deviceItemPath,
            [Description("typeIdentifier: new type from FindHardwareCatalogEntries")] string typeIdentifier,
            [Description("confirm: false (default) previews only; true changes")] bool confirm = false)
        {
            (bool Executed, string OldType, string NewType, List<string> Addresses, string? Backup) Run() => Portal.ChangeDeviceItemType(deviceItemPath, typeIdentifier, confirm);
            var result = confirm ? Guarded(nameof(ChangeDeviceItemType), Run) : RunChecked(nameof(ChangeDeviceItemType), Run);
            return new ResponseChangeDeviceItemType
            {
                Executed = result.Executed,
                OldType = result.OldType,
                NewType = result.NewType,
                Addresses = result.Addresses.Count > 0 ? result.Addresses : null,
                Backup = result.Backup,
                Message = result.Executed
                    ? $"'{deviceItemPath}' changed from {result.OldType} to {result.NewType}. Compile the hardware. {SaveHint}" +
                      (result.Backup != null ? $" Old parameters saved to '{result.Backup}'." : string.Empty)
                    : $"Would change '{deviceItemPath}' from {result.OldType} to {typeIdentifier}. Call again with confirm=true.",
                Meta = result.Executed ? OkMeta() : new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
            };
        }

        private static T RunChecked<T>(string toolName, Func<T> body)
        {
            WritePolicy.EnsureEnabled(toolName);
            return RunPortal(body);
        }

        private static T RunPortal<T>(Func<T> body)
        {
            try
            {
                return body();
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException(ex.Message, ex);
            }
        }

        private static void ThrowOnProblems(Portal.DeviceWriteResult result)
        {
            if (result.Problems.Count > 0)
            {
                throw new PortalException(PortalErrorCode.InvalidParams,
                    $"Nothing changed; {result.Problems.Count} problem(s): " + string.Join(" | ", result.Problems.Take(30)) +
                    (result.Problems.Count > 30 ? " | ..." : string.Empty));
            }
        }

        private static ResponseDeviceWrite DeviceWriteResponse(Portal.DeviceWriteResult result, bool confirmed)
        {
            var changes = result.Changes.Take(300).Select(c => new ResponseDeviceAttrChange
            {
                Path = c.Path,
                Target = c.Target,
                Name = c.Name,
                OldValue = c.OldValue,
                NewValue = c.NewValue,
                ReadBack = c.ReadBack,
                Note = c.Note
            }).ToList();

            string message;
            if (result.Executed)
            {
                message = $"{result.Changes.Count} attribute(s) written in the offline project" +
                          (result.Unchanged > 0 ? $" ({result.Unchanged} already as given)" : string.Empty) +
                          $". Backup: {result.Backup ?? "(not written)"}. Compile and download for the PLC to use them. " +
                          (result.FailsafeChanged ? "Fail-safe parameters changed: compile the safety program; the F-signature changes and the safety acceptance must be repeated. " : string.Empty) +
                          SaveHint;
            }
            else if (result.Problems.Count > 0)
            {
                message = $"PREVIEW: {result.Problems.Count} problem(s) - nothing would be written until they are fixed. {result.Changes.Count} change(s) planned, {result.Unchanged} already as given.";
            }
            else if (result.Changes.Count == 0)
            {
                message = $"No change: {result.Unchanged} value(s) already as given.";
            }
            else
            {
                message = $"PREVIEW: {result.Changes.Count} change(s), {result.Unchanged} already as given. Call again with confirm=true to write.";
            }

            return new ResponseDeviceWrite
            {
                Executed = result.Executed,
                Changes = changes,
                Unchanged = result.Unchanged,
                Problems = result.Problems.Count > 0 ? result.Problems : null,
                Warnings = result.Warnings.Count > 0 ? result.Warnings : null,
                Skipped = result.Skipped.Count > 0 ? result.Skipped : null,
                Backup = result.Backup,
                Message = message,
                Meta = result.Executed ? OkMeta() : new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true }
            };
        }
    }
}
