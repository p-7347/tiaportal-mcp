using Siemens.Engineering;
using Siemens.Engineering.Cax;
using Siemens.Engineering.HW;
using Siemens.Engineering.HW.Features;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using Siemens.Engineering.SW.WatchAndForceTables;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Backups for the delete and replace tools that had none (audit 2027-01-01): block and
        // type groups, tag tables (also before a tag or user constant is changed or deleted),
        // watch tables, and devices. Same place and naming as Portal.Backup.cs:
        //   <backup root>/<yyyyMMdd>/<HHmmss_fff>_<tool>_<path>.xml        one object
        //   <backup root>/<yyyyMMdd>/<HHmmss_fff>_<tool>_<path>/...         a group, one file per object
        // Tag tables, watch tables and blocks/types come back with the matching import tools
        // (ImportXmlTagTable, ImportWatchTable, ImportXmlBlock/ImportXmlType); devices are saved as
        // CAx (.aml, hardware only) for ImportCax.
        //
        // Like the existing backups, a backup that cannot be written never stops the change: the
        // reply carries a warning instead. Nothing is written when there is nothing to back up.
        //
        // Callers: the Delete*/Update*/Import* tools in McpServer.Tags.cs, McpServer.Blocks.cs,
        // McpServer.Types.cs and McpServer.DeviceWrite.cs. Affected API: additive only.

        /// <summary>At most this many skipped objects are named in a group backup warning.</summary>
        private const int BackupWarningNames = 10;

        private sealed class BackupItem
        {
            public string RelativePath { get; set; } = string.Empty;
            public bool Consistent { get; set; } = true;
            public Action<FileInfo> Export { get; set; } = _ => { };
            public string Extension { get; set; } = "xml";
        }

        public BackupResult BackupBlockGroup(string softwarePath, string groupPath, string toolName)
        {
            return SafeBackup(() =>
            {
                var group = GetPlcBlockGroupByPath(softwarePath, groupPath);
                if (group == null)
                {
                    return new BackupResult();
                }

                var items = new List<BackupItem>();
                CollectBlocks(group, string.Empty, items);
                return WriteBackupSet(toolName, groupPath, items);
            });
        }

        public BackupResult BackupTypeGroup(string softwarePath, string groupPath, string toolName)
        {
            return SafeBackup(() =>
            {
                var group = GetPlcTypeGroupByPath(softwarePath, groupPath);
                if (group == null)
                {
                    return new BackupResult();
                }

                var items = new List<BackupItem>();
                CollectTypes(group, string.Empty, items);
                return WriteBackupSet(toolName, groupPath, items);
            });
        }

        /// <summary>The whole tag table: tags and user constants.</summary>
        public BackupResult BackupTagTable(string softwarePath, string tagTablePath, string toolName)
        {
            return SafeBackup(() =>
            {
                var table = GetTagTable(softwarePath, tagTablePath);
                return table == null
                    ? new BackupResult()
                    : WriteBackup(toolName, tagTablePath, true, file => table.Export(file, ExportOptions.None));
            });
        }

        /// <summary>The tag table that holds the tag 'TagGroup1/Table1/Tag_1'.</summary>
        public BackupResult BackupTagTableOfTag(string softwarePath, string tagPath, string toolName)
        {
            var normalized = (tagPath ?? string.Empty).Trim().Trim('/');
            var slash = normalized.LastIndexOf('/');
            return slash <= 0
                ? new BackupResult()
                : BackupTagTable(softwarePath, normalized.Substring(0, slash), toolName);
        }

        public BackupResult BackupTagTableGroup(string softwarePath, string groupPath, string toolName)
        {
            return SafeBackup(() =>
            {
                var group = GetTagTableGroupByPath(softwarePath, groupPath);
                if (group == null)
                {
                    return new BackupResult();
                }

                var items = new List<BackupItem>();
                CollectTagTables(group, string.Empty, items);
                return WriteBackupSet(toolName, groupPath, items);
            });
        }

        /// <summary>The tag table of the same name in the target group that an import would replace.</summary>
        public BackupResult BackupTagTableReplacedByImport(string softwarePath, string groupPath, string importPath, bool overwrite, string toolName)
        {
            if (!overwrite)
            {
                return new BackupResult();
            }

            var name = ReadSimaticMlName(importPath, "SW.Tags.PlcTagTable");
            if (name == null)
            {
                return new BackupResult();
            }

            return SafeBackup(() =>
            {
                var table = GetTagTableGroupByPath(softwarePath, groupPath)?.TagTables.Find(name);
                return table == null
                    ? new BackupResult()
                    : WriteBackup(toolName, GetTagTablePath(table), true, file => table.Export(file, ExportOptions.None));
            });
        }

        public BackupResult BackupWatchTable(string softwarePath, string watchTablePath, string toolName)
        {
            return SafeBackup(() =>
            {
                var table = GetWatchTable(softwarePath, watchTablePath);
                return table == null
                    ? new BackupResult()
                    : WriteBackup(toolName, watchTablePath, true, file => table.Export(file, ExportOptions.None));
            });
        }

        /// <summary>Watch tables and force tables of the group, as the group delete removes both.</summary>
        public BackupResult BackupWatchTableGroup(string softwarePath, string groupPath, string toolName)
        {
            return SafeBackup(() =>
            {
                var group = GetWatchTableGroupByPath(softwarePath, groupPath);
                if (group == null)
                {
                    return new BackupResult();
                }

                var items = new List<BackupItem>();
                CollectWatchTables(group, string.Empty, items);
                return WriteBackupSet(toolName, groupPath, items);
            });
        }

        /// <summary>The watch table of the same name in the target group that an import would replace.</summary>
        public BackupResult BackupWatchTableReplacedByImport(string softwarePath, string groupPath, string importPath, bool overwrite, string toolName)
        {
            if (!overwrite)
            {
                return new BackupResult();
            }

            var name = ReadSimaticMlName(importPath, "SW.WatchAndForceTables.PlcWatchTable");
            if (name == null)
            {
                return new BackupResult();
            }

            return SafeBackup(() =>
            {
                var table = GetWatchTableGroupByPath(softwarePath, groupPath)?.WatchTables.Find(name);
                return table == null
                    ? new BackupResult()
                    : WriteBackup(toolName, GetWatchTablePath(table), true, file => table.Export(file, ExportOptions.None));
            });
        }

        /// <summary>
        /// CAx (AutomationML) export of one device: hardware configuration only. The PLC program of
        /// a PLC station is not in it; back that up with the export tools first.
        /// </summary>
        public BackupResult BackupDevice(string devicePath, string toolName)
        {
            return SafeBackup(() =>
            {
                var device = GetDevice(devicePath);
                if (device == null)
                {
                    return new BackupResult();
                }

                var cax = RequireCaxProvider();
                if (cax == null)
                {
                    return new BackupResult { Warning = $"No backup of '{devicePath}': CAx export is not available for this project or session." };
                }

                var result = WriteBackup(toolName, devicePath, true, file => ExportDeviceCax(cax, device, file), "aml");
                return AddPlcProgramNote(result, device);
            });
        }

        /// <summary>CAx export of every device in the group and its subgroups, one .aml per device.</summary>
        public BackupResult BackupDeviceGroup(string groupPath, string toolName)
        {
            return SafeBackup(() =>
            {
                var group = GetDeviceUserGroupByPath(groupPath);
                if (group == null)
                {
                    return new BackupResult();
                }

                var cax = RequireCaxProvider();
                if (cax == null)
                {
                    return new BackupResult { Warning = $"No backup of '{groupPath}': CAx export is not available for this project or session." };
                }

                var items = new List<BackupItem>();
                var devices = new List<Device>();
                CollectDevices(group, string.Empty, cax, items, devices);
                var result = WriteBackupSet(toolName, groupPath, items);
                var plcs = devices.Where(d => SafeHasPlcSoftware(d)).Select(d => d.Name).ToList();
                if (plcs.Count > 0)
                {
                    var note = $"{plcs.Count} device(s) hold a PLC program ({string.Join(", ", plcs.Take(BackupWarningNames))}): the CAx backup has their hardware only, not blocks, tags or types.";
                    result.Warning = string.IsNullOrEmpty(result.Warning) ? note : result.Warning + " " + note;
                }

                return result;
            });
        }

        /// <summary>
        /// Blocks an import from source documents would replace: the existing block named like each
        /// selected document set (one set = 'fileNameWithoutExtension', several = every '*.s7dcl'
        /// in the folder whose name matches 'regexName', case-insensitive). Nothing when none exists.
        /// </summary>
        public BackupResult BackupBlocksReplacedByDocuments(string softwarePath, string importPath, string? fileNameWithoutExtension, string regexName, string toolName)
        {
            return SafeBackup(() =>
            {
                var items = new List<BackupItem>();
                foreach (var name in DocumentSetNames(importPath, fileNameWithoutExtension, regexName, "*.s7dcl"))
                {
                    var block = FindBlockByName(softwarePath, name);
                    if (block != null)
                    {
                        var b = block;
                        items.Add(new BackupItem { RelativePath = GetBlockPath(b), Consistent = b.IsConsistent, Export = file => b.Export(file, ExportOptions.None) });
                    }
                }

                return WriteBackupSet(toolName, fileNameWithoutExtension ?? "documents", items);
            });
        }

        /// <summary>PLC data types an import from source documents would replace; see BackupBlocksReplacedByDocuments.</summary>
        public BackupResult BackupTypesReplacedByDocuments(string softwarePath, string importPath, string? fileNameWithoutExtension, string regexName, string toolName)
        {
            return SafeBackup(() =>
            {
                var items = new List<BackupItem>();
                foreach (var name in DocumentSetNames(importPath, fileNameWithoutExtension, regexName, null))
                {
                    var type = FindTypeByName(softwarePath, name);
                    if (type != null)
                    {
                        var t = type;
                        items.Add(new BackupItem { RelativePath = GetTypePath(t), Consistent = t.IsConsistent, Export = file => t.Export(file, ExportOptions.None) });
                    }
                }

                return WriteBackupSet(toolName, fileNameWithoutExtension ?? "documents", items);
            });
        }

        private static IEnumerable<string> DocumentSetNames(string importPath, string? single, string regexName, string? pattern)
        {
            if (!string.IsNullOrWhiteSpace(single))
            {
                return new[] { single! };
            }

            if (!Directory.Exists(importPath))
            {
                return Enumerable.Empty<string>();
            }

            var names = pattern == null
                ? FindDocumentBaseNames(importPath)
                : Directory.GetFiles(importPath, pattern, SearchOption.TopDirectoryOnly).Select(f => System.IO.Path.GetFileNameWithoutExtension(f)).ToList();

            return names.Where(n => string.IsNullOrEmpty(regexName) || MatchesRegex(n, regexName)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        #region collectors

        private void CollectBlocks(PlcBlockGroup group, string prefix, List<BackupItem> items)
        {
            foreach (var block in group.Blocks)
            {
                var b = block;
                items.Add(new BackupItem
                {
                    RelativePath = prefix + b.Name,
                    Consistent = b.IsConsistent,
                    Export = file => b.Export(file, ExportOptions.None)
                });
            }

            foreach (var sub in group.Groups)
            {
                CollectBlocks(sub, prefix + sub.Name + "/", items);
            }
        }

        private void CollectTypes(PlcTypeGroup group, string prefix, List<BackupItem> items)
        {
            foreach (var type in group.Types)
            {
                var t = type;
                items.Add(new BackupItem
                {
                    RelativePath = prefix + t.Name,
                    Consistent = t.IsConsistent,
                    Export = file => t.Export(file, ExportOptions.None)
                });
            }

            foreach (var sub in group.Groups)
            {
                CollectTypes(sub, prefix + sub.Name + "/", items);
            }
        }

        private static void CollectTagTables(PlcTagTableGroup group, string prefix, List<BackupItem> items)
        {
            foreach (var table in group.TagTables)
            {
                var t = table;
                items.Add(new BackupItem { RelativePath = prefix + t.Name, Export = file => t.Export(file, ExportOptions.None) });
            }

            foreach (var sub in group.Groups)
            {
                CollectTagTables(sub, prefix + sub.Name + "/", items);
            }
        }

        private static void CollectWatchTables(PlcWatchAndForceTableGroup group, string prefix, List<BackupItem> items)
        {
            foreach (var table in group.WatchTables)
            {
                var t = table;
                items.Add(new BackupItem { RelativePath = prefix + t.Name, Export = file => t.Export(file, ExportOptions.None) });
            }

            foreach (var table in group.ForceTables)
            {
                var t = table;
                items.Add(new BackupItem { RelativePath = prefix + t.Name, Export = file => t.Export(file, ExportOptions.None) });
            }

            foreach (var sub in group.Groups)
            {
                CollectWatchTables(sub, prefix + sub.Name + "/", items);
            }
        }

        private static void CollectDevices(DeviceUserGroup group, string prefix, CaxProvider cax, List<BackupItem> items, List<Device> devices)
        {
            foreach (var device in group.Devices)
            {
                var d = device;
                devices.Add(d);
                items.Add(new BackupItem { RelativePath = prefix + d.Name, Export = file => ExportDeviceCax(cax, d, file), Extension = "aml" });
            }

            foreach (var sub in group.Groups)
            {
                CollectDevices(sub, prefix + sub.Name + "/", cax, items, devices);
            }
        }

        #endregion

        #region writing

        /// <summary>Any failure while locating or writing a backup becomes a warning; the change itself goes on.</summary>
        private static BackupResult SafeBackup(Func<BackupResult> backup)
        {
            try
            {
                return backup();
            }
            catch (Exception ex)
            {
                return new BackupResult { Warning = $"No backup written: {Operation.DescribeChain(ex)}" };
            }
        }

        /// <summary>One folder, one file per object below it (subgroups as subfolders). Nothing when the set is empty.</summary>
        private static BackupResult WriteBackupSet(string toolName, string objectPath, List<BackupItem> items)
        {
            if (items.Count == 0)
            {
                return new BackupResult();
            }

            var now = DateTime.Now;
            var directory = System.IO.Path.Combine(ResolveBackupRoot(), now.ToString("yyyyMMdd"),
                $"{now:HHmmss_fff}_{toolName}_{FileNames.Safe(objectPath.Replace('/', '_'))}");
            Directory.CreateDirectory(directory);

            var skipped = new List<string>();
            var written = 0;

            foreach (var item in items)
            {
                if (!item.Consistent)
                {
                    skipped.Add($"{item.RelativePath} (inconsistent)");
                    continue;
                }

                try
                {
                    var file = System.IO.Path.Combine(directory, FileNames.SafeRelative(item.RelativePath) + "." + item.Extension);
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                    item.Export(new FileInfo(file));
                    written++;
                }
                catch (Exception ex)
                {
                    skipped.Add($"{item.RelativePath} ({Operation.DescribeChain(ex)})");
                }
            }

            var result = new BackupResult { Path = written > 0 ? directory : null };
            if (skipped.Count > 0)
            {
                var names = string.Join("; ", skipped.Take(BackupWarningNames)) +
                            (skipped.Count > BackupWarningNames ? $"; and {skipped.Count - BackupWarningNames} more" : string.Empty);
                result.Warning = $"{skipped.Count} of {items.Count} object(s) of '{objectPath}' not backed up: {names}. " +
                                 "TIA Portal does not export inconsistent objects; compile them first if their old state matters.";
            }

            return result;
        }

        private CaxProvider? RequireCaxProvider() => IsProjectNull() ? null : _project!.GetService<CaxProvider>();

        private static void ExportDeviceCax(CaxProvider cax, Device device, FileInfo file)
        {
            var result = cax.Export(device, file);
            if (result != null && result.ErrorCount > 0)
            {
                throw new InvalidOperationException($"CAx export reported {result.ErrorCount} error(s)");
            }
        }

        /// <summary>Adds a note when the device holds PLC software, which a CAx export does not contain.</summary>
        private static BackupResult AddPlcProgramNote(BackupResult result, Device device)
        {
            if (!SafeHasPlcSoftware(device))
            {
                return result;
            }

            var note = $"'{device.Name}' holds a PLC program: the CAx backup has the hardware only, not its blocks, tags or types.";
            result.Warning = string.IsNullOrEmpty(result.Warning) ? note : result.Warning + " " + note;
            return result;
        }

        private static bool SafeHasPlcSoftware(Device device)
        {
            try
            {
                return device.DeviceItems.Any(HasPlcSoftware);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool HasPlcSoftware(DeviceItem item)
        {
            if (item.GetService<SoftwareContainer>()?.Software is PlcSoftware)
            {
                return true;
            }

            return item.DeviceItems.Any(HasPlcSoftware);
        }

        #endregion
    }
}
