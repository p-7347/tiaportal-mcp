using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    /// <summary>
    /// Finds timer, counter and FB instances that one block calls more than once.
    /// </summary>
    /// <remarks>
    /// Works on the compact block text that FindInCode and GetBlockSource format 'text' produce
    /// (LAD/FBD box lines 'TON #"Sensor Delay"[0](IN := ..., PT := ...);', SCL lines
    /// '#tStep(IN := ...);' and 'NWn [LANG]' network headers), and also on plain SCL source. It needs
    /// no Openness types, so an Add-In can call it on text it rendered itself.
    ///
    /// Why it matters: an IEC timer or edge instance keeps its state between calls. Calling one
    /// instance for several inputs (live 2026-12-16: 2_G3U8_Input NW3, eight TONs on
    /// #"Sensor Delay"[0]) makes every call see the previous call's input, so Q never comes. A
    /// repeat can also be intended (calls in IF/ELSE branches, of which only one runs per scan), so
    /// the result is a list of suspects, not of errors.
    /// </remarks>
    public static class InstanceCallAnalyzer
    {
        /// <summary>One instance called more than once in a block.</summary>
        public sealed class Finding
        {
            /// <summary>The instance as written in the first call, e.g. '#"Sensor Delay"[0]'.</summary>
            public string Instance { get; set; } = string.Empty;

            /// <summary>The called type when the text shows it (LAD box 'TON', SCL '#t.TON'), else null.</summary>
            public string? Type { get; set; }

            public int Calls { get; set; }

            /// <summary>Calls per network, in text order; network 0 = text without network headers.</summary>
            public List<KeyValuePair<int, int>> Networks { get; } = new List<KeyValuePair<int, int>>();

            /// <summary>1-based text lines of the calls.</summary>
            public List<int> Lines { get; } = new List<int>();

            /// <summary>
            /// True for an SCL call '"Name"(...)': that is a single-instance DB call or an FC call, which
            /// the text cannot tell apart. The caller drops it when 'Name' is an FC.
            /// </summary>
            public bool NeedsBlockKindCheck { get; set; }

            /// <summary>For NeedsBlockKindCheck: the bare name between the quotes.</summary>
            public string? BareName { get; set; }

            /// <summary>'TON #"Sensor Delay"[0] x8 | NW3 x8' - one compact line.</summary>
            public string Describe()
            {
                var sb = new StringBuilder();

                if (!string.IsNullOrEmpty(Type))
                {
                    sb.Append(Type).Append(' ');
                }

                sb.Append(Instance).Append(" x").Append(Calls).Append(" | ");
                sb.Append(string.Join(", ", Networks.Select(n => (n.Key > 0 ? "NW" + n.Key : "code") + " x" + n.Value)));

                return sb.ToString();
            }
        }

        private static readonly Regex NetworkHeader = new Regex(@"^NW(\d+) \[([^\]]*)\]", RegexOptions.Compiled);

        private static readonly string[] SclTimerSuffixes = { ".TON", ".TOF", ".TP", ".TONR", ".CTU", ".CTD", ".CTUD" };

        private static readonly HashSet<string> LadNonInstanceWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // a LAD line '<word> <instance>(' always has a box type first; these never are one
            "IF", "ELSIF", "WHILE", "UNTIL", "CASE", "RETURN", "NOT", "AND", "OR", "XOR", "MOD", "THEN", "ELSE", "DO", "TO", "BY", "OF", "FOR", "REPEAT"
        };

        /// <summary>Instances called two or more times in the text, in order of their first call.</summary>
        public static List<Finding> FindRepeatedCalls(string text)
        {
            var byKey = new Dictionary<string, Finding>(StringComparer.Ordinal);
            var order = new List<string>();
            var lines = (text ?? string.Empty).Replace("\r", string.Empty).Split('\n');
            var network = 0;
            var language = string.Empty;
            var inComment = false;

            for (var i = 0; i < lines.Length; i++)
            {
                var raw = lines[i];
                var header = NetworkHeader.Match(raw);

                if (header.Success)
                {
                    network = int.Parse(header.Groups[1].Value);
                    language = header.Groups[2].Value;
                    inComment = false;
                    continue;
                }

                var line = raw.Trim();

                if (inComment)
                {
                    var end = line.IndexOf("*)", StringComparison.Ordinal);

                    if (end < 0)
                    {
                        continue;
                    }

                    inComment = false;
                    line = line.Substring(end + 2).Trim();
                }

                if (line.StartsWith("(*", StringComparison.Ordinal))
                {
                    var end = line.IndexOf("*)", 2, StringComparison.Ordinal);

                    if (end < 0)
                    {
                        inComment = true;
                        continue;
                    }

                    line = line.Substring(end + 2).Trim();
                }

                if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                {
                    continue;
                }

                var call = IsLadLanguage(language) ? ParseBoxCall(line) : ParseSclCall(line);

                if (call == null)
                {
                    continue;
                }

                var key = Normalize(call.Value.Instance);

                if (!byKey.TryGetValue(key, out var finding))
                {
                    finding = new Finding
                    {
                        Instance = call.Value.Instance,
                        Type = call.Value.Type,
                        NeedsBlockKindCheck = call.Value.BareName != null,
                        BareName = call.Value.BareName
                    };
                    byKey[key] = finding;
                    order.Add(key);
                }

                finding.Calls++;
                finding.Lines.Add(i + 1);

                var last = finding.Networks.Count - 1;

                if (last >= 0 && finding.Networks[last].Key == network)
                {
                    finding.Networks[last] = new KeyValuePair<int, int>(network, finding.Networks[last].Value + 1);
                }
                else
                {
                    finding.Networks.Add(new KeyValuePair<int, int>(network, 1));
                }

                if (finding.Type == null && call.Value.Type != null)
                {
                    finding.Type = call.Value.Type;
                }
            }

            return order.Select(k => byKey[k]).Where(f => f.Calls > 1).ToList();
        }

        private static bool IsLadLanguage(string language) =>
            language.Equals("LAD", StringComparison.OrdinalIgnoreCase) ||
            language.Equals("FBD", StringComparison.OrdinalIgnoreCase) ||
            language.Equals("F_LAD", StringComparison.OrdinalIgnoreCase) ||
            language.Equals("F_FBD", StringComparison.OrdinalIgnoreCase);

        /// <summary>LAD/FBD box line: '[condition] TYPE INSTANCE(args) => outs;'. Boxes without instance have none.</summary>
        private static (string Instance, string? Type, string? BareName)? ParseBoxCall(string line)
        {
            var pos = 0;

            if (line[0] == '[')
            {
                pos = SkipBalanced(line, 0, '[', ']');

                if (pos < 0)
                {
                    return null;
                }

                while (pos < line.Length && line[pos] == ' ')
                {
                    pos++;
                }
            }

            var typeEnd = ReadName(line, pos);

            if (typeEnd <= pos || typeEnd >= line.Length || line[typeEnd] != ' ')
            {
                return null;
            }

            var type = line.Substring(pos, typeEnd - pos);

            if (LadNonInstanceWords.Contains(type))
            {
                return null;
            }

            var start = typeEnd + 1;

            if (start >= line.Length || (line[start] != '#' && line[start] != '"' && line[start] != '%'))
            {
                return null;
            }

            var end = ReadOperand(line, start);

            if (end <= start || end >= line.Length || line[end] != '(')
            {
                return null;
            }

            return (line.Substring(start, end - start), type, null);
        }

        /// <summary>SCL statement call: '#inst(...)', '#inst.TON(...)', '"DB"(...)', '"DB".inst(...)'.</summary>
        private static (string Instance, string? Type, string? BareName)? ParseSclCall(string line)
        {
            if (line[0] != '#' && line[0] != '"')
            {
                return null;
            }

            var end = ReadOperand(line, 0);

            if (end <= 0)
            {
                return null;
            }

            var after = end;

            while (after < line.Length && line[after] == ' ')
            {
                after++;
            }

            if (after >= line.Length || line[after] != '(')
            {
                return null;
            }

            var instance = line.Substring(0, end);
            string? type = null;

            foreach (var suffix in SclTimerSuffixes)
            {
                if (instance.Length > suffix.Length && instance.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    type = suffix.Substring(1).ToUpperInvariant();
                    instance = instance.Substring(0, instance.Length - suffix.Length);
                    break;
                }
            }

            string? bare = null;

            if (type == null && instance[0] == '"' && instance.Length > 2 && instance.IndexOf('"', 1) == instance.Length - 1)
            {
                bare = instance.Substring(1, instance.Length - 2);
            }

            return (instance, type, bare);
        }

        /// <summary>A box type: identifier or quoted name. Returns the index after it.</summary>
        private static int ReadName(string s, int pos)
        {
            if (pos >= s.Length)
            {
                return pos;
            }

            if (s[pos] == '"')
            {
                var close = s.IndexOf('"', pos + 1);

                return close < 0 ? pos : close + 1;
            }

            var i = pos;

            while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_'))
            {
                i++;
            }

            return i;
        }

        /// <summary>
        /// An operand such as '#"Sensor Delay"[0]', '"DB".a[#i].b' or '#t.TON': stops at the first space,
        /// '(', ':', ';' or ',' outside quotes and brackets. Returns the index after it.
        /// </summary>
        private static int ReadOperand(string s, int pos)
        {
            var i = pos;
            var depth = 0;

            if (i < s.Length && s[i] == '#')
            {
                i++;
            }

            while (i < s.Length)
            {
                var c = s[i];

                if (c == '"')
                {
                    var close = s.IndexOf('"', i + 1);

                    if (close < 0)
                    {
                        return -1;
                    }

                    i = close + 1;
                    continue;
                }

                if (c == '[')
                {
                    depth++;
                }
                else if (c == ']')
                {
                    depth--;
                }
                else if (depth == 0 && (c == ' ' || c == '(' || c == ':' || c == ';' || c == ',' || c == '='))
                {
                    break;
                }

                i++;
            }

            return i;
        }

        /// <summary>Index after the bracket that closes the one at 'pos', or -1.</summary>
        private static int SkipBalanced(string s, int pos, char open, char close)
        {
            var depth = 0;

            for (var i = pos; i < s.Length; i++)
            {
                if (s[i] == '"')
                {
                    var q = s.IndexOf('"', i + 1);

                    if (q < 0)
                    {
                        return -1;
                    }

                    i = q;
                    continue;
                }

                if (s[i] == open)
                {
                    depth++;
                }
                else if (s[i] == close && --depth == 0)
                {
                    return i + 1;
                }
            }

            return -1;
        }

        /// <summary>Same instance regardless of spacing and letter case (TIA names are case-insensitive).</summary>
        private static string Normalize(string instance)
        {
            var sb = new StringBuilder(instance.Length);

            foreach (var c in instance)
            {
                if (!char.IsWhiteSpace(c))
                {
                    sb.Append(char.ToUpperInvariant(c));
                }
            }

            return sb.ToString();
        }
    }
}
