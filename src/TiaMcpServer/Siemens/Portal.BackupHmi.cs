using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Backups before DeleteHmiScreen and DeleteHmiScreenItem (audit 2027-01-01). WinCC Unified
        // screens cannot be exported in this Openness version, so the backup is the same snapshot
        // CopyHmiScreen reads (writable properties, texts, tag and script dynamizations, event
        // scripts, faceplate interfaces, toolbar elements), written as readable JSON next to the
        // other backups. It is a record to rebuild from by hand or with the HMI write tools; there is
        // no import for it.
        //
        // The snapshot reads many attributes and some fail by design, so the callers run it before
        // the tool transaction (any exception inside one makes TIA Portal refuse the commit).
        //
        // Callers: DeleteHmiScreen and DeleteHmiScreenItem in McpServer.HmiWrite.cs. Affected API:
        // additive only.

        private static readonly JsonSerializerOptions BackupJsonOptions = new JsonSerializerOptions { WriteIndented = true };

        public BackupResult BackupHmiScreen(string softwarePath, string screenName, string toolName)
        {
            return SafeBackup(() =>
            {
                var snapshot = ReadHmiScreenSnapshot(softwarePath, screenName);
                var document = new Dictionary<string, object?>
                {
                    ["tool"] = toolName,
                    ["time"] = DateTime.Now.ToString("o"),
                    ["software"] = softwarePath,
                    ["screen"] = snapshot.Name,
                    ["properties"] = PlainUi(snapshot.Screen),
                    ["items"] = snapshot.Items.Select(PlainItem).ToList(),
                    ["notRead"] = snapshot.Skipped.Count > 0 ? snapshot.Skipped : null
                };

                var json = JsonSerializer.Serialize(document, BackupJsonOptions);
                return WriteBackup(toolName, $"{softwarePath}/{snapshot.Name}", true, file => System.IO.File.WriteAllText(file.FullName, json), "json");
            });
        }

        public BackupResult BackupHmiScreenItem(string softwarePath, string screenName, string itemName, string toolName)
        {
            return SafeBackup(() =>
            {
                var item = RequireHmiScreenItem(softwarePath, screenName, itemName);
                var skipped = new List<string>();
                var snapshot = ReadItemSnapshot(item, skipped);
                var document = new Dictionary<string, object?>
                {
                    ["tool"] = toolName,
                    ["time"] = DateTime.Now.ToString("o"),
                    ["software"] = softwarePath,
                    ["screen"] = screenName,
                    ["item"] = PlainItem(snapshot),
                    ["notRead"] = skipped.Count > 0 ? skipped : null
                };

                var json = JsonSerializer.Serialize(document, BackupJsonOptions);
                return WriteBackup(toolName, $"{softwarePath}/{screenName}/{itemName}", true, file => System.IO.File.WriteAllText(file.FullName, json), "json");
            });
        }

        private static Dictionary<string, object?> PlainItem(HmiItemSnapshot item) => new Dictionary<string, object?>
        {
            ["name"] = item.Name,
            ["kind"] = item.Type.Name,
            ["containedType"] = item.ContainedType,
            ["properties"] = PlainUi(item.Ui),
            ["interface"] = item.Interface.Count == 0 ? null : item.Interface.Select(i => new Dictionary<string, object?>
            {
                ["property"] = i.PropertyName,
                ["value"] = PropertyText(i.Value),
                ["dynamizations"] = i.Dynamizations.Count == 0 ? null : i.Dynamizations.Select(PlainDynamization).ToList()
            }).ToList()
        };

        private static Dictionary<string, object?> PlainUi(HmiUiSnapshot ui)
        {
            var plain = new Dictionary<string, object?>();

            foreach (var value in ui.Values)
            {
                plain[value.Key] = PropertyText(value.Value);
            }

            foreach (var text in ui.Texts)
            {
                plain[text.Key] = text.Value;
            }

            foreach (var nested in ui.Nested)
            {
                plain[nested.Key] = PlainUi(nested.Value);
            }

            foreach (var list in ui.PartLists)
            {
                plain[list.Key] = list.Value.Select(e => new Dictionary<string, object?>
                {
                    ["index"] = e.Index,
                    ["name"] = e.Name,
                    ["kind"] = e.Type?.Name,
                    ["properties"] = PlainUi(e.Ui)
                }).ToList();
            }

            if (ui.Dynamizations.Count > 0)
            {
                plain["(dynamizations)"] = ui.Dynamizations.Select(PlainDynamization).ToList();
            }

            if (ui.Events.Count > 0)
            {
                plain["(events)"] = ui.Events.Select(e => new Dictionary<string, object?>
                {
                    ["event"] = e.EventType?.ToString(),
                    ["async"] = e.Async,
                    ["script"] = e.ScriptCode,
                    ["globalDefinitions"] = string.IsNullOrEmpty(e.GlobalDefinitionAreaScriptCode) ? null : e.GlobalDefinitionAreaScriptCode
                }).ToList();
            }

            return plain;
        }

        private static Dictionary<string, object?> PlainDynamization(HmiDynamizationSnapshot dynamization) => new Dictionary<string, object?>
        {
            ["property"] = dynamization.PropertyName,
            ["kind"] = dynamization.Type.Name,
            ["settings"] = PlainUi(dynamization.Ui)
        };
    }
}
