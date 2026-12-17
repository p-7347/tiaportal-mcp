using Siemens.Engineering.HmiUnified;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Creating, replacing and deleting WinCC Unified text lists (BACKLOG C1, text list write).
        //
        // Caller: SetHmiTextLists in McpServer.HmiAlarmWrite.cs. Affected API: additive.
        //
        // V20 has no text list entry object: entries can only be brought in with
        // HmiTextListComposition.Import, which reads the same two YAML files the export writes
        // (<name>.hmi.yml with the lists, <name>.TextLibrary.hmi.yml with their texts, one line per
        // language). The server writes those two files for the changed lists only, so the other
        // lists are not touched. Every list is first exported whole as the backup.

        public sealed class HmiTextListEntrySpec
        {
            public bool IsDefault { get; set; }
            public long? Value { get; set; }
            public long? From { get; set; }
            public long? To { get; set; }

            /// <summary>Text for every language not named in Texts.</summary>
            public string? Text { get; set; }

            /// <summary>Language (e.g. 'en-US') to text.</summary>
            public Dictionary<string, string> Texts { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        public sealed class HmiTextListSpec
        {
            public string Name { get; set; } = string.Empty;
            public bool Delete { get; set; }
            public List<HmiTextListEntrySpec> Entries { get; set; } = new List<HmiTextListEntrySpec>();
        }

        public sealed class HmiTextListChange
        {
            public string Name { get; set; } = string.Empty;

            /// <summary>Created, Replaced or Deleted.</summary>
            public string Action { get; set; } = string.Empty;

            public int? Entries { get; set; }

            /// <summary>Entries found in the list after the import, when that differs from Entries.</summary>
            public int? EntriesAfterImport { get; set; }
        }

        public sealed class HmiTextListWriteResult
        {
            public List<HmiTextListChange> Changes { get; set; } = new List<HmiTextListChange>();
            public List<string> Backups { get; set; } = new List<string>();
            public string? BackupWarning { get; set; }
            public List<string> Languages { get; set; } = new List<string>();
            public List<string> Warnings { get; set; } = new List<string>();
        }

        private const string TextListFileName = "TextLists";

        public HmiTextListWriteResult SetHmiTextLists(string softwarePath, IReadOnlyList<HmiTextListSpec> specs, bool createMissing, string toolName)
        {
            return Operation.Run(_logger, nameof(SetHmiTextLists), PortalErrorCode.InvalidParams,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    var problems = new List<string>();
                    var seen = new HashSet<string>(StringComparer.Ordinal);

                    if (specs.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "No text lists given.");
                    }

                    foreach (var spec in specs)
                    {
                        if (spec.Name.Length == 0)
                        {
                            problems.Add("an entry has no name");
                            continue;
                        }

                        if (!seen.Add(spec.Name))
                        {
                            problems.Add($"'{spec.Name}': given twice");
                            continue;
                        }

                        var exists = hmi.HmiTextLists.Find(spec.Name) != null;
                        if (spec.Delete)
                        {
                            if (!exists) problems.Add($"'{spec.Name}': no such text list to delete");
                            continue;
                        }

                        if (!exists && !createMissing)
                        {
                            problems.Add($"'{spec.Name}': no such text list (set 'createMissing' to create it)");
                        }

                        if (spec.Entries.Count == 0)
                        {
                            problems.Add($"'{spec.Name}': no entries given (give the whole list; 'delete': true removes it)");
                        }

                        if (spec.Entries.Count(e => e.IsDefault) > 1)
                        {
                            problems.Add($"'{spec.Name}': more than one default entry");
                        }

                        foreach (var entry in spec.Entries.Where(e => !e.IsDefault && e.Value == null && e.From == null))
                        {
                            problems.Add($"'{spec.Name}': an entry has neither 'value', 'from'/'to' nor 'default': true");
                        }

                        // Live 2026-12-17 (V20): the import drops a range entry without a message, written
                        // with or without 'Value'. Refused here until a range list made in TIA shows
                        // the format TIA expects.
                        foreach (var entry in spec.Entries.Where(e => (e.From ?? e.Value) != (e.To ?? e.Value)))
                        {
                            problems.Add($"'{spec.Name}': range {entry.From}-{entry.To} is not supported (TIA Portal V20 drops range entries on import); give single values, or set ranges in TIA Portal");
                        }

                        var values = spec.Entries.Where(e => !e.IsDefault).Select(e => e.Value ?? e.From).ToList();
                        if (values.Count != values.Distinct().Count())
                        {
                            problems.Add($"'{spec.Name}': the same value is given twice");
                        }
                    }

                    ThrowIfProblems(problems, "Nothing was changed");

                    var result = new HmiTextListWriteResult();
                    using var scope = new SourceScope(_logger);

                    // Backup, and the library layout (name, languages) to write in.
                    var exportDirectory = AbsoluteDirectory(Path.Combine(scope.Directory, "before"));
                    var exported = hmi.HmiTextLists.Export(exportDirectory, TextListFileName).ToList();
                    exported = exported.Concat(exportDirectory.GetFiles("*", SearchOption.AllDirectories))
                        .GroupBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

                    foreach (var file in exported)
                    {
                        var backup = WriteBackup(toolName, Path.GetFileNameWithoutExtension(file.Name), true, target => File.Copy(file.FullName, target.FullName, true), "yml");
                        if (backup.Path != null) result.Backups.Add(backup.Path);
                        if (backup.Warning != null) result.BackupWarning = backup.Warning;
                    }

                    var libraryFile = exported.FirstOrDefault(f => f.Name.IndexOf("TextLibrary", StringComparison.OrdinalIgnoreCase) >= 0);
                    var library = libraryFile == null ? null : HmiYamlNode.Parse(File.ReadAllText(libraryFile.FullName)).Child("TextLibraries")?.Children.FirstOrDefault();
                    var libraryName = library?.Key ?? "MyTextLibrary";
                    var languages = library?.Child("Languages")?.Items() ?? new List<string>();
                    if (languages.Count == 0)
                    {
                        languages = new List<string> { library?.Child("DefaultLanguage")?.Value ?? "en-US" };
                    }

                    result.Languages = languages;

                    foreach (var spec in specs)
                    {
                        foreach (var language in spec.Entries.SelectMany(e => e.Texts.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
                        {
                            if (!languages.Contains(language, StringComparer.OrdinalIgnoreCase))
                            {
                                problems.Add($"'{spec.Name}': language '{language}' is not a project language ({string.Join(", ", languages)})");
                            }
                        }
                    }

                    ThrowIfProblems(problems, "Nothing was changed");

                    var writes = specs.Where(s => !s.Delete).ToList();
                    if (writes.Count > 0)
                    {
                        var importDirectory = AbsoluteDirectory(Path.Combine(scope.Directory, "import"));
                        var (lists, texts) = BuildTextListYaml(writes, libraryName, languages);
                        var encoding = new UTF8Encoding(false);
                        File.WriteAllText(Path.Combine(importDirectory.FullName, TextListFileName + ".hmi.yml"), lists, encoding);
                        File.WriteAllText(Path.Combine(importDirectory.FullName, TextListFileName + ".TextLibrary.hmi.yml"), texts, encoding);

                        var existed = writes.ToDictionary(s => s.Name, s => hmi.HmiTextLists.Find(s.Name) != null);
                        bool imported;
                        try
                        {
                            imported = hmi.HmiTextLists.Import(importDirectory, TextListFileName);
                        }
                        catch (Exception ex)
                        {
                            throw new PortalException(PortalErrorCode.ImportFailed,
                                $"TIA Portal refused the text list import: {Operation.DescribeChain(ex)}", null, ex);
                        }

                        if (!imported)
                        {
                            throw new PortalException(PortalErrorCode.ImportFailed, "TIA Portal reported the text list import as not done (Import returned false).");
                        }

                        // The import drops entries it does not accept without saying so: count them back.
                        var after = CountTextListEntries(hmi, AbsoluteDirectory(Path.Combine(scope.Directory, "after")));
                        foreach (var spec in writes)
                        {
                            var change = new HmiTextListChange { Name = spec.Name, Action = existed[spec.Name] ? "Replaced" : "Created", Entries = spec.Entries.Count };
                            if (after != null && after.TryGetValue(spec.Name, out var count) && count != spec.Entries.Count)
                            {
                                change.EntriesAfterImport = count;
                                result.Warnings.Add($"'{spec.Name}': TIA Portal kept {count} of {spec.Entries.Count} entries; compare with 'GetHmiTextLists' includeEntries");
                            }
                            else if (after != null && !after.ContainsKey(spec.Name))
                            {
                                result.Warnings.Add($"'{spec.Name}': not found after the import");
                            }

                            result.Changes.Add(change);
                        }
                    }

                    foreach (var spec in specs.Where(s => s.Delete))
                    {
                        hmi.HmiTextLists.Find(spec.Name)?.Delete();
                        result.Changes.Add(new HmiTextListChange { Name = spec.Name, Action = "Deleted" });
                    }

                    return result;
                },
                ("softwarePath", softwarePath), ("count", specs.Count.ToString()));
        }

        /// <summary>Entries per text list in a fresh export; null when the export cannot be read.</summary>
        private static Dictionary<string, int>? CountTextListEntries(HmiSoftware hmi, DirectoryInfo directory)
        {
            try
            {
                var file = hmi.HmiTextLists.Export(directory, TextListFileName)
                    .FirstOrDefault(f => f.Name.IndexOf("TextLibrary", StringComparison.OrdinalIgnoreCase) < 0);
                var lists = file == null ? null : HmiYamlNode.Parse(File.ReadAllText(file.FullName))
                    .Child("TextListContainers")?.Children.FirstOrDefault()?.Child("ResourceLists");

                return lists?.Children.ToDictionary(l => l.Key, l => l.Child("Entries")?.Children.Count ?? 0, StringComparer.Ordinal);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>The two import files in the layout of TIA's own export (V20, '#Version: 2.0').</summary>
        private static (string Lists, string Texts) BuildTextListYaml(List<HmiTextListSpec> specs, string libraryName, List<string> languages)
        {
            var lists = new StringBuilder();
            var texts = new StringBuilder();
            const string newLine = "\r\n";

            lists.Append("#Version: 2.0").Append(newLine).Append(newLine)
                .Append("TextListContainers:").Append(newLine)
                .Append("  DeviceTextList:").Append(newLine)
                .Append("    ResourceListType: TextList").Append(newLine)
                .Append("    ResourceLists:").Append(newLine);

            texts.Append("#Version: 2.0").Append(newLine).Append(newLine)
                .Append("TextLibraries:").Append(newLine)
                .Append("  ").Append(YamlKey(libraryName)).Append(':').Append(newLine)
                .Append("    Type: Text").Append(newLine)
                .Append("    Languages:").Append(newLine);
            foreach (var language in languages)
            {
                texts.Append("    - ").Append(language).Append(newLine);
            }

            texts.Append("    DefaultLanguage: ").Append(languages[0]).Append(newLine)
                .Append("    Entries:").Append(newLine);

            var textIndex = 0;
            foreach (var spec in specs)
            {
                lists.Append("      ").Append(YamlKey(spec.Name)).Append(':').Append(newLine)
                    .Append("        Entries:").Append(newLine);

                var entryIndex = 0;
                foreach (var entry in spec.Entries.OrderBy(e => e.IsDefault ? 0 : 1).ThenBy(e => e.Value ?? e.From))
                {
                    var key = $"Text_{textIndex++}";
                    lists.Append("          Text_list_entry_").Append(entryIndex++).Append(':').Append(newLine);
                    if (entry.IsDefault)
                    {
                        lists.Append("            IsDefaultEntry: True").Append(newLine);
                    }
                    else
                    {
                        var from = entry.From ?? entry.Value!.Value;
                        var to = entry.To ?? entry.Value!.Value;

                        // Live 2026-12-17: an entry written as Value 2, FromValue 2, ToValue 9 was
                        // dropped by the import without a message. A single value keeps TIA's own
                        // three lines; a range is written with FromValue/ToValue only.
                        if (from == to)
                        {
                            lists.Append("            Value: ").Append(from).Append(newLine);
                        }

                        lists.Append("            FromValue: ").Append(from).Append(newLine)
                            .Append("            ToValue: ").Append(to).Append(newLine);
                    }

                    lists.Append("            Text: ").Append(libraryName).Append('.').Append(key).Append(newLine);

                    texts.Append("      ").Append(key).Append(':').Append(newLine)
                        .Append("        Text:").Append(newLine);
                    foreach (var language in languages)
                    {
                        var text = entry.Texts.TryGetValue(language, out var own) ? own : entry.Text ?? string.Empty;
                        texts.Append("        - ").Append(YamlScalar(text, "          ", newLine)).Append(newLine);
                    }
                }
            }

            return (lists.ToString(), texts.ToString());
        }

        /// <summary>A key as TIA writes it: plain, unless a character would change its meaning.</summary>
        private static string YamlKey(string key) =>
            key.Length == 0 || key.IndexOfAny(new[] { ':', '#', '\'', '"', '[', ']', '{', '}', ',', '&', '*', '!', '|', '>', '%', '@', '`' }) >= 0 ||
            char.IsWhiteSpace(key[0]) || char.IsWhiteSpace(key[key.Length - 1]) || key[0] == '-' || key[0] == '?'
                ? "'" + key.Replace("'", "''") + "'"
                : key;

        /// <summary>A text value: '' for empty, a literal block for several lines, else single-quoted.</summary>
        private static string YamlScalar(string text, string blockIndent, string newLine)
        {
            if (text.Length == 0)
            {
                return "''";
            }

            var lines = text.Replace("\r\n", "\n").Split('\n');
            if (lines.Length > 1)
            {
                return "|-" + string.Concat(lines.Select(l => newLine + blockIndent + l));
            }

            return "'" + text.Replace("'", "''") + "'";
        }
    }
}
