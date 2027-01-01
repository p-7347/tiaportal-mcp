using ModelContextProtocol;
using ModelContextProtocol.Server;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using TiaMcpServer.Siemens;

namespace TiaMcpServer.ModelContextProtocol
{
    public static partial class McpServer
    {
        private const string HmiTagListFields =
            "Each entry has 'name' and optionally 'dataType', 'connection' and 'plcTag', and the tag properties " +
            "'acquisitionMode' (CyclicOnUse, CyclicContinuous, OnDemand), 'acquisitionCycle' (e.g. 'T1s', 'T100ms'), 'persistent' (true/false), " +
            "'initialValue', 'comment' (with 'commentLanguage' e.g. 'en-US'; default en-US or the first project language), " +
            "'linearScaling' (true/false) with 'plcStartValue', 'plcEndValue', 'hmiStartValue', 'hmiEndValue', " +
            "'minValue'/'maxValue' (a number, or 'none' for no limit), 'substituteValueUsage' (None, InvalidValue, RangeViolation, InvalidValueOrRangeViolation) with 'substituteValue'. " +
            "A value equal to the current one is not written; values TIA Portal keeps disabled (e.g. the data type of a symbolically linked tag; acquisition, scaling and substitute value of an internal tag) are skipped and listed in 'notes'";

        private const string HmiTagCsvColumns =
            "a header line 'name;dataType;connection;plcTag' plus any of the property names above as further columns (separator ';', tab or ','; no quoting, so use ';' or tab when a PLC tag contains a comma; empty cells keep the value)";

        [WriteTool]
        [McpServerTool(Name = "CreateHmiTags", Title = "Create many HMI tags", Destructive = true, OpenWorld = false),
         Description("Use to create many WinCC Unified HMI tags in one tag table at once, e.g. a few hundred tags for the members of a PLC DB, instead of calling 'CreateHmiTag' per tag. Every entry is checked first and nothing is created when one is wrong (or, with 'skipExisting', existing names are skipped). Give the list as JSON in 'tags' or as a .json/.csv file in 'tagsFile'")]
        public static ResponseHmiTagBatch CreateHmiTags(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("tagTablePath: HMI tag table, as 'GetHmiTagTables' lists it, e.g. 'Default tag table'")] string tagTablePath,
            [Description("tags: JSON array of tags, e.g. '[{\"name\":\"PT_Count_U1\",\"plcTag\":\"\\\"ProductTime\\\".Unit[1].Count\"},{\"name\":\"PT_Reset\",\"dataType\":\"Bool\"}]'. " + HmiTagListFields + "; an internal tag without dataType becomes Int, a PLC-linked tag takes the PLC tag's type. Leave empty when using 'tagsFile'")] string tags = "",
            [Description("tagsFile: optional absolute path of a .json file with the same array (a 'DeleteHmiTags' backup works too), or a .csv/.txt file with " + HmiTagCsvColumns + ")")] string tagsFile = "",
            [Description("connection: optional HMI connection for every entry with a plcTag but no connection, e.g. 'HMI_Connection_1'")] string connection = "",
            [Description("skipExisting: report tags whose name already exists as skipped instead of creating nothing (default false)")] bool skipExisting = false)
        {
            return Guarded(nameof(CreateHmiTags), () =>
            {
                var list = ReadHmiTagList(tags, tagsFile);
                var result = Portal.CreateHmiTags(softwarePath, tagTablePath, list, connection, skipExisting);

                var skipped = result.Skipped.Count == 0
                    ? string.Empty
                    : $" Skipped {result.Skipped.Count} existing: {string.Join(", ", result.Skipped.Take(20))}{(result.Skipped.Count > 20 ? ", ..." : string.Empty)}.";

                return new ResponseHmiTagBatch
                {
                    Message = $"{result.Created.Count} HMI tag(s) created in '{tagTablePath}'.{skipped}{NotesNote(result.Notes)} {SaveHint}",
                    Created = result.Created,
                    Skipped = result.Skipped.Count == 0 ? null : result.Skipped,
                    Notes = result.Notes.Count == 0 ? null : result.Notes,
                    Meta = OkMeta()
                };
            });
        }

