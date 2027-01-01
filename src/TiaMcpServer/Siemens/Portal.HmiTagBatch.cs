using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.HmiTags;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // HMI tags in bulk: CreateHmiTags makes many WinCC Unified tags in one tag table in one
        // call (e.g. a few hundred tags linked to the members of a PLC DB), and UpdateHmiTags
        // relinks existing tags to another PLC tag or connection, or changes their data type,
        // without deleting them, so screen and alarm bindings to the tag names stay intact.
        //
        // Both check every entry first and change nothing when one is wrong; the tool call runs in
        // one transaction, so a failure while writing undoes the tags written before it.
        // UpdateHmiTags saves the previous values as a .json backup.

        public sealed class HmiTagSpec
        {
            public string Name { get; set; } = string.Empty;
            public string? DataType { get; set; }
            public string? Connection { get; set; }
            public string? PlcTag { get; set; }
            public string? AcquisitionMode { get; set; }
            public string? AcquisitionCycle { get; set; }
            public string? Persistent { get; set; }
            public string? Comment { get; set; }
            public string? LinearScaling { get; set; }
            public string? PlcStartValue { get; set; }
            public string? PlcEndValue { get; set; }
            public string? HmiStartValue { get; set; }
            public string? HmiEndValue { get; set; }
            public string? InitialValue { get; set; }
            public string? MinValue { get; set; }
            public string? MaxValue { get; set; }
            public string? SubstituteValueUsage { get; set; }
            public string? SubstituteValue { get; set; }

            /// <summary>Culture of the comment to write, e.g. 'en-US'; empty = en-US or else the first project language.</summary>
            public string? CommentLanguage { get; set; }
        }

        public sealed class HmiTagState
        {
            public string Name { get; set; } = string.Empty;
            public string? DataType { get; set; }
            public string? Connection { get; set; }
            public string? PlcTag { get; set; }
            public string? AcquisitionMode { get; set; }
            public string? AcquisitionCycle { get; set; }
            public string? Persistent { get; set; }
            public string? Comment { get; set; }
            public string? LinearScaling { get; set; }
            public string? PlcStartValue { get; set; }
            public string? PlcEndValue { get; set; }
            public string? HmiStartValue { get; set; }
            public string? HmiEndValue { get; set; }
            public string? InitialValue { get; set; }
            public string? MinValue { get; set; }
            public string? MaxValue { get; set; }
            public string? SubstituteValueUsage { get; set; }
            public string? SubstituteValue { get; set; }

            /// <summary>Backups of deleted tags: the table the tag was in.</summary>
            public string? TagTable { get; set; }
        }

        public sealed class HmiTagUpdate
        {
            public string Name { get; set; } = string.Empty;
            public HmiTagState? Before { get; set; }
            public HmiTagState? After { get; set; }
        }

        public sealed class HmiTagBatchResult
        {
            public List<HmiTagState> Created { get; set; } = new List<HmiTagState>();
            public List<string> Skipped { get; set; } = new List<string>();
            public List<HmiTagUpdate> Updated { get; set; } = new List<HmiTagUpdate>();
            public string? Backup { get; set; }
            public string? BackupWarning { get; set; }

            /// <summary>Values that were not written, with the reason (e.g. a disabled field).</summary>
            public List<string> Notes { get; set; } = new List<string>();
        }

        private const int MaxListedProblems = 20;

        /// <param name="defaultConnection">Connection for entries that give a plcTag but no connection.</param>
        /// <param name="skipExisting">Report tags whose name already exists as skipped instead of refusing the batch.</param>
        public HmiTagBatchResult CreateHmiTags(string softwarePath, string tagTablePath, IReadOnlyList<HmiTagSpec> tags,
            string defaultConnection = "", bool skipExisting = false)
        {
            return Operation.Run(_logger, nameof(CreateHmiTags), PortalErrorCode.CreateFailed,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);

                    var table = GetHmiTagTable(softwarePath, tagTablePath)
                        ?? throw new PortalException(PortalErrorCode.NotFound,
                            $"HMI tag table not found at '{tagTablePath}'. Use 'GetHmiTagTables' to list them.");

                    if (tags.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "No tags given.");
                    }

                    var result = new HmiTagBatchResult();
                    var problems = new List<string>();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var toCreate = new List<HmiTagSpec>();

                    for (var i = 0; i < tags.Count; i++)
                    {
                        var spec = tags[i];
                        var name = (spec.Name ?? string.Empty).Trim();
                        var connection = string.IsNullOrWhiteSpace(spec.Connection) ? defaultConnection?.Trim() : spec.Connection!.Trim();
                        var plcTag = spec.PlcTag?.Trim();

                        if (name.Length == 0)
                        {
                            problems.Add($"entry {i + 1}: no name");
                            continue;
                        }

                        if (!seen.Add(name))
                        {
                            problems.Add($"'{name}': given twice");
                            continue;
                        }

                        try
                        {
                            EnsureValidName(name);
                        }
                        catch (PortalException ex)
                        {
                            problems.Add($"'{name}': {ex.Message}");
                            continue;
                        }

                        if (!string.IsNullOrEmpty(plcTag) && string.IsNullOrEmpty(connection))
                        {
                            problems.Add($"'{name}': plcTag without a connection (give 'connection' for the entry or the call)");
                            continue;
                        }

                        if (ExtraProblems(name, spec, problems))
                        {
                            continue;
                        }

                        if (hmi.Tags.Find(name) != null)
                        {
                            if (skipExisting) result.Skipped.Add(name);
                            else problems.Add($"'{name}': already exists");
                            continue;
                        }

                        spec.Name = name;
                        spec.DataType = spec.DataType?.Trim();
                        spec.Connection = string.IsNullOrEmpty(plcTag) ? null : connection;
                        spec.PlcTag = plcTag;
                        toCreate.Add(spec);
                    }

                    ThrowIfProblems(problems, "Nothing was created");

                    foreach (var spec in toCreate)
                    {
                        var tag = table.Tags.Create(spec.Name);

                        // Connection before PlcTag: the PLC tag is resolved against the connection.
                        if (!string.IsNullOrEmpty(spec.Connection)) tag.Connection = spec.Connection;
                        if (!string.IsNullOrEmpty(spec.PlcTag)) tag.PlcTag = spec.PlcTag;
                        SetHmiTagDataType(tag, spec.DataType, result.Notes);
                        var written = ApplyHmiTagExtras(tag, spec, result.Notes);

                        result.Created.Add(DescribeHmiTagState(tag, written, spec.CommentLanguage));
                    }

                    return result;
                },
                ("softwarePath", softwarePath), ("tagTablePath", tagTablePath), ("count", tags.Count.ToString()));
        }

        /// <summary>
        /// Changes the connection, PLC tag or data type of existing HMI tags; an empty field keeps
        /// its value. The tags keep their names, so everything bound to them keeps working.
        /// </summary>
        public HmiTagBatchResult UpdateHmiTags(string softwarePath, IReadOnlyList<HmiTagSpec> tags, string toolName)
        {
            return Operation.Run(_logger, nameof(UpdateHmiTags), PortalErrorCode.InvalidState,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);

                    if (tags.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "No tags given.");
                    }

                    var problems = new List<string>();
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var found = new List<(HmiTag Tag, HmiTagSpec Spec)>();

                    foreach (var spec in tags)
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

                        if (string.IsNullOrWhiteSpace(spec.Connection) && string.IsNullOrWhiteSpace(spec.PlcTag) && string.IsNullOrWhiteSpace(spec.DataType)
                            && SpecExtras(spec).Count == 0)
                        {
                            problems.Add($"'{name}': nothing to change (give connection, plcTag, dataType or another tag property)");
                            continue;
                        }

                        if (ExtraProblems(name, spec, problems))
                        {
                            continue;
                        }

                        var tag = hmi.Tags.Find(name);
                        if (tag == null)
                        {
                            problems.Add($"'{name}': no such HMI tag");
                            continue;
                        }

                        if (!string.IsNullOrWhiteSpace(spec.PlcTag) && string.IsNullOrWhiteSpace(spec.Connection) && IsInternalHmiTag(tag))
                        {
                            problems.Add($"'{name}': is an internal tag; give 'connection' with 'plcTag'");
                            continue;
                        }

                        found.Add((tag, spec));
                    }

                    ThrowIfProblems(problems, "Nothing was changed");

                    var result = new HmiTagBatchResult();
                    // The response shows the fields asked for; the backup keeps every field so it can be given back.
                    var before = found.Select(f => DescribeHmiTagState(f.Tag, SpecExtras(f.Spec).Select(e => e.Key), f.Spec.CommentLanguage)).ToList();
                    var full = found.Select(f => DescribeHmiTagState(f.Tag, AllHmiTagExtras, f.Spec.CommentLanguage)).ToList();

                    var json = JsonSerializer.Serialize(new { softwarePath, tags = full }, HmiTagBackupJson);
                    var backup = WriteBackup(toolName, found.Count == 1 ? $"HMI tag {found[0].Tag.Name}" : $"{found.Count} HMI tags",
                        true, file => System.IO.File.WriteAllText(file.FullName, json), "json");
                    result.Backup = backup.Path;
                    result.BackupWarning = backup.Warning;

                    for (var i = 0; i < found.Count; i++)
                    {
                        var (tag, spec) = found[i];

                        if (!string.IsNullOrWhiteSpace(spec.Connection)) tag.Connection = spec.Connection!.Trim();
                        if (!string.IsNullOrWhiteSpace(spec.PlcTag)) tag.PlcTag = spec.PlcTag!.Trim();
                        SetHmiTagDataType(tag, spec.DataType, result.Notes);
                        ApplyHmiTagExtras(tag, spec, result.Notes);

                        result.Updated.Add(new HmiTagUpdate
                        {
                            Name = tag.Name,
                            Before = before[i],
                            After = DescribeHmiTagState(tag, SpecExtras(spec).Select(e => e.Key), spec.CommentLanguage)
                        });
                    }

                    return result;
                },
                ("softwarePath", softwarePath), ("count", tags.Count.ToString()));
        }

        /// <summary>
        /// Deletes HMI tags by name and/or regular expression. Every name is checked first; the
        /// deleted tags are saved as a .json backup in the 'tags' format of CreateHmiTags (plus
        /// each tag's table), so they can be created again.
        /// </summary>
        public HmiTagBatchResult DeleteHmiTags(string softwarePath, IReadOnlyList<string> names, string regexName, string toolName)
        {
            return Operation.Run(_logger, nameof(DeleteHmiTags), PortalErrorCode.DeleteFailed,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    var regex = string.IsNullOrWhiteSpace(regexName) ? null : new System.Text.RegularExpressions.Regex(regexName);

                    if (names.Count == 0 && regex == null)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "Name the tags to delete, or give a regular expression over their names.");
                    }

                    var problems = new List<string>();
                    var found = new List<HmiTag>();

                    foreach (var name in names.Select(n => n.Trim()).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var tag = hmi.Tags.Find(name);
                        if (tag == null)
                        {
                            problems.Add($"'{name}': no such HMI tag");
                        }
                        else
                        {
                            found.Add(tag);
                        }
                    }

                    if (regex != null)
                    {
                        found.AddRange(hmi.Tags.Where(t => regex.IsMatch(t.Name) && !found.Contains(t)));
                    }

                    ThrowIfProblems(problems, "Nothing was deleted");

                    if (found.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.NotFound, $"No HMI tag matches '{regexName}'.");
                    }

                    var result = new HmiTagBatchResult();
                    var before = found.Select(t =>
                    {
                        var state = DescribeHmiTagState(t, AllHmiTagExtras);
                        state.TagTable = t.Parent is HmiTagTable table ? HmiTagTablePath(table) : null;
                        return state;
                    }).ToList();

                    var json = JsonSerializer.Serialize(new { softwarePath, tags = before }, HmiTagBackupJson);
                    var backup = WriteBackup(toolName, found.Count == 1 ? $"HMI tag {found[0].Name}" : $"{found.Count} HMI tags",
                        true, file => System.IO.File.WriteAllText(file.FullName, json), "json");
                    result.Backup = backup.Path;
                    result.BackupWarning = backup.Warning;

                    foreach (var tag in found)
                    {
                        result.Created.Add(DescribeHmiTagState(tag));
                        tag.Delete();
                    }

                    return result;
                },
                ("softwarePath", softwarePath), ("regexName", regexName));
        }

        /// <summary>An internal tag has no connection; TIA reports it as '&lt;Internal tag&gt;'.</summary>
        private static bool IsInternalHmiTag(HmiTag tag) =>
            string.IsNullOrEmpty(tag.Connection) || tag.Connection.StartsWith("<", StringComparison.Ordinal);

        /// <param name="extras">Extra fields to read as well (simple tags only), e.g. the ones a call changes.</param>
        private static HmiTagState DescribeHmiTagState(HmiTag tag, IEnumerable<string>? extras = null, string? commentLanguage = null)
        {
            var state = new HmiTagState
            {
                Name = tag.Name,
                DataType = tag.DataType,
                Connection = IsInternalHmiTag(tag) ? null : tag.Connection,
                PlcTag = string.IsNullOrEmpty(tag.PlcTag) ? null : tag.PlcTag
            };

            if (extras != null && tag.TagType == HmiTagType.Simple)
            {
                foreach (var key in extras)
                {
                    SetExtraOf(state, key, ReadHmiTagExtra(tag, key, commentLanguage));
                }
            }

            return state;
        }

        /// <summary>Adds the problems of a spec's extra fields; true when there was one.</summary>
        private static bool ExtraProblems(string name, HmiTagSpec spec, List<string> problems)
        {
            var found = SpecExtras(spec)
                .Select(e => ValidateHmiTagExtra(e.Key, e.Value))
                .Where(p => p != null)
                .Select(p => $"'{name}': {p}")
                .ToList();

            problems.AddRange(found);
            return found.Count > 0;
        }

        private static void ThrowIfProblems(List<string> problems, string outcome)
        {
            if (problems.Count == 0)
            {
                return;
            }

            var listed = string.Join("; ", problems.Take(MaxListedProblems));
            var more = problems.Count > MaxListedProblems ? $" (and {problems.Count - MaxListedProblems} more)" : string.Empty;
            throw new PortalException(PortalErrorCode.InvalidParams, $"{outcome}: {problems.Count} entr{(problems.Count == 1 ? "y has a problem" : "ies have problems")}: {listed}{more}.");
        }
    }
}
