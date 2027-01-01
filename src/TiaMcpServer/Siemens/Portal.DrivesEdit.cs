using Siemens.Engineering.MC.Drives;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Writes offline parameters of Startdrive drives (DriveParameter.Value). Only the offline
        // project changes: nothing is written to a drive online and nothing is downloaded.
        // Every value is checked on every drive before the first write; the old values are saved
        // as a tab-separated file in the backup folder; a write TIA refuses puts back the values
        // already written.

        public sealed class DriveParameterChange
        {
            public string Drive { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
            public string? OldValue { get; set; }
            public string? NewValue { get; set; }
            public string? NewText { get; set; }
            public bool Changed { get; set; }
        }

        public sealed class DriveParametersWritten
        {
            public List<string> Drives { get; } = new List<string>();
            public List<DriveParameterChange> Changes { get; } = new List<DriveParameterChange>();
            public BackupResult Backup { get; set; } = new BackupResult();
            public List<string> Notes { get; } = new List<string>();
        }

        public DriveParametersWritten SetDriveParameters(string softwarePath, IReadOnlyList<string> devicePaths, string deviceRegex, IReadOnlyList<string> axes,
            IReadOnlyList<KeyValuePair<string, string>> values, TimeSpan budget)
        {
            return Operation.Run(_logger, nameof(SetDriveParameters), PortalErrorCode.InvalidParams,
                () =>
                {
                    if (values.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "No parameters given, e.g. {\"p1082\": 1500}.");
                    }

                    var result = new DriveParametersWritten();
                    var drives = SelectDrives(softwarePath, devicePaths, deviceRegex, axes, result.Notes);
                    if (drives.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.NotFound,
                            "No Startdrive drive found. " + (result.Notes.Count > 0 ? string.Join(" ", result.Notes) : "Give 'devicePaths' (e.g. 'SINAMICS S_1'), 'deviceRegex' or 'axes'."));
                    }

                    // 1. Check everything first.
                    var clock = Stopwatch.StartNew();
                    var plan = new List<(DriveParameter Parameter, object? Old, object New, DriveParameterChange Change)>();
                    var problems = new List<string>();
                    foreach (var drive in drives)
                    {
                        if (clock.Elapsed > budget)
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams,
                                $"Nothing changed: checking stopped after {budget.TotalSeconds:0} s at drive {result.Drives.Count + 1} of {drives.Count}; select fewer drives per call.");
                        }

                        result.Drives.Add(drive.Label);
                        foreach (var pair in values)
                        {
                            var name = pair.Key.Trim();
                            if (name.StartsWith("r", StringComparison.OrdinalIgnoreCase))
                            {
                                problems.Add($"{name}: r parameters are read-only (display values).");
                                continue;
                            }

                            var parameter = FindDriveParameter(drive.Objects, name);
                            if (parameter == null)
                            {
                                problems.Add($"{drive.Label}: no parameter '{name}'.");
                                continue;
                            }

                            var old = Try(() => parameter.Value);
                            if (!TryConvertDriveValue(parameter, old, pair.Value, out var converted, out var error))
                            {
                                problems.Add($"{drive.Label} {name}: {error}");
                                continue;
                            }

                            var oldText = FormatDriveValue(old);
                            var newText = FormatDriveValue(converted);
                            plan.Add((parameter, old, converted!, new DriveParameterChange
                            {
                                Drive = drive.Label,
                                Name = Try(() => parameter.Name) ?? name,
                                OldValue = oldText,
                                NewValue = newText,
                                NewText = EnumLabel(parameter, newText),
                                Changed = !string.Equals(oldText, newText, StringComparison.Ordinal)
                            }));
                        }
                    }

                    if (problems.Count > 0)
                    {
                        var shown = problems.Distinct().Take(15).ToList();
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            $"Nothing changed; {problems.Count} problem(s): {string.Join(" ", shown)}{(problems.Count > shown.Count ? " ..." : string.Empty)}");
                    }

                    result.Changes.AddRange(plan.Select(p => p.Change));
                    var toWrite = plan.Where(p => p.Change.Changed).ToList();
                    if (toWrite.Count == 0)
                    {
                        return result;
                    }

                    // 2. Old values to the backup folder.
                    result.Backup = WriteBackup(nameof(SetDriveParameters), drives.Count == 1 ? drives[0].Label : $"{drives.Count}_drives", true, file =>
                    {
                        var text = new StringBuilder("drive\tparameter\told value\tnew value\r\n");
                        foreach (var item in toWrite)
                        {
                            text.Append(item.Change.Drive).Append('\t').Append(item.Change.Name).Append('\t')
                                .Append(item.Change.OldValue).Append('\t').Append(item.Change.NewValue).Append("\r\n");
                        }

                        File.WriteAllText(file.FullName, text.ToString(), new UTF8Encoding(true));
                    }, "tsv");

                    // 3. Write; on a refusal put back what was written.
                    var written = new List<(DriveParameter Parameter, object? Old, object New, DriveParameterChange Change)>();
                    foreach (var item in toWrite)
                    {
                        try
                        {
                            item.Parameter.Value = item.New;
                            written.Add(item);
                        }
                        catch (Exception ex)
                        {
                            var restoreErrors = 0;
                            foreach (var done in Enumerable.Reverse(written))
                            {
                                try
                                {
                                    done.Parameter.Value = done.Old;
                                }
                                catch (Exception)
                                {
                                    restoreErrors++;
                                }
                            }

                            throw new PortalException(PortalErrorCode.InvalidParams,
                                $"TIA Portal refused {item.Change.Drive} {item.Change.Name} = {item.Change.NewValue}: {Operation.DescribeChain(ex)}. " +
                                (restoreErrors == 0
                                    ? $"The {written.Count} value(s) already written were put back; nothing changed."
                                    : $"{restoreErrors} of {written.Count} value(s) already written could not be put back; see the backup file for the old values."), null, ex);
                        }
                    }

                    // Read back: some parameters are rounded or limited by the drive.
                    foreach (var item in written)
                    {
                        var actual = Try(() => FormatDriveValue(item.Parameter.Value));
                        if (actual != null && actual != item.Change.NewValue)
                        {
                            result.Notes.Add($"{item.Change.Drive} {item.Change.Name}: TIA keeps {actual} (asked {item.Change.NewValue}).");
                            item.Change.NewValue = actual;
                            item.Change.NewText = EnumLabel(item.Parameter, actual);
                        }
                    }

                    return result;
                },
                ("deviceRegex", deviceRegex));
        }

        private static bool TryConvertDriveValue(DriveParameter parameter, object? current, string text, out object? value, out string error)
        {
            value = null;
            error = string.Empty;
            var input = (text ?? string.Empty).Trim();

            // Enum label, e.g. "Encoder 1" for a coded value.
            var labels = EnumLabels(parameter);
            if (labels.Count > 0 && !double.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                var exact = labels.Where(l => string.Equals(l.Label, input, StringComparison.OrdinalIgnoreCase)).ToList();
                var matches = exact.Count > 0 ? exact : labels.Where(l => l.Label.StartsWith(input, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count != 1)
                {
                    error = $"'{text}' is not one of: {string.Join(", ", labels.Take(20).Select(l => $"{l.Key} = {l.Label}"))}{(labels.Count > 20 ? ", ..." : string.Empty)}.";
                    return false;
                }

                input = matches[0].Key;
            }

            if (current == null)
            {
                error = "the current value is not readable, so the type is unknown.";
                return false;
            }

            try
            {
                switch (current)
                {
                    case bool _:
                        value = input == "1" || input.Equals("true", StringComparison.OrdinalIgnoreCase) ? true
                            : input == "0" || input.Equals("false", StringComparison.OrdinalIgnoreCase) ? (object)false
                            : throw new FormatException("give true/false or 1/0");
                        break;
                    case string _:
                        value = input;
                        break;
                    default:
                        value = Convert.ChangeType(double.Parse(input, NumberStyles.Float, CultureInfo.InvariantCulture), current.GetType(), CultureInfo.InvariantCulture);
                        if (current is IConvertible && !(current is float) && !(current is double) && !(current is decimal) &&
                            Convert.ToDouble(value, CultureInfo.InvariantCulture) != double.Parse(input, NumberStyles.Float, CultureInfo.InvariantCulture))
                        {
                            throw new FormatException("this parameter takes whole numbers");
                        }

                        break;
                }
            }
            catch (Exception ex) when (ex is FormatException || ex is OverflowException || ex is InvalidCastException)
            {
                error = $"'{text}' does not fit the type {current.GetType().Name}: {ex.Message}.";
                return false;
            }

            if (!(value is bool) && !(value is string))
            {
                var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                var min = Try(() => ToDouble(parameter.MinValue));
                var max = Try(() => ToDouble(parameter.MaxValue));
                if ((min != null && number < min) || (max != null && number > max))
                {
                    error = $"{FormatDriveValue(value)} is outside {FormatDriveValue(parameter.MinValue)} .. {FormatDriveValue(parameter.MaxValue)}.";
                    return false;
                }
            }

            return true;

            static double? ToDouble(object? v) => v is IConvertible && !(v is string) && !(v is bool) ? Convert.ToDouble(v, CultureInfo.InvariantCulture) : (double?)null;
        }

        private static List<(string Key, string Label)> EnumLabels(DriveParameter parameter)
        {
            var list = new List<(string Key, string Label)>();
            try
            {
                if (parameter.EnumValueList is IEnumerable items)
                {
                    foreach (var item in items)
                    {
                        if (item == null)
                        {
                            continue;
                        }

                        var type = item.GetType();
                        var key = FormatDriveValue(type.GetProperty("Key")?.GetValue(item));
                        var label = type.GetProperty("Value")?.GetValue(item)?.ToString();
                        if (key != null && !string.IsNullOrEmpty(label))
                        {
                            list.Add((key, label!));
                        }
                    }
                }
            }
            catch (Exception)
            {
                // No labels.
            }

            return list;
        }
    }
}
