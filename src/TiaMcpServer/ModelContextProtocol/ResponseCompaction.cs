using ModelContextProtocol;
using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpServer.ModelContextProtocol
{
    /// <summary>
    /// Shorter list replies for the tools whose replies were the largest (measured 2026-12-16 on the
    /// A large test PLC: GetTags about 1M characters for a few thousand tags, GetBlocks about 200k for several hundred blocks,
    /// GetBlockInterface 93k for one 308-member DB). Past about 100k characters the client refuses
    /// the reply and saves it to a file, so those calls were of no use at all.
    ///
    /// Two levers, both on by default (approved by the maintainer 2026-12-16):
    /// - detail 'compact': a field that only repeats another field or holds its usual value is left
    ///   out (e.g. ExternalAccessible=True, Snapshot equal to StartValue, an empty comment).
    ///   detail 'full' gives the reply exactly as before.
    /// - a default page of DefaultListLimit items with 'totalCount' and a note on how to get the
    ///   next page; limit 0 returns everything, as before.
    ///
    /// Callers: GetBlocks, GetBlockInterface, GetTags, GetHmiTags.
    ///
    /// A third lever, off by default (2026-12-17): format 'csv' returns the rows as one CSV text,
    /// so the field names are not repeated in every row (about half the size on a real DB).
    /// </summary>
    public static class ResponseCompaction
    {
        public const int DefaultListLimit = 300;

        public const string DetailDescription =
            "detail: 'compact' (default) leaves out fields that repeat another field or hold their usual value; 'full' returns every field as before";

        /// <summary>True for 'full', false for 'compact' or empty; anything else is refused.</summary>
        public static bool IsFull(string? detail)
        {
            var value = (detail ?? string.Empty).Trim();

            if (value.Length == 0 || value.Equals("compact", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (value.Equals("full", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            throw new McpException($"detail '{detail}' is not known; use 'compact' (default) or 'full'.");
        }

        public static void CheckPaging(int offset, int limit)
        {
            if (offset < 0 || limit < 0)
            {
                throw new McpException("offset and limit must not be negative.");
            }
        }

        /// <summary>The page of items; limit 0 means all.</summary>
        public static List<T> Page<T>(IEnumerable<T> items, int offset, int limit) =>
            items.Skip(offset).Take(limit > 0 ? limit : int.MaxValue).ToList();

        /// <summary>
        /// Text appended to the reply message when not everything was returned, e.g.
        /// " - returned 300 of 3624 starting at 0; next: offset 300 (limit 0 returns all)". Empty otherwise.
        /// </summary>
        public static string PageNote(int returned, int total, int offset)
        {
            if (offset == 0 && returned >= total)
            {
                return string.Empty;
            }

            var next = offset + returned;

            return $" - returned {returned} of {total} starting at {offset}" +
                   (next < total ? $"; next: offset {next}, or narrow with regexName (limit 0 returns all)" : string.Empty);
        }

        public const string FormatDescription =
            "format: 'json' (default) returns 'items'; 'csv' returns the same rows as one CSV text in 'csv' (header line first, columns that are empty in every row left out), about half the size of 'json'";

        /// <summary>True for 'csv', false for 'json' or empty; anything else is refused.</summary>
        public static bool IsCsv(string? format)
        {
            var value = (format ?? string.Empty).Trim();

            if (value.Length == 0 || value.Equals("json", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (value.Equals("csv", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            throw new McpException($"format '{format}' is not known; use 'json' (default) or 'csv'.");
        }

        /// <summary>
        /// RFC 4180 CSV of 'rows' (header line first, '\n' between lines). A column whose value is
        /// null or empty in every row is left out, so a compact reply stays compact. Row arrays
        /// must have one value per column.
        /// </summary>
        public static string ToCsv(IList<string> columns, IEnumerable<string?[]> rows)
        {
            var list = rows.ToList();
            var keep = Enumerable.Range(0, columns.Count)
                .Where(i => list.Any(r => !string.IsNullOrEmpty(r[i])))
                .ToList();

            var text = new System.Text.StringBuilder();
            text.Append(string.Join(",", keep.Select(i => CsvField(columns[i]))));

            foreach (var row in list)
            {
                text.Append('\n');
                text.Append(string.Join(",", keep.Select(i => CsvField(row[i]))));
            }

            return text.ToString();
        }

        /// <summary>
        /// CSV of named rows whose fields are a dictionary (data block members): fixed columns
        /// first, then every dictionary key in the order first seen.
        /// </summary>
        public static string ToCsv(IList<string> fixedColumns, IEnumerable<(string?[] Fixed, IDictionary<string, string>? Extra)> rows)
        {
            var list = rows.ToList();
            var keys = new List<string>();

            foreach (var row in list)
            {
                foreach (var key in row.Extra?.Keys ?? Enumerable.Empty<string>())
                {
                    if (!keys.Contains(key))
                    {
                        keys.Add(key);
                    }
                }
            }

            var columns = fixedColumns.Concat(keys).ToList();

            return ToCsv(columns, list.Select(r => r.Fixed
                .Concat(keys.Select(k => r.Extra != null && r.Extra.TryGetValue(k, out var v) ? v : null))
                .ToArray()));
        }

        private static string CsvField(string? value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            if (value!.IndexOfAny(new[] { ',', '"', '\r', '\n' }) < 0)
            {
                return value;
            }

            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        /// <summary>null for an empty string, so the field is left out of the reply.</summary>
        public static string? OmitEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

        /// <summary>null when the value is its usual one, so the field is left out of the reply.</summary>
        public static bool? OmitIf(bool? value, bool usual) => value == usual ? null : value;

        public static string? OmitIf(string? value, string usual) =>
            string.IsNullOrEmpty(value) || string.Equals(value, usual, StringComparison.Ordinal) ? null : value;

        // Usual values of data block member attributes, as TIA Portal reports them (strings).
        private static readonly (string Key, string Value)[] UsualMemberAttributes =
        {
            ("ExternalAccessible", "True"),
            ("ExternalVisible", "True"),
            ("ExternalWritable", "True"),
            ("Retain", "False"),
            ("Setpoint", "False"),
            ("AssignedProDiagFB", ""),
            ("Comment", "")
        };

        // 'FALSE' (Snapshot) and 'false' (StartValue) are the same Bool; any other text must match exactly.
        private static bool SameValue(string a, string b) =>
            string.Equals(a, b, StringComparison.Ordinal) ||
            (bool.TryParse(a, out var x) && bool.TryParse(b, out var y) && x == y);

        /// <summary>
        /// Member attributes without Name/DataTypeName (already on the member), without
        /// DefaultValue/Snapshot equal to StartValue, and without attributes at their usual value.
        /// Null when nothing is left.
        /// </summary>
        public static IDictionary<string, string>? CompactMemberAttributes(string? name, string? dataTypeName, IDictionary<string, string>? attributes)
        {
            if (attributes == null)
            {
                return null;
            }

            var compact = new Dictionary<string, string>(attributes, StringComparer.Ordinal);

            if (compact.TryGetValue("Name", out var n) && n == name)
            {
                compact.Remove("Name");
            }

            if (compact.TryGetValue("DataTypeName", out var t) && t == dataTypeName)
            {
                compact.Remove("DataTypeName");
            }

            if (compact.TryGetValue("StartValue", out var start))
            {
                foreach (var key in new[] { "DefaultValue", "Snapshot" })
                {
                    if (compact.TryGetValue(key, out var value) && SameValue(value, start))
                    {
                        compact.Remove(key);
                    }
                }
            }

            foreach (var (key, usual) in UsualMemberAttributes)
            {
                if (compact.TryGetValue(key, out var value) && string.Equals(value, usual, StringComparison.OrdinalIgnoreCase))
                {
                    compact.Remove(key);
                }
            }

            return compact.Count == 0 ? null : compact;
        }
    }
}
