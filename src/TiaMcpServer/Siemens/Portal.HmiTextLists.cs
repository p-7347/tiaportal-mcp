using Siemens.Engineering;
using Siemens.Engineering.HmiUnified;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Reading the entries of WinCC Unified text lists (BACKLOG C1, text list part).
        //
        // Caller: GetHmiTextLists (includeEntries) in McpServer.Hmi.cs. Affected API: additive.
        //
        // The V20 object model names a text list but documents no entry type. Two ways are tried:
        // 1. any composition TIA reports on the text list (GetCompositionInfos) whose items have
        //    attributes - read like any other engineering object;
        // 2. otherwise HmiTextListComposition.Export into a scratch folder, and the file read back
        //    (.xlsx sheets as rows; any other file as text).
        // Which way worked is reported in 'Source', so the write tool can follow the same path.

        public sealed class HmiTextListContent
        {
            public string Name { get; set; } = string.Empty;

            /// <summary>Plain attributes of the list (e.g. selection type), empty values left out.</summary>
            public Dictionary<string, string>? Attributes { get; set; }

            /// <summary>One dictionary per entry: column or attribute name to value.</summary>
            public List<Dictionary<string, string>>? Entries { get; set; }

            public int? EntryCount { get; set; }

            /// <summary>"composition:&lt;name&gt;" or "export:&lt;file&gt;".</summary>
            public string? Source { get; set; }
        }

        public sealed class HmiTextListEntriesResult
        {
            public List<HmiTextListContent> Lists { get; set; } = new List<HmiTextListContent>();

            /// <summary>Files the export wrote, with sheet names and headers, when the export was used.</summary>
            public List<string> ExportFiles { get; set; } = new List<string>();

            /// <summary>Start of an exported file (2,000 characters) when a list's entries could not be found in it.</summary>
            public string? ExportText { get; set; }

            public List<string> Notes { get; set; } = new List<string>();
        }

        public HmiTextListEntriesResult GetHmiTextListEntries(string softwarePath, string regexName, int maxEntries, string exportPath = "")
        {
            return Operation.Run(_logger, nameof(GetHmiTextListEntries), PortalErrorCode.ExportFailed,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    var regex = string.IsNullOrWhiteSpace(regexName) ? null : new Regex(regexName, RegexOptions.IgnoreCase);
                    var result = new HmiTextListEntriesResult();
                    var pending = new List<HmiTextListContent>();

                    foreach (var textList in hmi.HmiTextLists)
                    {
                        if (regex != null && !regex.IsMatch(textList.Name))
                        {
                            continue;
                        }

                        var content = new HmiTextListContent { Name = textList.Name, Attributes = PlainAttributes(textList) };
                        result.Lists.Add(content);

                        if (!ReadEntriesFromCompositions(textList, content, maxEntries, result.Notes))
                        {
                            pending.Add(content);
                        }
                    }

                    if (pending.Count > 0)
                    {
                        ReadEntriesFromExport(hmi, pending, maxEntries, result, exportPath);
                    }

                    return result;
                },
                ("softwarePath", softwarePath), ("regexName", regexName));
        }

        private static Dictionary<string, string> PlainAttributes(IEngineeringObject source)
        {
            var values = new Dictionary<string, string>();
            try
            {
                var names = source.GetAttributeInfos()
                    .Where(info => info.AccessMode != EngineeringAttributeAccessMode.None && info.AccessMode != EngineeringAttributeAccessMode.Write)
                    .Select(info => info.Name)
                    .Where(name => name != "Name")
                    .ToList();
                var reads = BulkAttributes.Get(source, names);

                for (var index = 0; index < names.Count; index++)
                {
                    var value = reads[index].Value;
                    if (reads[index].Error != null || value == null || !(value is MultilingualText || IsPlainValue(value)))
                    {
                        continue;
                    }

                    var text = PropertyText(value);
                    if (!string.IsNullOrEmpty(text))
                    {
                        values[names[index]] = text!;
                    }
                }
            }
            catch (Exception)
            {
                // Attributes are extra information; a list whose attributes cannot be read still lists its entries.
            }

            return values;
        }

        private static bool ReadEntriesFromCompositions(IEngineeringObject textList, HmiTextListContent content, int maxEntries, List<string> notes)
        {
            IEnumerable<EngineeringCompositionInfo> infos;
            try
            {
                infos = textList.GetCompositionInfos().ToList();
            }
            catch (Exception)
            {
                return false;
            }

            foreach (var info in infos)
            {
                List<IEngineeringObject> items;
                try
                {
                    items = (textList.GetComposition(info.Name) as IEnumerable)?.OfType<IEngineeringObject>().ToList() ?? new List<IEngineeringObject>();
                }
                catch (Exception ex)
                {
                    notes.Add($"{content.Name}: composition '{info.Name}' not readable ({ex.Message})");
                    continue;
                }

                if (items.Count == 0)
                {
                    continue;
                }

                content.Source = $"composition:{info.Name}";
                content.EntryCount = items.Count;
                content.Entries = items.Take(maxEntries > 0 ? maxEntries : int.MaxValue).Select(item =>
                {
                    var values = PlainAttributes(item);
                    foreach (var property in item.GetType().GetProperties().Where(p => p.PropertyType == typeof(MultilingualText) && p.GetIndexParameters().Length == 0))
                    {
                        try
                        {
                            var text = PropertyText(property.GetValue(item));
                            if (!string.IsNullOrEmpty(text)) values[property.Name] = text!;
                        }
                        catch (Exception)
                        {
                            // left out
                        }
                    }

                    return values;
                }).ToList();

                return true;
            }

            return false;
        }

        private const int MaxExportTextChars = 2000;

        private void ReadEntriesFromExport(HmiSoftware hmi, List<HmiTextListContent> lists, int maxEntries, HmiTextListEntriesResult result, string exportPath)
        {
            using var scope = new SourceScope(_logger);
            var directory = AbsoluteDirectory(string.IsNullOrWhiteSpace(exportPath) ? Path.Combine(scope.Directory, "textlists") : exportPath);
            List<FileInfo> files;

            try
            {
                files = hmi.HmiTextLists.Export(directory, "TextLists").ToList();
            }
            catch (Exception ex)
            {
                result.Notes.Add($"Text list export failed: {Operation.DescribeChain(ex)}");
                return;
            }

            // The export may write more files than it returns; read what is in the folder.
            files = files.Concat(directory.GetFiles("*", SearchOption.AllDirectories))
                .GroupBy(f => f.FullName, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

            var names = new HashSet<string>(lists.Select(l => l.Name), StringComparer.OrdinalIgnoreCase);
            var yaml = new List<(FileInfo File, HmiYamlNode Root)>();

            foreach (var file in files)
            {
                result.ExportFiles.Add(string.IsNullOrWhiteSpace(exportPath) ? $"{file.Name} ({file.Length} bytes)" : file.FullName);

                if (file.Extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        foreach (var sheet in HmiTagSheet.ReadSheets(file.FullName, int.MaxValue))
                        {
                            AssignRows(lists, names, $"export:{file.Name}/{sheet.Sheet}", sheet.Sheet, sheet.Headers, sheet.Rows, maxEntries);
                        }
                    }
                    catch (Exception ex)
                    {
                        result.Notes.Add($"{file.Name}: not readable ({ex.Message})");
                    }
                }
                else if (file.Extension.Equals(".yml", StringComparison.OrdinalIgnoreCase) || file.Extension.Equals(".yaml", StringComparison.OrdinalIgnoreCase))
                {
                    yaml.Add((file, HmiYamlNode.Parse(File.ReadAllText(file.FullName))));
                }
            }

            if (yaml.Count > 0)
            {
                AssignYaml(lists, yaml, maxEntries, result.Notes);
            }

            if (files.Count == 0)
            {
                result.Notes.Add("The text list export wrote no file.");
            }
            else if (lists.Any(l => l.Entries == null))
            {
                // Something this reader does not know: show the start of the file so it can be extended.
                var first = files.FirstOrDefault(f => !f.Extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase));
                if (first != null)
                {
                    var text = File.ReadAllText(first.FullName);
                    result.ExportText = text.Length > MaxExportTextChars ? text.Substring(0, MaxExportTextChars) : text;
                }
            }
        }

        /// <summary>
        /// WinCC Unified export (V20, '#Version: 2.0'): TextLists.hmi.yml holds
        /// TextListContainers/&lt;container&gt;/ResourceLists/&lt;list&gt;/Entries/&lt;entry&gt; with Value,
        /// FromValue, ToValue and Text = '&lt;library&gt;.&lt;text&gt;'; the texts themselves are in
        /// TextLists.TextLibrary.hmi.yml, one node per text below a node named after the library.
        /// </summary>
        private static void AssignYaml(List<HmiTextListContent> lists, List<(FileInfo File, HmiYamlNode Root)> files, int maxEntries, List<string> notes)
        {
            var libraries = files.Where(f => f.File.Name.IndexOf("TextLibrary", StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            var listFiles = files.Except(libraries).ToList();
            var textCache = new Dictionary<string, Dictionary<string, string>?>(StringComparer.Ordinal);

            foreach (var list in lists.Where(l => l.Entries == null))
            {
                foreach (var (file, root) in listFiles)
                {
                    var node = root.Descendants().FirstOrDefault(n => n.Value == null && string.Equals(n.Key, list.Name, StringComparison.Ordinal) && n.Child("Entries") != null);
                    if (node == null)
                    {
                        continue;
                    }

                    list.Source = $"export:{file.Name}";
                    foreach (var setting in node.Children.Where(c => c.Value != null && !c.Key.Equals("Entries", StringComparison.OrdinalIgnoreCase)))
                    {
                        (list.Attributes ??= new Dictionary<string, string>())[setting.Key] = setting.Value!;
                    }

                    var entries = node.Child("Entries")!.Children;
                    list.EntryCount = entries.Count;
                    list.Entries = entries.Take(maxEntries > 0 ? maxEntries : int.MaxValue).Select(entry =>
                    {
                        var values = new Dictionary<string, string>();
                        var value = entry.Child("Value")?.Value;
                        var from = entry.Child("FromValue")?.Value;
                        var to = entry.Child("ToValue")?.Value;

                        // A plain entry repeats its value three times; a range ('Type: Range') shows from..to; the default entry has none.
                        var range = string.Equals(entry.Child("Type")?.Value, "Range", StringComparison.OrdinalIgnoreCase) || (from != null && to != null && from != to);
                        if (range)
                        {
                            values["FromValue"] = from ?? value ?? "0";
                            values["ToValue"] = to ?? value ?? "0";
                        }
                        else if (value != null && (from == null || from == value) && (to == null || to == value))
                        {
                            values["Value"] = value;
                        }
                        else
                        {
                            if (value != null) values["Value"] = value;
                            if (from != null) values["FromValue"] = from;
                            if (to != null) values["ToValue"] = to;
                        }

                        // TIA leaves out values that are 0 (no 'Value: 0' in a 3,154-entry export, 2026-12-17).
                        var isDefault = string.Equals(entry.Child("IsDefaultEntry")?.Value, "True", StringComparison.OrdinalIgnoreCase);
                        if (isDefault)
                        {
                            values["Default"] = "true";
                        }
                        else if (!range && value == null && from == null && to == null)
                        {
                            values["Value"] = "0";
                        }

                        foreach (var other in entry.Children.Where(c => c.Value != null && !new[] { "Value", "FromValue", "ToValue", "Text", "IsDefaultEntry", "Type" }.Contains(c.Key, StringComparer.OrdinalIgnoreCase)))
                        {
                            values[other.Key] = other.Value!;
                        }

                        var reference = entry.Child("Text")?.Value;
                        if (reference != null)
                        {
                            var texts = ResolveLibraryText(reference, libraries, textCache);
                            if (texts == null || texts.Count == 0)
                            {
                                values["Text"] = reference;
                            }
                            else
                            {
                                foreach (var pair in texts)
                                {
                                    values[pair.Key] = pair.Value;
                                }
                            }
                        }

                        return values;
                    }).ToList();

                    break;
                }
            }
        }

        /// <summary>'MyTextLibrary.Text_3' to language -> text, from the text library export; null if not found.</summary>
        private static Dictionary<string, string>? ResolveLibraryText(string reference, List<(FileInfo File, HmiYamlNode Root)> libraries,
            Dictionary<string, Dictionary<string, string>?> cache)
        {
            if (cache.TryGetValue(reference, out var cached))
            {
                return cached;
            }

            Dictionary<string, string>? found = null;
            var dot = reference.IndexOf('.');
            if (dot > 0)
            {
                var library = reference.Substring(0, dot);
                var name = reference.Substring(dot + 1);

                foreach (var (_, root) in libraries)
                {
                    var libraryNode = root.Descendants().FirstOrDefault(n => n.Value == null && string.Equals(n.Key, library, StringComparison.Ordinal));
                    var textNode = libraryNode?.Descendants().FirstOrDefault(n => n.Value == null && string.Equals(n.Key, name, StringComparison.Ordinal));
                    if (textNode == null)
                    {
                        continue;
                    }

                    // Text: one '- value' per language, in the order of the library's 'Languages'.
                    var languages = libraryNode!.Child("Languages")?.Items() ?? new List<string>();
                    found = new Dictionary<string, string>();
                    var texts = textNode.Child("Text")?.Items() ?? new List<string>();
                    for (var index = 0; index < texts.Count; index++)
                    {
                        if (texts[index].Length > 0)
                        {
                            found[index < languages.Count ? languages[index] : $"Text{index + 1}"] = texts[index];
                        }
                    }

                    if (found.Count == 0)
                    {
                        found["Text"] = string.Empty;
                    }

                    break;
                }
            }

            cache[reference] = found;
            return found;
        }

        /// <summary>
        /// Gives each list the rows that name it in any cell (one sheet for all lists), or every
        /// row of a sheet named after the list.
        /// </summary>
        private static void AssignRows(List<HmiTextListContent> lists, HashSet<string> names, string source, string sheet,
            List<string> headers, List<List<string>> rows, int maxEntries)
        {
            foreach (var list in lists)
            {
                IEnumerable<List<string>> mine = sheet.Equals(list.Name, StringComparison.OrdinalIgnoreCase)
                    ? rows
                    : rows.Where(row => row.Any(cell => string.Equals(cell.Trim(), list.Name, StringComparison.OrdinalIgnoreCase)));
                var matched = mine.ToList();

                if (matched.Count == 0)
                {
                    continue;
                }

                list.Source ??= source;
                list.Entries ??= new List<Dictionary<string, string>>();
                list.EntryCount = (list.EntryCount ?? 0) + matched.Count;

                foreach (var row in matched)
                {
                    if (maxEntries > 0 && list.Entries.Count >= maxEntries)
                    {
                        break;
                    }

                    var entry = new Dictionary<string, string>();
                    for (var index = 0; index < row.Count; index++)
                    {
                        var value = row[index];
                        if (string.IsNullOrEmpty(value) || string.Equals(value.Trim(), list.Name, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var header = index < headers.Count && headers[index].Length > 0 ? headers[index] : $"Column{index + 1}";
                        entry[header] = value;
                    }

                    list.Entries.Add(entry);
                }
            }
        }
    }
}
