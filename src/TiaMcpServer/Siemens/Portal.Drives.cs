using Siemens.Engineering;
using Siemens.Engineering.HW;
using Siemens.Engineering.MC.Drives;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Offline parameters (p/r) of Startdrive drives (SINAMICS S200/S210/S120/G120, ...), Openness
        // manual V19 5.23.5.16: DeviceItem.GetService<DriveObjectContainer>().DriveObjects[i]
        // .Parameters.Find("p2000") / Find(947, 6). Reads only. GSD drives (e.g. V90 via GSD) have no
        // drive objects in Openness and are reported as such.

        public sealed class DriveParameterRow
        {
            public string Name { get; set; } = string.Empty;
            public string? Text { get; set; }
            public string? Unit { get; set; }
            public string? Min { get; set; }
            public string? Max { get; set; }
            public List<string?> Values { get; } = new List<string?>();

            /// <summary>Label of each enum value; null when the parameter has no enum list.</summary>
            public List<string?>? Texts { get; set; }
        }

        public sealed class DriveParametersResult
        {
            /// <summary>One entry per drive, "Device (axis)" when it came from an axis; 'values' follow this order.</summary>
            public List<string> Drives { get; } = new List<string>();
            public List<DriveParameterRow> Rows { get; } = new List<DriveParameterRow>();
            public int Compared { get; set; }
            public int Same { get; set; }
            public List<string> Notes { get; } = new List<string>();
            public string? StoppedReason { get; set; }
        }

        public DriveParametersResult GetDriveParameters(string softwarePath, IReadOnlyList<string> devicePaths, string deviceRegex, IReadOnlyList<string> axes,
            IReadOnlyList<string> parameterNames, string regexName, bool onlyDifferences, int maxScan, TimeSpan budget)
        {
            return Operation.Run(_logger, nameof(GetDriveParameters), PortalErrorCode.NotFound,
                () =>
                {
                    if (parameterNames.Count == 0 && string.IsNullOrEmpty(regexName))
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            "Give 'parameters' (e.g. 'p1082,p2000,r945[0]') or 'regexName' on the parameter name or text (e.g. 'p10[0-9][0-9]' or 'speed'); a drive has thousands of parameters.");
                    }

                    var result = new DriveParametersResult();
                    var drives = SelectDrives(softwarePath, devicePaths, deviceRegex, axes, result.Notes);
                    if (drives.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.NotFound,
                            "No Startdrive drive found. " + (result.Notes.Count > 0 ? string.Join(" ", result.Notes) : "Give 'devicePaths' (e.g. 'SINAMICS S_1'), 'deviceRegex' or 'axes' (technology object names)."));
                    }

                    var clock = Stopwatch.StartNew();
                    var regex = string.IsNullOrEmpty(regexName) ? null : new Regex(regexName, RegexOptions.IgnoreCase);

                    // Parameter names: the given list, else those of the first drive that match the regex.
                    var names = parameterNames.Select(n => n.Trim()).Where(n => n.Length > 0).ToList();
                    var meta = new Dictionary<string, DriveParameter>(StringComparer.OrdinalIgnoreCase);
                    if (names.Count == 0)
                    {
                        var scanned = 0;
                        foreach (var driveObject in drives[0].Objects)
                        {
                            foreach (DriveParameter parameter in driveObject.Parameters)
                            {
                                if (clock.Elapsed > budget || scanned >= maxScan)
                                {
                                    result.StoppedReason = $"stopped after {scanned} parameter(s) of '{drives[0].Label}' ({clock.Elapsed.TotalSeconds:0} s); give 'parameters' or a narrower 'regexName'";
                                    break;
                                }

                                scanned++;
                                var name = Try(() => parameter.Name);
                                if (string.IsNullOrEmpty(name) || meta.ContainsKey(name!) || IsArrayParent(parameter))
                                {
                                    continue;
                                }

                                var text = Try(() => parameter.ParameterText);
                                if (regex!.IsMatch(name!) || (text != null && regex.IsMatch(text)))
                                {
                                    names.Add(name!);
                                    meta[name!] = parameter;
                                }
                            }

                            if (result.StoppedReason != null)
                            {
                                break;
                            }
                        }
                    }

                    result.Drives.AddRange(drives.Select(d => d.Label));
                    var columns = new List<List<(string? Value, string? Text)>>();
                    foreach (var drive in drives)
                    {
                        if (clock.Elapsed > budget && columns.Count > 0)
                        {
                            result.StoppedReason = (result.StoppedReason != null ? result.StoppedReason + "; " : string.Empty) +
                                                   $"stopped after {budget.TotalSeconds:0} s at drive {columns.Count + 1} of {drives.Count}";
                            break;
                        }

                        var column = new List<(string? Value, string? Text)>(names.Count);
                        foreach (var name in names)
                        {
                            var parameter = FindDriveParameter(drive.Objects, name);
                            if (parameter == null)
                            {
                                column.Add(("(none)", null));
                                continue;
                            }

                            if (!meta.ContainsKey(name))
                            {
                                meta[name] = parameter;
                            }

                            var value = Try(() => FormatDriveValue(parameter.Value));
                            column.Add((value, EnumLabel(parameter, value)));
                        }

                        columns.Add(column);
                    }

                    if (columns.Count < result.Drives.Count)
                    {
                        result.Drives.RemoveRange(columns.Count, result.Drives.Count - columns.Count);
                    }

                    for (var row = 0; row < names.Count; row++)
                    {
                        var values = columns.Select(c => c[row].Value).ToList();
                        result.Compared++;
                        var same = values.All(v => v == values[0]);
                        if (same)
                        {
                            result.Same++;
                        }

                        if (same && onlyDifferences && columns.Count > 1)
                        {
                            continue;
                        }

                        // An array parameter's own entry ("p1082") holds no value; its elements ("p1082[0]") do.
                        if (values.All(v => v == null) && names.Any(n => n.StartsWith(names[row] + "[", StringComparison.OrdinalIgnoreCase)))
                        {
                            result.Compared--;
                            if (same)
                            {
                                result.Same--;
                            }

                            continue;
                        }

                        var entry = new DriveParameterRow { Name = names[row] };
                        if (meta.TryGetValue(names[row], out var info))
                        {
                            entry.Text = Try(() => EmptyToNull(info.ParameterText));
                            entry.Unit = Try(() => EmptyToNull(info.Unit));
                            entry.Min = Try(() => FormatDriveValue(info.MinValue));
                            entry.Max = Try(() => FormatDriveValue(info.MaxValue));
                        }

                        entry.Values.AddRange(values);
                        var texts = columns.Select(c => c[row].Text).ToList();
                        if (texts.Any(t => t != null))
                        {
                            entry.Texts = texts;
                        }

                        result.Rows.Add(entry);
                    }

                    return result;
                },
                ("deviceRegex", deviceRegex), ("regexName", regexName));
        }

        private sealed class DriveSelection
        {
            public string Label = string.Empty;
            public List<DriveObject> Objects = new List<DriveObject>();
        }

        private List<DriveSelection> SelectDrives(string softwarePath, IReadOnlyList<string> devicePaths, string deviceRegex, IReadOnlyList<string> axes, List<string> notes)
        {
            var selected = new List<DriveSelection>();
            var byName = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
            foreach (var device in GetDevices())
            {
                var name = Try(() => device.Name);
                if (!string.IsNullOrEmpty(name) && !byName.ContainsKey(name!))
                {
                    byName[name!] = device;
                }
            }

            void Add(Device device, string label)
            {
                if (selected.Any(s => s.Label == label))
                {
                    return;
                }

                var objects = DriveObjectsOf(device);
                if (objects.Count == 0)
                {
                    notes.Add($"'{label}' has no Startdrive drive objects (GSD drive or not a drive).");
                    return;
                }

                selected.Add(new DriveSelection { Label = label, Objects = objects });
            }

            foreach (var path in devicePaths.Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                var device = byName.TryGetValue(path, out var found) ? found : GetDevice(path);
                if (device == null)
                {
                    throw new PortalException(PortalErrorCode.NotFound, $"Device '{path}' not found. 'GetDevices' lists them.");
                }

                Add(device, device.Name);
            }

            foreach (var axis in axes.Select(a => a.Trim()).Where(a => a.Length > 0))
            {
                var match = RequireTechnologyObject(softwarePath, axis);
                var connections = ReadConnections(match.Object);
                FillModulesFromAddresses(softwarePath, connections);
                var module = connections.Interfaces.FirstOrDefault(i => i.Role == "Drive" && i.IsConnected == true)?.Module;
                var deviceName = module?.Split('/')[0];
                if (deviceName == null || !byName.TryGetValue(deviceName, out var device))
                {
                    notes.Add($"Axis '{match.Path}': no connected drive found{(module != null ? $" ('{module}')" : string.Empty)}.");
                    continue;
                }

                Add(device, $"{device.Name} ({match.Object.Name})");
            }

            if (!string.IsNullOrWhiteSpace(deviceRegex))
            {
                var regex = new Regex(deviceRegex, RegexOptions.IgnoreCase);
                foreach (var pair in byName.Where(p => regex.IsMatch(p.Key)).OrderBy(p => Regex.Replace(p.Key, @"\d+", m => m.Value.PadLeft(8, '0')), StringComparer.OrdinalIgnoreCase))
                {
                    Add(pair.Value, pair.Key);
                }
            }

            return selected;
        }

        /// <summary>Drive objects of every device item of the device that offers the DriveObjectContainer service (header module, CU, ...).</summary>
        private static List<DriveObject> DriveObjectsOf(Device device)
        {
            var list = new List<DriveObject>();

            void Walk(DeviceItemComposition items, int depth)
            {
                foreach (DeviceItem item in items)
                {
                    var container = Try(() => item.GetService<DriveObjectContainer>());
                    if (container != null)
                    {
                        foreach (DriveObject driveObject in container.DriveObjects)
                        {
                            list.Add(driveObject);
                        }
                    }

                    if (depth < 2)
                    {
                        Walk(item.DeviceItems, depth + 1);
                    }
                }
            }

            Walk(device.DeviceItems, 0);
            return list;
        }

        /// <summary>
        /// The parameter by name. A name without index of an indexed parameter ("p1082" with
        /// p1082[0..n]) is the array parent, whose value is not the drive's setting and which cannot
        /// be written; element [0] is returned instead.
        /// </summary>
        private static DriveParameter? FindDriveParameter(List<DriveObject> objects, string name)
        {
            var parameter = FindDriveParameterExact(objects, name);
            if (parameter != null && !name.Contains("[") && IsArrayParent(parameter))
            {
                return FindDriveParameterExact(objects, name + "[0]") ?? parameter;
            }

            return parameter;
        }

        private static bool IsArrayParent(DriveParameter parameter) => (Try(() => (int?)Convert.ToInt32(parameter.ArrayLength)) ?? 0) > 0;

        private static DriveParameter? FindDriveParameterExact(List<DriveObject> objects, string name)
        {
            foreach (var driveObject in objects)
            {
                var parameter = Try(() => driveObject.Parameters.Find(name));
                if (parameter != null)
                {
                    return parameter;
                }

                // "p1082" also finds "p1082[0]"-less spellings like "p01082".
                var numeric = Regex.Match(name, @"^[pr]0*(\d+)(?:\[(\d+)\])?$", RegexOptions.IgnoreCase);
                if (numeric.Success)
                {
                    var number = int.Parse(numeric.Groups[1].Value, CultureInfo.InvariantCulture);
                    var index = numeric.Groups[2].Success ? int.Parse(numeric.Groups[2].Value, CultureInfo.InvariantCulture) : -1;
                    parameter = Try(() => driveObject.Parameters.Find(number, index)) ?? (index < 0 ? Try(() => driveObject.Parameters.Find(number, 0)) : null);
                    if (parameter != null)
                    {
                        return parameter;
                    }
                }
            }

            return null;
        }

        private static string? FormatDriveValue(object? value) => value switch
        {
            null => null,
            string text => text,
            bool flag => flag ? "true" : "false",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString()
        };

        private static string? EnumLabel(DriveParameter parameter, string? value)
        {
            if (value == null)
            {
                return null;
            }

            try
            {
                if (!(parameter.EnumValueList is IEnumerable list))
                {
                    return null;
                }

                foreach (var item in list)
                {
                    if (item == null)
                    {
                        continue;
                    }

                    var type = item.GetType();
                    var key = type.GetProperty("Key")?.GetValue(item);
                    var label = type.GetProperty("Value")?.GetValue(item);
                    if (key != null && string.Equals(FormatDriveValue(key), value, StringComparison.OrdinalIgnoreCase))
                    {
                        return label?.ToString();
                    }
                }
            }
            catch (Exception)
            {
                // No labels for this parameter.
            }

            return null;
        }
    }
}