        [WriteTool]
        [McpServerTool(Name = "UpdateHmiTags", Title = "Relink or change HMI tags", Destructive = true, OpenWorld = false),
         Description("Use to change the PLC tag, connection, data type or other properties (acquisition cycle, persistence, initial value, comment, linear scaling, limits, substitute value) of existing WinCC Unified HMI tags without re-creating them, so bindings by tag name keep working, e.g. after a DB was renamed. One or many per call; an empty field keeps its value. All checked first; nothing changes when one is wrong. Previous values go to a .json backup and are returned with the new ones")]
        public static ResponseHmiTagBatch UpdateHmiTags(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("tags: JSON array of changes, e.g. '[{\"name\":\"PT_Count_U1\",\"plcTag\":\"\\\"ProductTime\\\".Unit[1].CountTotal\"}]'. " + HmiTagListFields + " (the new values). Leave empty when using 'tagsFile'")] string tags = "",
            [Description("tagsFile: optional absolute path of a .json file with the same array, or a .csv/.txt file with " + HmiTagCsvColumns + ")")] string tagsFile = "")
        {
            return Guarded(nameof(UpdateHmiTags), () =>
            {
                var list = ReadHmiTagList(tags, tagsFile);
                var result = Portal.UpdateHmiTags(softwarePath, list, nameof(UpdateHmiTags));
                var backup = new Portal.BackupResult { Path = result.Backup, Warning = result.BackupWarning };

                return new ResponseHmiTagBatch
                {
                    Message = $"{result.Updated.Count} HMI tag(s) changed. Bindings to their names are unchanged.{NotesNote(result.Notes)} {SaveHint}" + BackupNote(backup),
                    Updated = result.Updated,
                    Notes = result.Notes.Count == 0 ? null : result.Notes,
                    Backup = result.Backup,
                    BackupWarning = result.BackupWarning,
                    Meta = OkMeta()
                };
            });
        }

        [WriteTool]
        [McpServerTool(Name = "DeleteHmiTags", Title = "Delete HMI tags", Destructive = true, Idempotent = false, OpenWorld = false),
         Description("Delete WinCC Unified HMI tags by name and/or regular expression, e.g. test tags. Every name is checked first and nothing is deleted when one does not exist. The deleted tags are saved as a .json backup that 'CreateHmiTags' can take back ('tagsFile'). Screens and scripts bound to a deleted tag keep the name and show a missing tag; check with 'GetHmiTagUsage' first")]
        public static ResponseHmiTagBatch DeleteHmiTags(
            [Description(HmiPathDescription)] string softwarePath,
            [Description("tagNames: tag names separated by commas or line breaks, e.g. 'MCP_TEST_B1, MCP_TEST_B2'. May be empty when 'regexName' is given")] string tagNames = "",
            [Description("regexName: optional regular expression over the tag names; matching tags are deleted too, e.g. '^MCP_TEST_'")] string regexName = "")
        {
            return Guarded(nameof(DeleteHmiTags), () =>
            {
                var result = Portal.DeleteHmiTags(softwarePath, SplitNames(tagNames), regexName, nameof(DeleteHmiTags));
                var backup = new Portal.BackupResult { Path = result.Backup, Warning = result.BackupWarning };

                return new ResponseHmiTagBatch
                {
                    Message = $"{result.Created.Count} HMI tag(s) deleted. {SaveHint}" + BackupNote(backup),
                    Deleted = result.Created,
                    Backup = result.Backup,
                    BackupWarning = result.BackupWarning,
                    Meta = OkMeta()
                };
            });
        }

        /// <summary>The tag list from the 'tags' JSON or from 'tagsFile' (.json array or .csv/.txt with a header line).</summary>
        private static List<Portal.HmiTagSpec> ReadHmiTagList(string tags, string tagsFile)
        {
            var hasJson = !string.IsNullOrWhiteSpace(tags);
            var hasFile = !string.IsNullOrWhiteSpace(tagsFile);

            if (hasJson == hasFile)
            {
                throw new McpException("Give the tags either as JSON in 'tags' or as a file in 'tagsFile' (not both, not neither).");
            }

            if (hasJson)
            {
                return ParseHmiTagJson(tags, "'tags'");
            }

            Operation.RequireAbsolutePath(tagsFile, nameof(tagsFile));
            if (!File.Exists(tagsFile))
            {
                throw new McpException($"tagsFile '{tagsFile}' does not exist on the PC running this server.");
            }

            var text = File.ReadAllText(tagsFile);
            return Path.GetExtension(tagsFile).Equals(".json", StringComparison.OrdinalIgnoreCase)
                ? ParseHmiTagJson(text, $"'{tagsFile}'")
                : ParseHmiTagCsv(text, tagsFile);
        }

        private static List<Portal.HmiTagSpec> ParseHmiTagJson(string json, string source)
        {
            try
            {
                // A backup of DeleteHmiTags or UpdateHmiTags is an object whose 'tags' holds the array.
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("tags", out var inner))
                {
                    json = inner.GetRawText();
                }

                var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
                options.Converters.Add(new AnyValueAsStringConverter());
                return JsonSerializer.Deserialize<List<Portal.HmiTagSpec>>(json, options)
                    ?? new List<Portal.HmiTagSpec>();
            }
            catch (JsonException ex)
            {
                throw new McpException($"{source} is not a JSON array of tags ({ex.Message}). Example: [{{\"name\":\"Tag_1\",\"connection\":\"HMI_Connection_1\",\"plcTag\":\"\\\"DB1\\\".Value\"}}]", ex);
            }
        }

        private static List<Portal.HmiTagSpec> ParseHmiTagCsv(string text, string file)
        {
            var lines = text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                .Select(l => l.TrimEnd())
                .Where(l => l.Length > 0 && !l.StartsWith("#", StringComparison.Ordinal))
                .ToList();

            if (lines.Count == 0)
            {
                throw new McpException($"'{file}' is empty.");
            }

            var header = lines[0].TrimStart('﻿');
            var separator = header.Contains('\t') ? '\t' : header.Contains(';') ? ';' : ',';
            var columns = header.Split(separator).Select(c => c.Trim().ToLowerInvariant()).ToList();

            int Column(string name) => columns.IndexOf(name.ToLowerInvariant());
            var nameColumn = Column("name");
            if (nameColumn < 0)
            {
                throw new McpException($"'{file}' needs a header line with a 'name' column, e.g. 'name;dataType;connection;plcTag'. Found: '{header}'.");
            }

            // Every other column named like a HmiTagSpec property (e.g. 'acquisitionCycle', 'comment').
            var properties = typeof(Portal.HmiTagSpec).GetProperties()
                .Where(p => p.PropertyType == typeof(string) && p.Name != nameof(Portal.HmiTagSpec.Name))
                .Select(p => (Property: p, Index: Column(p.Name)))
                .Where(p => p.Index >= 0)
                .ToList();

            string? Cell(string[] cells, int index) =>
                index >= 0 && index < cells.Length && cells[index].Trim().Length > 0 ? cells[index].Trim() : null;

            return lines.Skip(1).Select(line =>
            {
                var cells = line.Split(separator);
                var spec = new Portal.HmiTagSpec { Name = Cell(cells, nameColumn) ?? string.Empty };
                foreach (var (property, index) in properties)
                {
                    property.SetValue(spec, Cell(cells, index));
                }

                return spec;
            }).ToList();
        }
    
        private static string NotesNote(List<string> notes) =>
            notes.Count == 0 ? string.Empty : $" {notes.Count} value(s) not written, see 'notes'.";

        /// <summary>Reads a JSON string, number or true/false into a string property, so '"persistent": true' and '"minValue": 0' work.</summary>
        private sealed class AnyValueAsStringConverter : System.Text.Json.Serialization.JsonConverter<string>
        {
            public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.String: return reader.GetString();
                    case JsonTokenType.Number: return System.Text.Encoding.UTF8.GetString(reader.HasValueSequence ? System.Buffers.BuffersExtensions.ToArray(reader.ValueSequence) : reader.ValueSpan.ToArray());
                    case JsonTokenType.True: return "true";
                    case JsonTokenType.False: return "false";
                    case JsonTokenType.Null: return null;
                    default: throw new JsonException($"expected a text, number or true/false, found {reader.TokenType}");
                }
            }

            public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
        }
    }
}
