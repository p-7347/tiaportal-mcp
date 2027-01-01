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
        // WinCC Unified screen item dynamizations in full (BACKLOG C6). See Portal.HmiDynamization.cs.

        #region read

        [McpServerTool(Name = "GetHmiDynamizations", Title = "Get HMI dynamizations", ReadOnly = true, Idempotent = true, OpenWorld = false),
         Description("Use to find out what drives a property of a WinCC Unified screen item, e.g. which tag value or bit turns a lamp green. Lists each dynamization in full: the tag with its mapping table (value, range or bit -> property value, colors as '#RRGGBB') or formula, script code with its trigger, flashing colors and rate, resource list. Only items that have a dynamization are listed")]
        public static ResponseHmiDynamizations GetHmiDynamizations(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("screenName: name of the screen, as 'GetHmiScreens' lists it, e.g. 'Door Overview'")] string screenName,
            [Description("regexName: optional name or regular expression to filter the items, e.g. 'Button_1$'. Empty (default) reads all items")] string regexName = "",
            [Description("propertyName: optional property to show, e.g. 'BackColor'. Empty (default) shows every dynamized property")] string propertyName = "")
        {
            try
            {
                var result = Portal.GetHmiDynamizations(softwarePath, screenName, regexName, propertyName, TimeSpan.FromSeconds(40));
                var count = result.Items.Sum(i => i.Dynamizations.Count);

                return new ResponseHmiDynamizations
                {
                    Message = $"{count} dynamization(s) on {result.Items.Count} of {result.ItemsLookedAt} item(s) of screen '{screenName}' in '{softwarePath}'." +
                              (result.StoppedReason != null ? $" Incomplete: {result.StoppedReason}." : string.Empty),
                    Items = result.Items,
                    StoppedReason = result.StoppedReason,
                    Meta = new JsonObject
                    {
                        ["timestamp"] = DateTime.Now,
                        ["success"] = true,
                        ["count"] = count,
                        ["complete"] = result.StoppedReason == null
                    }
                };
            }
            catch (PortalException pex)
            {
                throw new McpException(pex.Message, pex);
            }
            catch (Exception ex) when (ex is not McpException)
            {
                throw new McpException($"Unexpected error reading the dynamizations of screen '{screenName}' in '{softwarePath}': {ex.Message}", ex);
            }
        }

        #endregion

        #region write

        [WriteTool]
        [McpServerTool(Name = "SetHmiTagDynamization", Title = "Set HMI tag dynamization", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to make a property of a WinCC Unified screen item follow an HMI tag, e.g. a lamp's BackColor green at 0 and red at 1. Binds the tag and, when 'mapping' or 'formula' is given, replaces how tag values map to property values. A property that already has another kind of dynamization (script, flashing) must be cleared with 'DeleteHmiDynamization' first. The previous dynamization is backed up as JSON. Returns the dynamization as read back")]
        public static ResponseHmiDynamizationWrite SetHmiTagDynamization(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("screenName: name of the screen, e.g. 'Door Overview'")] string screenName,
            [Description("itemName: name of the item, e.g. 'Lamp_Door1'")] string itemName,
            [Description("propertyName: the property to dynamize, as named in TIA Portal's property list, e.g. 'BackColor', 'Visible', 'ProcessValue'")] string propertyName,
            [Description("tagName: the HMI tag, as 'GetHmiTags' lists it, e.g. 'Door1_Closed'")] string tagName,
            [Description("mapping: optional JSON array of range entries from tag value to property value, e.g. '[{\"from\":0,\"to\":0,\"value\":\"#00FF00\"},{\"from\":1,\"to\":1,\"value\":\"#FF0000\"}]'. 'from' and 'to' are both required (open ranges cannot be written); colors as '#RRGGBB'; optional per entry: flashing (true), alternateValue, flashingRate (Slow, Medium, Fast). '[]' clears the table; empty (default) keeps the current mapping")] string? mapping = null,
            [Description("formula: optional value converter formula instead of a mapping; empty (default) keeps the current one")] string? formula = null,
            [Description("mappingMode: how 'mapping' is applied: 'replace' (default) writes the whole table, 'add' adds the given entries and changes the ones with the same from/to, the rest stay, 'remove' deletes the entries with the given from/to ('value' may be left out). E.g. mapping '[{\"from\":4004,\"to\":4004,\"value\":\"4004 Alarm Statistics\"}]' with 'add' adds one row to a 99-row table")] string? mappingMode = null)
        {
            return Guarded(nameof(SetHmiTagDynamization), () =>
            {
                var result = Portal.SetHmiTagDynamization(softwarePath, screenName, itemName, propertyName, tagName, mapping, formula, mappingMode);
                return DynamizationWritten(MissingTagWarning(softwarePath, tagName) + $"'{itemName}.{propertyName}' on screen '{screenName}' follows HMI tag '{tagName}'.", result);
            });
        }

        [WriteTool]
        [McpServerTool(Name = "SetHmiTagDynamizations", Title = "Set HMI tag dynamization on many items", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to bind the same property of many WinCC Unified screen items to their own HMI tags in one call, e.g. 50 status lamps each to its status tag, with one shared mapping table. Items by 'itemRegex' (its groups build the tag name from 'tagName', e.g. itemRegex '^L_U(\\d+)_(\\d+)$' and tagName 'Diag_U{$1}_Process{$2}') or by an 'items' list. The mapping comes from 'mapping', 'formula' or 'mappingFromItem' (copy one item's table to all), or stays. Every item is checked first; one problem changes nothing. Run with preview true to see the item -> tag list first. Previous dynamizations go to one .json backup. Stops after about 40 s and lists the items left in 'notDone'; open the screen tab in TIA Portal first, binding is several times faster then")]
        public static ResponseHmiBulkDynamization SetHmiTagDynamizations(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("screenName: name of the screen, e.g. 'Door Overview'")] string screenName,
            [Description("propertyName: the property to dynamize on every item, e.g. 'BackColor'")] string propertyName,
            [Description("itemRegex: regular expression over the item names, e.g. '^L_U(\\d+)_(\\d+)$'; its groups ($1, ${name}) can be used in 'tagName'. Empty when 'items' is given")] string itemRegex = "",
            [Description("tagName: HMI tag for each item, with $1, $2 or ${name} replaced by the groups of 'itemRegex', e.g. 'Diag_U{$1}_Process{$2}' (braces outside $ stay as they are). With 'items', the tag of entries that give none. Empty keeps the tag each item is bound to")] string tagName = "",
            [Description("items: optional JSON array instead of itemRegex, e.g. '[{\"item\":\"Lamp_1\",\"tag\":\"Door1_Closed\"},{\"item\":\"Lamp_2\",\"tag\":\"Door2_Closed\"}]'; 'tag' may be left out to use 'tagName' or keep the bound tag")] string items = "",
            [Description("mapping: optional JSON array of range entries for every item, as in 'SetHmiTagDynamization', e.g. '[{\"from\":0,\"to\":0,\"value\":\"#C8C8C8\"},{\"from\":1,\"to\":1,\"value\":\"#00FF00\"}]'. Empty (default) keeps each item's mapping")] string? mapping = null,
            [Description("formula: optional value converter formula for every item instead of a mapping")] string? formula = null,
            [Description("mappingMode: how 'mapping' is applied: 'replace' (default), 'add' or 'remove', as in 'SetHmiTagDynamization'")] string? mappingMode = null,
            [Description("mappingFromItem: optional item on the same screen whose mapping table for this property is copied to every item, e.g. 'L_U6_0'")] string mappingFromItem = "",
            [Description("preview: true lists the items with their tag before and after and writes nothing (default false)")] bool preview = false)
        {
            return Guarded(nameof(SetHmiTagDynamizations), () =>
            {
                var list = ParseItemTagList(items);
                var result = Portal.SetHmiTagDynamizations(softwarePath, screenName, propertyName, itemRegex, list, tagName,
                    mapping, formula, mappingMode, mappingFromItem, preview, TimeSpan.FromSeconds(40), nameof(SetHmiTagDynamizations));

                var missing = result.MissingTags == null ? string.Empty
                    : $" {result.MissingTags.Count} tag(s) do not exist in the HMI tag tables (TIA shows them red): {string.Join(", ", result.MissingTags.Take(10))}{(result.MissingTags.Count > 10 ? ", ..." : string.Empty)}.";
                var timing = result.Items.Count == 0 ? string.Empty
                    : $" {result.WriteMs / 1000.0:0.0} s writing, {result.WriteMs / Math.Max(1, result.Items.Count)} ms per item.";

                return new ResponseHmiBulkDynamization
                {
                    Message = preview
                        ? $"Preview: {result.Items.Count} item(s) of screen '{screenName}' would get '{propertyName}' bound as listed. Nothing was changed.{missing}"
                        : $"{result.Items.Count} item(s) of screen '{screenName}': '{propertyName}' follows the listed tag.{timing}{missing}" +
                          (result.StoppedReason != null ? $" Incomplete: {result.StoppedReason}." : string.Empty) + $" {SaveHint}" + BackupNote(result.Backup),
                    Items = result.Items,
                    NotDone = result.NotDone,
                    MissingTags = result.MissingTags,
                    StoppedReason = result.StoppedReason,
                    ElapsedMs = result.ElapsedMs,
                    WriteMs = preview ? (long?)null : result.WriteMs,
                    Backup = result.Backup.Path,
                    BackupWarning = result.Backup.Warning,
                    Meta = preview ? new JsonObject { ["timestamp"] = DateTime.Now, ["success"] = true, ["preview"] = true } : OkMeta()
                };
            });
        }

        private static List<(string Item, string? Tag)>? ParseItemTagList(string items)
        {
            if (string.IsNullOrWhiteSpace(items))
            {
                return null;
            }

            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(items);
                if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
                {
                    throw new McpException("'items' must be a JSON array, e.g. [{\"item\":\"Lamp_1\",\"tag\":\"Door1_Closed\"}].");
                }

                var list = new List<(string Item, string? Tag)>();
                foreach (var entry in document.RootElement.EnumerateArray())
                {
                    if (entry.ValueKind == System.Text.Json.JsonValueKind.String)
                    {
                        list.Add((entry.GetString() ?? string.Empty, null));
                        continue;
                    }

                    var item = entry.TryGetProperty("item", out var i) ? i.GetString() : null;
                    if (string.IsNullOrWhiteSpace(item))
                    {
                        throw new McpException("Every 'items' entry needs 'item', e.g. {\"item\":\"Lamp_1\",\"tag\":\"Door1_Closed\"}.");
                    }

                    list.Add((item!, entry.TryGetProperty("tag", out var t) ? t.GetString() : null));
                }

                return list;
            }
            catch (System.Text.Json.JsonException ex)
            {
                throw new McpException($"'items' is not valid JSON: {ex.Message}", ex);
            }
        }

        [WriteTool]
        [McpServerTool(Name = "SetHmiScriptDynamization", Title = "Set HMI script dynamization", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to compute a property of a WinCC Unified screen item with a script, e.g. a text or color from several tags. Creates the script dynamization or changes its code and trigger. A property that already has another kind of dynamization must be cleared with 'DeleteHmiDynamization' first. The previous dynamization is backed up as JSON. Returns the dynamization as read back")]
        public static ResponseHmiDynamizationWrite SetHmiScriptDynamization(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("screenName: name of the screen, e.g. 'Door Overview'")] string screenName,
            [Description("itemName: name of the item, e.g. 'Lamp_Door1'")] string itemName,
            [Description("propertyName: the property to dynamize, e.g. 'BackColor'")] string propertyName,
            [Description("scriptCode: the JavaScript body that returns the property value, e.g. 'return Tags(\"Door1_Closed\").Read() ? 0xFF00FF00 : 0xFFFF0000;'")] string scriptCode,
            [Description("triggerType: optional trigger: Disabled, T100ms, T250ms, T500ms, T1s, T2s, T5s, T10s, CustomCycle, Tags or AutomaticTags. Empty (default) keeps the current one")] string? triggerType = null,
            [Description("triggerTags: optional comma separated HMI tags that trigger the script, e.g. 'Door1_Closed,Door1_Locked'; implies triggerType 'Tags'")] string? triggerTags = null,
            [Description("triggerCycle: optional cycle for triggerType 'CustomCycle', as TIA Portal shows it")] string? triggerCycle = null,
            [Description("globalDefinitionCode: optional code for the script's global definition area; empty (default) keeps it")] string? globalDefinitionCode = null)
        {
            return Guarded(nameof(SetHmiScriptDynamization), () =>
            {
                var result = Portal.SetHmiScriptDynamization(softwarePath, screenName, itemName, propertyName, scriptCode, triggerType, triggerTags, triggerCycle, globalDefinitionCode);
                return DynamizationWritten($"'{itemName}.{propertyName}' on screen '{screenName}' is computed by a script.", result);
            });
        }

        [WriteTool]
        [McpServerTool(Name = "SetHmiFlashingDynamization", Title = "Set HMI flashing dynamization", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to make a color property of a WinCC Unified screen item flash between two colors. Creates the flashing dynamization or changes it; arguments left empty keep their value. A property that already has another kind of dynamization must be cleared with 'DeleteHmiDynamization' first (a tag mapping entry can flash on its own: see 'SetHmiTagDynamization'). The previous dynamization is backed up as JSON. Returns the dynamization as read back")]
        public static ResponseHmiDynamizationWrite SetHmiFlashingDynamization(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("screenName: name of the screen, e.g. 'Door Overview'")] string screenName,
            [Description("itemName: name of the item, e.g. 'Lamp_Door1'")] string itemName,
            [Description("propertyName: the color property, e.g. 'BackColor'")] string propertyName,
            [Description("flashingCondition: optional Never, Always or RangeViolation")] string? flashingCondition = null,
            [Description("flashingRate: optional Slow (0.5 Hz), Medium (1 Hz) or Fast (2 Hz)")] string? flashingRate = null,
            [Description("color: optional first color, '#RRGGBB' or a name, e.g. '#FF0000'")] string? color = null,
            [Description("alternateColor: optional second color, e.g. '#FFFF00'")] string? alternateColor = null)
        {
            return Guarded(nameof(SetHmiFlashingDynamization), () =>
            {
                var result = Portal.SetHmiFlashingDynamization(softwarePath, screenName, itemName, propertyName, flashingCondition, flashingRate, color, alternateColor);
                return DynamizationWritten($"'{itemName}.{propertyName}' on screen '{screenName}' flashing set.", result);
            });
        }

        [WriteTool]
        [McpServerTool(Name = "DeleteHmiDynamization", Title = "Delete HMI dynamization", Destructive = true, Idempotent = true, OpenWorld = false),
         Description("Use to remove the dynamization (tag, script, flashing, ...) of one property of a WinCC Unified screen item; the property keeps its static value. The removed dynamization is returned and backed up as JSON")]
        public static ResponseHmiDynamizationWrite DeleteHmiDynamization(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("screenName: name of the screen, e.g. 'Door Overview'")] string screenName,
            [Description("itemName: name of the item, e.g. 'Lamp_Door1'")] string itemName,
            [Description("propertyName: the dynamized property, e.g. 'BackColor'")] string propertyName)
        {
            return Guarded(nameof(DeleteHmiDynamization), () =>
            {
                var result = Portal.DeleteHmiDynamization(softwarePath, screenName, itemName, propertyName);
                return DynamizationWritten($"{result.Previous?.Type} dynamization of '{itemName}.{propertyName}' on screen '{screenName}' deleted.", result);
            });
        }

        private static ResponseHmiDynamizationWrite DynamizationWritten(string what, Portal.HmiDynamizationWriteResult result) => new ResponseHmiDynamizationWrite
        {
            Message = $"{what} {SaveHint}" + BackupNote(result.Backup),
            ItemName = result.ItemName,
            Dynamization = result.Dynamization,
            Previous = result.Previous,
            Backup = result.Backup.Path,
            BackupWarning = result.Backup.Warning,
            Meta = OkMeta()
        };

        #endregion
    }
}
