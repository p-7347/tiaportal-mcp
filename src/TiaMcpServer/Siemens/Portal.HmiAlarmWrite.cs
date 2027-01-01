using Siemens.Engineering;
using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.HmiAlarm;
using Siemens.Engineering.HmiUnified.Scripts;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Writing WinCC Unified discrete and analog alarms and alarm classes (kind 'class'), and reading and importing global script
        // modules (BACKLOG C1 alarms part, C7).
        //
        // Callers: SetHmiAlarms, DeleteHmiAlarms, GetHmiScriptModules and ImportHmiScriptModules in
        // McpServer.HmiAlarmWrite.cs. Affected API: additive. Every write call saves the previous
        // state as a .json backup.
        //
        // Alarm properties are set generically by their Openness attribute name ('EventText',
        // 'AlarmClass', 'RaisedStateTag', 'TriggerBitAddress', 'Priority', ...), converted to the
        // attribute's own type, so new properties need no code. Texts are written to every project
        // language. As in the other HMI write tools, every entry is checked before the first write.
        //
        // Script modules have no object model for their code: Openness exports and imports them as
        // files, so the read tool exports into a scratch folder and returns the text, and the write
        // tool imports a folder the caller prepared (typically an edited export).

        public sealed class HmiAlarmChange
        {
            public string Name { get; set; } = string.Empty;

            /// <summary>Created, Updated, Unchanged or Deleted.</summary>
            public string Action { get; set; } = string.Empty;

            /// <summary>Property name to value after the call (before it, for Deleted).</summary>
            public Dictionary<string, string> Values { get; set; } = new Dictionary<string, string>();
        }

        public sealed class HmiAlarmWriteResult
        {
            public List<HmiAlarmChange> Changes { get; set; } = new List<HmiAlarmChange>();
            public string? Backup { get; set; }
            public string? BackupWarning { get; set; }
        }

        public sealed class HmiScriptModuleInfo
        {
            public string Name { get; set; } = string.Empty;
            public List<HmiScriptFile> Files { get; set; } = new List<HmiScriptFile>();
        }

        public sealed class HmiScriptFile
        {
            public string Name { get; set; } = string.Empty;
            public string? Text { get; set; }
            public bool Truncated { get; set; }
        }

        private const int MaxScriptFileChars = 20000;

        /// <summary>One alarm of a SetHmiAlarms call: its name and property name to value text.</summary>
        public sealed class HmiAlarmSpec
        {
            public string Name { get; set; } = string.Empty;
            public List<KeyValuePair<string, string>> Properties { get; set; } = new List<KeyValuePair<string, string>>();
        }

        /// <param name="kind">'discrete', 'analog' or 'class' (alarm classes).</param>
        /// <param name="createMissing">Create an alarm that does not exist yet; otherwise it is an error.</param>
        public HmiAlarmWriteResult SetHmiAlarms(string softwarePath, string kind, IReadOnlyList<HmiAlarmSpec> alarms, bool createMissing, string toolName)
        {
            return Operation.Run(_logger, nameof(SetHmiAlarms), PortalErrorCode.InvalidParams,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    var alarmKind = ParseAlarmKind(kind);

                    if (alarms.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "No alarms given.");
                    }

                    var problems = new List<string>();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var existing = new List<(HmiAlarmSpec Spec, IEngineeringObject? Alarm)>();

                    foreach (var spec in alarms)
                    {
                        var name = (spec.Name ?? string.Empty).Trim();
                        if (name.Length == 0)
                        {
                            problems.Add("an entry has no name");
                            continue;
                        }

                        if (!seen.Add(name))
                        {
                            problems.Add($"'{name}': given twice");
                            continue;
                        }

                        var alarm = FindHmiAlarm(hmi, alarmKind, name);
                        if (alarm == null && !createMissing)
                        {
                            problems.Add($"'{name}': no such {KindLabel(alarmKind)} (set 'createMissing' to create it)");
                            continue;
                        }

                        existing.Add((spec, alarm));
                    }

                    // Properties of existing alarms are checked now; new ones are checked against
                    // an existing alarm of the same kind when there is one, else after creating them.
                    var sample = existing.Select(e => e.Alarm).FirstOrDefault(a => a != null)
                        ?? AllHmiAlarms(hmi, alarmKind).FirstOrDefault(a => !IsSystemAlarmClass(a));

                    foreach (var (spec, alarm) in existing)
                    {
                        var target = alarm ?? sample;
                        if (target != null)
                        {
                            ResolveAlarmWrites(target, spec, problems);
                        }
                    }

                    ThrowIfProblems(problems, "Nothing was changed");

                    var before = existing.Where(e => e.Alarm != null)
                        .Select(e => new { name = e.Spec.Name, values = e.Spec.Properties.ToDictionary(p => p.Key, p => AlarmValueText(e.Alarm!, p.Key)) })
                        .ToList();

                    var result = new HmiAlarmWriteResult();
                    if (before.Count > 0)
                    {
                        var json = JsonSerializer.Serialize(new { softwarePath, kind, alarms = before }, new JsonSerializerOptions { WriteIndented = true });
                        var backup = WriteBackup(toolName, $"{before.Count} HMI alarm(s)", true, file => File.WriteAllText(file.FullName, json), "json");
                        result.Backup = backup.Path;
                        result.BackupWarning = backup.Warning;
                    }

                    var writes = new List<(HmiAlarmSpec Spec, IEngineeringObject Alarm, bool Created)>();
                    foreach (var (spec, alarm) in existing)
                    {
                        var target = alarm ?? CreateHmiAlarm(hmi, alarmKind, spec.Name.Trim());
                        writes.Add((spec, target, alarm == null));
                    }

                    // New alarms without a sample to check against are checked here, still before any property write.
                    if (sample == null)
                    {
                        foreach (var write in writes)
                        {
                            ResolveAlarmWrites(write.Alarm, write.Spec, problems);
                        }

                        ThrowIfProblems(problems, "Nothing was changed");
                    }

                    foreach (var (spec, alarm, created) in writes)
                    {
                        var changed = false;
                        foreach (var write in ResolveAlarmWrites(alarm, spec, problems))
                        {
                            if (write.Text != null)
                            {
                                if (!string.Equals(PropertyText(write.Before), PlainText(write.Text) ?? string.Empty, StringComparison.Ordinal))
                                {
                                    SetHmiText((MultilingualText)write.Before!, write.Text);
                                    changed = true;
                                }
                            }
                            else if (!Equals(write.Before, write.Value))
                            {
                                write.Owner.SetAttribute(write.Attribute, write.Value);
                                changed = true;
                            }
                        }

                        result.Changes.Add(new HmiAlarmChange
                        {
                            Name = spec.Name.Trim(),
                            Action = created ? "Created" : changed ? "Updated" : "Unchanged",
                            Values = spec.Properties.ToDictionary(p => p.Key, p => AlarmValueText(alarm, p.Key) ?? string.Empty)
                        });
                    }

                    return result;
                },
                ("softwarePath", softwarePath), ("kind", kind), ("count", alarms.Count.ToString()));
        }

        public HmiAlarmWriteResult DeleteHmiAlarms(string softwarePath, string kind, IReadOnlyList<string> names, string regexName, string toolName)
        {
            return Operation.Run(_logger, nameof(DeleteHmiAlarms), PortalErrorCode.DeleteFailed,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    var alarmKind = ParseAlarmKind(kind);
                    var regex = string.IsNullOrWhiteSpace(regexName) ? null : new Regex(regexName, RegexOptions.IgnoreCase);

                    if (names.Count == 0 && regex == null)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "Name the alarms to delete, or give a regular expression over their names.");
                    }

                    var problems = new List<string>();
                    var found = new List<IEngineeringObject>();

                    foreach (var name in names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var alarm = FindHmiAlarm(hmi, alarmKind, name);
                        if (alarm == null)
                        {
                            problems.Add($"'{name}': no such {KindLabel(alarmKind)}");
                        }
                        else if (IsSystemAlarmClass(alarm))
                        {
                            problems.Add($"'{name}': system alarm classes cannot be deleted");
                        }
                        else
                        {
                            found.Add(alarm);
                        }
                    }

                    if (regex != null)
                    {
                        found.AddRange(AllHmiAlarms(hmi, alarmKind).Where(a => regex.IsMatch(AlarmName(a)) && !found.Contains(a) && !IsSystemAlarmClass(a)));
                    }

                    ThrowIfProblems(problems, "Nothing was deleted");

                    if (found.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.NotFound, $"No {KindLabel(alarmKind)} matches '{regexName}'.");
                    }

                    var result = new HmiAlarmWriteResult();
                    var before = found.Select(a => new { name = AlarmName(a), values = AlarmValues(a) }).ToList();
                    var json = JsonSerializer.Serialize(new { softwarePath, kind, alarms = before }, new JsonSerializerOptions { WriteIndented = true });
                    var backup = WriteBackup(toolName, $"{found.Count} HMI alarm(s)", true, file => File.WriteAllText(file.FullName, json), "json");
                    result.Backup = backup.Path;
                    result.BackupWarning = backup.Warning;

                    for (var i = 0; i < found.Count; i++)
                    {
                        result.Changes.Add(new HmiAlarmChange { Name = before[i].name, Action = "Deleted", Values = before[i].values });
                        DeleteHmiAlarm(found[i]);
                    }

                    return result;
                },
                ("softwarePath", softwarePath), ("kind", kind));
        }

        public List<HmiScriptModuleInfo> GetHmiScriptModules(string softwarePath, string regexName, bool includeCode)
        {
            return Operation.Run(_logger, nameof(GetHmiScriptModules), PortalErrorCode.ExportFailed,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    var regex = string.IsNullOrWhiteSpace(regexName) ? null : new Regex(regexName, RegexOptions.IgnoreCase);
                    var result = new List<HmiScriptModuleInfo>();

                    using var scope = new SourceScope(_logger);

                    foreach (var module in hmi.Scripts)
                    {
                        if (regex != null && !regex.IsMatch(module.Name))
                        {
                            continue;
                        }

                        var info = new HmiScriptModuleInfo { Name = module.Name };
                        if (includeCode)
                        {
                            var directory = AbsoluteDirectory(Path.Combine(scope.Directory, FileNames.Safe(module.Name)));
                            foreach (var file in module.Export(directory))
                            {
                                info.Files.Add(ReadScriptFile(file));
                            }
                        }

                        result.Add(info);
                    }

                    return result;
                },
                ("softwarePath", softwarePath), ("regexName", regexName));
        }

        /// <summary>
        /// Imports the script files in 'sourceDirectory' (as 'GetHmiScriptModules' with
        /// 'exportPath' writes them). Every existing module is exported to the backup folder first.
        /// </summary>
        public (List<string> Modules, BackupResult Backup) ImportHmiScriptModules(string softwarePath, string sourceDirectory, string name, string toolName)
        {
            return Operation.Run(_logger, nameof(ImportHmiScriptModules), PortalErrorCode.ImportFailed,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);

                    if (!Directory.Exists(sourceDirectory))
                    {
                        throw new PortalException(PortalErrorCode.NotFound, $"sourceDirectory '{sourceDirectory}' does not exist on the PC running this server.");
                    }

                    var before = new List<object>();
                    using (var scope = new SourceScope(_logger))
                    {
                        foreach (var module in hmi.Scripts)
                        {
                            var directory = AbsoluteDirectory(Path.Combine(scope.Directory, FileNames.Safe(module.Name)));
                            before.Add(new { name = module.Name, files = module.Export(directory).Select(ReadScriptFile).ToList() });
                        }
                    }

                    var json = JsonSerializer.Serialize(new { softwarePath, modules = before }, new JsonSerializerOptions { WriteIndented = true });
                    var backup = WriteBackup(toolName, "HMI script modules", true, file => File.WriteAllText(file.FullName, json), "json");

                    var source = new DirectoryInfo(sourceDirectory);
                    var ok = string.IsNullOrWhiteSpace(name) ? hmi.Scripts.Import(source) : hmi.Scripts.Import(source, name.Trim());
                    if (!ok)
                    {
                        throw new PortalException(PortalErrorCode.ImportFailed,
                            $"TIA Portal did not import the script files in '{sourceDirectory}'. Use a folder as 'GetHmiScriptModules' exports it.");
                    }

                    return (hmi.Scripts.Select(m => m.Name).ToList(), backup);
                },
                ("softwarePath", softwarePath), ("sourceDirectory", sourceDirectory));
        }

        /// <summary>Exports the script modules into 'exportPath' for editing and returns the folder of each.</summary>
        public List<string> ExportHmiScriptModules(string softwarePath, string regexName, string exportPath)
        {
            return Operation.Run(_logger, nameof(ExportHmiScriptModules), PortalErrorCode.ExportFailed,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    var regex = string.IsNullOrWhiteSpace(regexName) ? null : new Regex(regexName, RegexOptions.IgnoreCase);
                    var directory = AbsoluteDirectory(exportPath);
                    var files = new List<string>();

                    foreach (var module in hmi.Scripts)
                    {
                        if (regex == null || regex.IsMatch(module.Name))
                        {
                            files.AddRange(module.Export(directory).Select(f => f.FullName));
                        }
                    }

                    return files;
                },
                ("softwarePath", softwarePath), ("exportPath", exportPath));
        }

        /// <summary>
        /// Creates the folder and returns it with its full path: the DirectoryInfo that
        /// Directory.CreateDirectory returns can carry a relative path, which the script export rejects.
        /// </summary>
        private static DirectoryInfo AbsoluteDirectory(string path)
        {
            var full = Path.GetFullPath(path);
            Directory.CreateDirectory(full);
            return new DirectoryInfo(full);
        }

        private static HmiScriptFile ReadScriptFile(FileInfo file)
        {
            var text = File.ReadAllText(file.FullName);
            return new HmiScriptFile
            {
                Name = file.Name,
                Text = text.Length > MaxScriptFileChars ? text.Substring(0, MaxScriptFileChars) : text,
                Truncated = text.Length > MaxScriptFileChars
            };
        }

        private enum HmiAlarmKind
        {
            Discrete,
            Analog,
            Class
        }

        private static HmiAlarmKind ParseAlarmKind(string kind)
        {
            var value = (kind ?? string.Empty).Trim();
            if (value.Length == 0 || value.Equals("discrete", StringComparison.OrdinalIgnoreCase)) return HmiAlarmKind.Discrete;
            if (value.Equals("analog", StringComparison.OrdinalIgnoreCase)) return HmiAlarmKind.Analog;
            if (value.Equals("class", StringComparison.OrdinalIgnoreCase) || value.Equals("alarmclass", StringComparison.OrdinalIgnoreCase)) return HmiAlarmKind.Class;

            throw new PortalException(PortalErrorCode.InvalidParams, $"Unknown alarm kind '{kind}'. Use 'discrete', 'analog' or 'class'.");
        }

        private static string KindLabel(HmiAlarmKind kind) => kind switch
        {
            HmiAlarmKind.Analog => "analog alarm",
            HmiAlarmKind.Class => "alarm class",
            _ => "discrete alarm"
        };

        private static IEngineeringObject? FindHmiAlarm(HmiSoftware hmi, HmiAlarmKind kind, string name) => kind switch
        {
            HmiAlarmKind.Analog => hmi.AnalogAlarms.Find(name),
            HmiAlarmKind.Class => hmi.AlarmClasses.Find(name),
            _ => hmi.DiscreteAlarms.Find(name)
        };

        private static IEnumerable<IEngineeringObject> AllHmiAlarms(HmiSoftware hmi, HmiAlarmKind kind) => kind switch
        {
            HmiAlarmKind.Analog => hmi.AnalogAlarms.Cast<IEngineeringObject>(),
            HmiAlarmKind.Class => hmi.AlarmClasses.Cast<IEngineeringObject>(),
            _ => hmi.DiscreteAlarms.Cast<IEngineeringObject>()
        };

        private static IEngineeringObject CreateHmiAlarm(HmiSoftware hmi, HmiAlarmKind kind, string name) => kind switch
        {
            HmiAlarmKind.Analog => hmi.AnalogAlarms.Create(name),
            HmiAlarmKind.Class => hmi.AlarmClasses.Create(name),
            _ => hmi.DiscreteAlarms.Create(name)
        };

        private static void DeleteHmiAlarm(IEngineeringObject alarm)
        {
            switch (alarm)
            {
                case HmiAnalogAlarm analog: analog.Delete(); break;
                case HmiAlarmClass alarmClass: alarmClass.Delete(); break;
                default: ((HmiDiscreteAlarm)alarm).Delete(); break;
            }
        }

        /// <summary>TIA's own alarm classes (Alarm, Warning, SystemAlarm, ...): never deleted, never used as a sample.</summary>
        private static bool IsSystemAlarmClass(IEngineeringObject? alarm)
        {
            try
            {
                return alarm is HmiAlarmClass alarmClass && alarmClass.IsSystem;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// The object that holds a property path: the alarm itself for 'Priority', its state
        /// visuals for 'RaisedState.BackColor' (alarm classes). attribute is the last segment.
        /// </summary>
        private static IEngineeringObject? ResolveAlarmOwner(IEngineeringObject alarm, string path, out string attribute)
        {
            var parts = path.Split('.');
            attribute = parts[parts.Length - 1].Trim();
            var owner = alarm;

            for (var index = 0; index < parts.Length - 1; index++)
            {
                var part = parts[index].Trim();
                object? next = null;
                try
                {
                    next = owner.GetType().GetProperties()
                        .FirstOrDefault(p => p.Name.Equals(part, StringComparison.OrdinalIgnoreCase) && p.GetIndexParameters().Length == 0)
                        ?.GetValue(owner);
                }
                catch (Exception)
                {
                    next = null;
                }

                if (next is not IEngineeringObject child)
                {
                    return null;
                }

                owner = child;
            }

            return owner;
        }

        private static string AlarmName(IEngineeringObject alarm) => alarm.GetAttribute("Name") as string ?? string.Empty;

        /// <summary>Every readable plain or text attribute of an alarm, for backups.</summary>
        private static Dictionary<string, string> AlarmValues(IEngineeringObject alarm)
        {
            var values = new Dictionary<string, string>();
            foreach (var property in AlarmTextProperties(alarm))
            {
                values[property.Name] = PropertyText(property.GetValue(alarm)) ?? string.Empty;
            }

            // Write-only attributes always fail to read; leaving them out keeps the batch read intact.
            var names = alarm.GetAttributeInfos()
                .Where(info => info.AccessMode != EngineeringAttributeAccessMode.None && info.AccessMode != EngineeringAttributeAccessMode.Write)
                .Select(info => info.Name).ToList();
            var reads = BulkAttributes.Get(alarm, names);

            for (var index = 0; index < names.Count; index++)
            {
                // Attributes that cannot be read in this state (Error set) are left out of the backup.
                var value = reads[index].Value;
                if (reads[index].Error == null && (value is MultilingualText || (value != null && IsPlainValue(value))))
                {
                    values[names[index]] = PropertyText(value) ?? string.Empty;
                }
            }

            // Alarm classes keep their colors in four state objects (RaisedState, ...).
            foreach (var property in alarm.GetType().GetProperties().Where(p => typeof(IEngineeringObject).IsAssignableFrom(p.PropertyType) && p.Name.EndsWith("State", StringComparison.Ordinal)))
            {
                try
                {
                    if (property.GetValue(alarm) is IEngineeringObject state)
                    {
                        foreach (var info in state.GetAttributeInfos().Where(i => i.AccessMode != EngineeringAttributeAccessMode.None && i.AccessMode != EngineeringAttributeAccessMode.Write))
                        {
                            values[$"{property.Name}.{info.Name}"] = PropertyText(state.GetAttribute(info.Name)) ?? string.Empty;
                        }
                    }
                }
                catch (Exception)
                {
                    // A state that cannot be read is left out of the backup.
                }
            }

            return values;
        }

        /// <summary>The multilingual text properties of an alarm (EventText, InfoText, AlarmParameter texts, ...).</summary>
        private static List<System.Reflection.PropertyInfo> AlarmTextProperties(IEngineeringObject alarm) =>
            alarm.GetType().GetProperties()
                .Where(p => p.PropertyType == typeof(MultilingualText) && p.GetIndexParameters().Length == 0)
                .ToList();

        private static string? AlarmValueText(IEngineeringObject alarm, string attribute)
        {
            try
            {
                if (attribute.Contains('.'))
                {
                    var owner = ResolveAlarmOwner(alarm, attribute, out var last);
                    return owner == null ? null : PropertyText(owner.GetAttribute(last));
                }

                var property = AlarmTextProperties(alarm).FirstOrDefault(p => p.Name.Equals(attribute, StringComparison.OrdinalIgnoreCase));
                return PropertyText(property != null ? property.GetValue(alarm) : alarm.GetAttribute(attribute));
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Converts every property of one entry; problems are collected, not thrown.</summary>
        private static List<ItemPropertyWrite> ResolveAlarmWrites(IEngineeringObject alarm, HmiAlarmSpec spec, List<string> problems)
        {
            var writes = new List<ItemPropertyWrite>();
            var infos = alarm.GetAttributeInfos().ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
            var texts = AlarmTextProperties(alarm);

            foreach (var pair in spec.Properties)
            {
                if (pair.Key.Equals("Name", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (pair.Key.Contains('.'))
                {
                    var owner = ResolveAlarmOwner(alarm, pair.Key, out var last);
                    var ownerInfo = owner?.GetAttributeInfos().FirstOrDefault(i => i.Name.Equals(last, StringComparison.OrdinalIgnoreCase));
                    if (owner == null || ownerInfo == null)
                    {
                        problems.Add($"'{spec.Name}': no property '{pair.Key}' (state colors are e.g. 'RaisedState.BackColor', 'RaisedState.TextColor', 'RaisedState.Flashing')");
                        continue;
                    }

                    if (ownerInfo.AccessMode != EngineeringAttributeAccessMode.ReadWrite)
                    {
                        problems.Add($"'{spec.Name}.{pair.Key}' is read-only");
                        continue;
                    }

                    try
                    {
                        var ownerCurrent = owner.GetAttribute(ownerInfo.Name);
                        writes.Add(new ItemPropertyWrite
                        {
                            Item = spec.Name, Path = pair.Key, Owner = owner, Attribute = ownerInfo.Name, Before = ownerCurrent,
                            Value = ownerCurrent == null || ownerCurrent is string ? pair.Value : ConvertPropertyValue(pair.Value, ownerCurrent.GetType(), $"{spec.Name}.{pair.Key}")
                        });
                    }
                    catch (PortalException pex)
                    {
                        problems.Add(pex.Message);
                    }
                    catch (Exception ex)
                    {
                        problems.Add($"'{spec.Name}.{pair.Key}': not readable ({ex.Message})");
                    }

                    continue;
                }

                var textProperty = texts.FirstOrDefault(p => p.Name.Equals(pair.Key, StringComparison.OrdinalIgnoreCase));
                if (textProperty != null)
                {
                    // Texts (EventText, InfoText, ...) are .NET properties, not Openness attributes.
                    var text = textProperty.GetValue(alarm);
                    if (text is MultilingualText)
                    {
                        writes.Add(new ItemPropertyWrite { Item = spec.Name, Path = textProperty.Name, Owner = alarm, Attribute = textProperty.Name, Before = text, Text = pair.Value });
                    }
                    else
                    {
                        problems.Add($"'{spec.Name}.{textProperty.Name}' has no text object to write to");
                    }

                    continue;
                }

                if (!infos.TryGetValue(pair.Key, out var info))
                {
                    problems.Add($"'{spec.Name}': alarms have no property '{pair.Key}'. Some: {string.Join(", ", texts.Select(p => p.Name).Concat(infos.Keys).OrderBy(k => k).Take(30))}");
                    continue;
                }

                object? current;
                try
                {
                    current = alarm.GetAttribute(info.Name);
                }
                catch (Exception ex)
                {
                    problems.Add($"'{spec.Name}.{info.Name}': not readable ({ex.Message})");
                    continue;
                }

                var write = new ItemPropertyWrite { Item = spec.Name, Path = info.Name, Owner = alarm, Attribute = info.Name, Before = current };

                if (current is MultilingualText)
                {
                    write.Text = pair.Value;
                }
                else if (info.AccessMode != EngineeringAttributeAccessMode.ReadWrite)
                {
                    problems.Add($"'{spec.Name}.{info.Name}' is read-only");
                    continue;
                }
                else
                {
                    try
                    {
                        write.Value = current == null || current is string
                            ? pair.Value
                            : ConvertPropertyValue(pair.Value, current.GetType(), $"{spec.Name}.{info.Name}");
                    }
                    catch (PortalException pex)
                    {
                        problems.Add(pex.Message);
                        continue;
                    }
                }

                writes.Add(write);
            }

            return writes;
        }
    }
}
