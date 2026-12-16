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

            /// <summary>Text of an exported file that is not .xlsx (cut at 20,000 characters).</summary>
            public string? ExportText { get; set; }

            public List<string> Notes { get; set; } = new List<string>();
        }

        public HmiTextListEntriesResult GetHmiTextListEntries(string softwarePath, string regexName, int maxEntries)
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
                        ReadEntriesFromExport(hmi, pending, maxEntries, result);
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

        private const int MaxExportTextChars = 20000;

        private void ReadEntriesFromExport(HmiSoftware hmi, List<HmiTextListContent> lists, int maxEntries, HmiTextListEntriesResult result)
        {
            using var scope = new SourceScope(_logger);
            var directory = AbsoluteDirectory(Path.Combine(scope.Directory, "textlists"));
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

            foreach (var file in files)
            {
                if (file.Extension.Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    List<(string Sheet, List<string> Headers, List<List<string>> Rows, int TotalRows)> sheets;
                    try
                    {
                        sheets = HmiTagSheet.ReadSheets(file.FullName, int.MaxValue);
                    }
                    catch (Exception ex)
                    {
                        result.Notes.Add($"{file.Name}: not readable ({ex.Message})");
                        continue;
                    }

                    foreach (var sheet in sheets)
                    {
                        result.ExportFiles.Add($"{file.Name} [{sheet.Sheet}] {sheet.TotalRows} row(s); columns: {string.Join(" | ", sheet.Headers)}");
                        AssignRows(lists, names, $"export:{file.Name}/{sheet.Sheet}", sheet.Sheet, sheet.Headers, sheet.Rows, maxEntries);
                    }
                }
                else
                {
                    result.ExportFiles.Add($"{file.Name} ({file.Length} bytes)");
                    if (result.ExportText == null)
                    {
                        var text = File.ReadAllText(file.FullName);
                        result.ExportText = text.Length > MaxExportTextChars ? text.Substring(0, MaxExportTextChars) : text;
                    }
                }
            }

            if (files.Count == 0)
            {
                result.Notes.Add("The text list export wrote no file.");
            }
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
