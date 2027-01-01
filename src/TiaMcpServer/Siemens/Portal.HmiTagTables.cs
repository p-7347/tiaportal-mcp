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
        // WinCC Unified tag tables and tag table groups: create and delete. A table must exist
        // before tags can go into it ('CreateHmiTags' takes its path), and TIA Portal's own Excel
        // import cannot make one. Openness V20 has no move for tables or tags between tables.
        //
        // Delete refuses a table or group that still holds tags unless the caller says so, and
        // then saves those tags first as a .json backup in the format 'CreateHmiTags' reads back
        // (each entry also names its table).

        public sealed class HmiTagTableChange
        {
            public string Path { get; set; } = string.Empty;
            public int Tags { get; set; }
            public int Tables { get; set; }
            public string? Backup { get; set; }
            public string? BackupWarning { get; set; }
        }

        /// <summary>Path of a tag table below the HMI software: group names and table name joined by '/'.</summary>
        public static string HmiTagTablePath(HmiTagTable table)
        {
            var parts = new List<string> { table.Name };
            var parent = table.Parent;
            while (parent is HmiTagTableGroup group)
            {
                parts.Insert(0, group.Name);
                parent = group.Parent;
            }

            return string.Join("/", parts);
        }

        public HmiTagTableChange CreateHmiTagTable(string softwarePath, string groupPath, string name)
        {
            return Operation.Run(_logger, nameof(CreateHmiTagTable), PortalErrorCode.CreateFailed,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    name = (name ?? string.Empty).Trim();
                    if (name.Length == 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "Give the name of the new tag table.");
                    }

                    var existing = AllHmiTagTables(hmi).FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (existing != null)
                    {
                        // Table names are unique in the whole HMI software, groups included.
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            $"An HMI tag table named '{name}' already exists at '{HmiTagTablePath(existing)}'.");
                    }

                    HmiTagTableComposition tables;
                    if (string.IsNullOrWhiteSpace(groupPath))
                    {
                        tables = hmi.TagTables;
                    }
                    else
                    {
                        tables = (FindHmiTagTableGroup(hmi, groupPath)
                            ?? throw new PortalException(PortalErrorCode.NotFound,
                                $"HMI tag table group '{groupPath}' not found. Create it with 'CreateHmiTagTableGroup' or list tables with 'GetHmiTagTables'.")).TagTables;
                    }

                    var table = tables.Create(name);
                    return new HmiTagTableChange { Path = HmiTagTablePath(table) };
                },
                ("softwarePath", softwarePath), ("groupPath", groupPath), ("name", name));
        }

        public HmiTagTableChange DeleteHmiTagTable(string softwarePath, string tagTablePath, bool deleteTags, string toolName)
        {
            return Operation.Run(_logger, nameof(DeleteHmiTagTable), PortalErrorCode.DeleteFailed,
                () =>
                {
                    RequireHmiSoftware(softwarePath);
                    var table = GetHmiTagTable(softwarePath, tagTablePath)
                        ?? throw new PortalException(PortalErrorCode.NotFound,
                            $"HMI tag table not found at '{tagTablePath}'. Use 'GetHmiTagTables' to list them.");

                    var tags = table.Tags.ToList();
                    if (tags.Count > 0 && !deleteTags)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            $"Tag table '{HmiTagTablePath(table)}' holds {tags.Count} tag(s); nothing was deleted. " +
                            "Pass deleteTags=true to delete them with it (they are saved to a .json backup first), or move them out first.");
                    }

                    var result = new HmiTagTableChange { Path = HmiTagTablePath(table), Tags = tags.Count, Tables = 1 };
                    BackupHmiTagsOf(softwarePath, tags, toolName, $"HMI tag table {table.Name}", result);
                    table.Delete();
                    return result;
                },
                ("softwarePath", softwarePath), ("tagTablePath", tagTablePath));
        }

        public HmiTagTableChange CreateHmiTagTableGroup(string softwarePath, string parentGroupPath, string name)
        {
            return Operation.Run(_logger, nameof(CreateHmiTagTableGroup), PortalErrorCode.CreateFailed,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    name = (name ?? string.Empty).Trim();
                    EnsureValidName(name);

                    HmiTagTableGroupComposition groups;
                    if (string.IsNullOrWhiteSpace(parentGroupPath))
                    {
                        groups = hmi.TagTableGroups;
                    }
                    else
                    {
                        groups = (FindHmiTagTableGroup(hmi, parentGroupPath)
                            ?? throw new PortalException(PortalErrorCode.NotFound, $"HMI tag table group '{parentGroupPath}' not found.")).Groups;
                    }

                    if (groups.Any(g => g.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, $"The group '{name}' already exists there.");
                    }

                    var group = groups.Create(name);
                    return new HmiTagTableChange { Path = HmiTagTableGroupPath(group) };
                },
                ("softwarePath", softwarePath), ("parentGroupPath", parentGroupPath), ("name", name));
        }

        public HmiTagTableChange DeleteHmiTagTableGroup(string softwarePath, string groupPath, bool deleteContents, string toolName)
        {
            return Operation.Run(_logger, nameof(DeleteHmiTagTableGroup), PortalErrorCode.DeleteFailed,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    var group = FindHmiTagTableGroup(hmi, groupPath)
                        ?? throw new PortalException(PortalErrorCode.NotFound, $"HMI tag table group '{groupPath}' not found.");

                    var tables = TablesIn(group).ToList();
                    var tags = tables.SelectMany(t => t.Tags).ToList();
                    if ((tables.Count > 0 || group.Groups.Count > 0) && !deleteContents)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            $"Group '{groupPath}' is not empty ({tables.Count} table(s), {tags.Count} tag(s)); nothing was deleted. " +
                            "Pass deleteContents=true to delete everything in it (the tags are saved to a .json backup first).");
                    }

                    var result = new HmiTagTableChange { Path = HmiTagTableGroupPath(group), Tags = tags.Count, Tables = tables.Count };
                    BackupHmiTagsOf(softwarePath, tags, toolName, $"HMI tag group {group.Name}", result);
                    group.Delete();
                    return result;
                },
                ("softwarePath", softwarePath), ("groupPath", groupPath));
        }

        private void BackupHmiTagsOf(string softwarePath, List<HmiTag> tags, string toolName, string what, HmiTagTableChange result)
        {
            if (tags.Count == 0)
            {
                return;
            }

            var states = tags.Select(t =>
            {
                var state = DescribeHmiTagState(t, AllHmiTagExtras);
                state.TagTable = (t.Parent as HmiTagTable) is HmiTagTable table ? HmiTagTablePath(table) : null;
                return state;
            }).ToList();

            var json = JsonSerializer.Serialize(new { softwarePath, tags = states }, HmiTagBackupJson);
            var backup = WriteBackup(toolName, what, true, file => System.IO.File.WriteAllText(file.FullName, json), "json");
            result.Backup = backup.Path;
            result.BackupWarning = backup.Warning;
        }

        private static IEnumerable<HmiTagTable> AllHmiTagTables(HmiSoftware hmi) =>
            hmi.TagTables.Concat(hmi.TagTableGroups.SelectMany(TablesIn));

        private static IEnumerable<HmiTagTable> TablesIn(HmiTagTableGroup group) =>
            group.TagTables.Concat(group.Groups.SelectMany(TablesIn));

        private static HmiTagTableGroup? FindHmiTagTableGroup(HmiSoftware hmi, string groupPath)
        {
            var parts = (groupPath ?? string.Empty).Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).ToList();
            if (parts.Count == 0)
            {
                return null;
            }

            var current = hmi.TagTableGroups.FirstOrDefault(g => g.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
            for (var i = 1; i < parts.Count && current != null; i++)
            {
                current = current.Groups.FirstOrDefault(g => g.Name.Equals(parts[i], StringComparison.OrdinalIgnoreCase));
            }

            return current;
        }

        private static string HmiTagTableGroupPath(HmiTagTableGroup group)
        {
            var parts = new List<string> { group.Name };
            var parent = group.Parent;
            while (parent is HmiTagTableGroup outer)
            {
                parts.Insert(0, outer.Name);
                parent = outer.Parent;
            }

            return string.Join("/", parts);
        }
    }
}
