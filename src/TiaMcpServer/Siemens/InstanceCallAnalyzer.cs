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
    /// instance for several inputs (live 2026-12-16: 2_Station3_Input NW3, eight TONs on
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

            /// <summary>
            /// True when at least two of the calls can run in the same scan: in SCL they are not in
            /// different branches of one IF/CASE, in LAD/FBD neither box has an EN condition. False means
            /// every pair is in exclusive SCL branches, behind a LAD EN condition, or one of the two is a
            /// reset call ('Execute := FALSE', 'IN := FALSE') - usually intended (one MC_MoveAbsolute per
            /// CASE step; LAxisCtrl calls MC_MoveAbsolute with Execute FALSE, then again with the command).
            /// </summary>
            public bool Unconditional { get; set; }

            internal List<(List<KeyValuePair<int, int>> Branches, bool EnCondition, bool Reset)> CallSites { get; } = new List<(List<KeyValuePair<int, int>>, bool, bool)>();

            /// <summary>'TON #"Sensor Delay"[0] x8 | NW3 x8' - one compact line.</summary>
            public string Describe()
            {
                var sb = new StringBuilder();

                if (!string.IsNullOrEmpty(Type))
                {
                    sb.Append(Type).Append(' ');
                }

                sb.Append(Instance).Append(" x").Append(Calls);

                if (!Unconditional)
                {
                    sb.Append(" (branches/EN/reset)");
                }

                sb.Append(" | ");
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

            // SCL IF/CASE nesting: (construct id, branch number) from the outermost construct inward
            var branches = new List<KeyValuePair<int, int>>();
            var caseLevels = new HashSet<int>();
            var nextConstruct = 0;

            for (var i = 0; i < lines.Length; i++)
            {
                var raw = lines[i];
                var header = NetworkHeader.Match(raw);

                if (header.Success)
                {
                    network = int.Parse(header.Groups[1].Value);
                    language = header.Groups[2].Value;
                    inComment = false;
                    branches.Clear();
                    caseLevels.Clear();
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

                var lad = IsLadLanguage(language);
                var popAfter = 0;

                if (!lad)
                {
                    line = TrackBranches(line, branches, caseLevels, ref nextConstruct, out popAfter);
                }

                var call = line.Length == 0 ? null : lad ? ParseBoxCall(line) : ParseSclCall(line);

                if (call == null)
                {
                    Pop(branches, caseLevels, popAfter);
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
                finding.CallSites.Add((new List<KeyValuePair<int, int>>(branches), lad && line[0] == '[', IsResetCall(lines, i, line)));
                Pop(branches, caseLevels, popAfter);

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

            var repeated = order.Select(k => byKey[k]).Where(f => f.Calls > 1).ToList();

            foreach (var f in repeated)
            {
                f.Unconditional = AnyPairRunsTogether(f.CallSites);
            }

            return repeated;
        }

        private static readonly Regex TriggerArgument = new Regex(@"\b(?:Execute|IN|CLK|Enable|REQ|CU|CD|JogForward|JogBackward)\s*:=\s*([^,)]*)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>A call whose trigger inputs (Execute, IN, CLK, JogForward, ...) are all a literal FALSE: it only resets the instance.</summary>
        private static bool IsResetCall(string[] lines, int index, string first)
        {
            var text = new StringBuilder(first);

            // SCL calls often spread their parameters over several lines
            for (var k = index + 1; k < lines.Length && k <= index + 15 && first.IndexOf(");", StringComparison.Ordinal) < 0; k++)
            {
                text.Append(' ').Append(lines[k].Trim());

                if (lines[k].IndexOf(");", StringComparison.Ordinal) >= 0)
                {
                    break;
                }
            }

            var call = text.ToString();
            var end = call.IndexOf(");", StringComparison.Ordinal);

            var triggers = TriggerArgument.Matches(end < 0 ? call : call.Substring(0, end + 1)).Cast<Match>().ToList();

            return triggers.Count > 0 && triggers.All(m =>
            {
                var value = m.Groups[1].Value.Trim();

                return value.Equals("FALSE", StringComparison.OrdinalIgnoreCase) || value == "0";
            });
        }

        private static bool AnyPairRunsTogether(List<(List<KeyValuePair<int, int>> Branches, bool EnCondition, bool Reset)> sites)
        {
            for (var a = 0; a < sites.Count; a++)
            {
                for (var b = a + 1; b < sites.Count; b++)
                {
                    if (sites[a].EnCondition || sites[b].EnCondition || sites[a].Reset || sites[b].Reset)
                    {
                        continue;
                    }

                    var exclusive = sites[a].Branches.Any(x => sites[b].Branches.Any(y => y.Key == x.Key && y.Value != x.Value));

                    if (!exclusive)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static readonly Regex CaseLabel = new Regex(@"^(?:[0-9A-Za-z_#""\.]+|'[^']*')(?:\s*(?:,|\.\.)\s*(?:[0-9A-Za-z_#""\.]+|'[^']*'))*\s*:(?!=)\s*", RegexOptions.Compiled);

        private static bool StartsWithWord(string line, string word) =>
            line.StartsWith(word, StringComparison.OrdinalIgnoreCase) &&
            (line.Length == word.Length || !(char.IsLetterOrDigit(line[word.Length]) || line[word.Length] == '_'));

        /// <summary>
        /// Updates the IF/CASE branch stack for one SCL line and returns what is left of the line to
        /// parse for a call (a CASE label 'n:' or 'ELSE' is cut off). 'popAfter' = constructs that end on
        /// this line, removed after the line's call is recorded.
        /// </summary>
        private static string TrackBranches(string line, List<KeyValuePair<int, int>> branches, HashSet<int> caseLevels, ref int nextConstruct, out int popAfter)
        {
            popAfter = 0;

            if (StartsWithWord(line, "END_IF") || StartsWithWord(line, "END_CASE"))
            {
                Pop(branches, caseLevels, 1);
                return string.Empty;
            }

            if (StartsWithWord(line, "IF"))
            {
                branches.Add(new KeyValuePair<int, int>(nextConstruct++, 0));
                var then = line.IndexOf("THEN", StringComparison.OrdinalIgnoreCase);
                var rest = then < 0 ? string.Empty : line.Substring(then + 4).Trim();

                if (rest.IndexOf("END_IF", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    popAfter = 1;
                }

                return rest;
            }

            if (StartsWithWord(line, "CASE"))
            {
                branches.Add(new KeyValuePair<int, int>(nextConstruct++, 0));
                caseLevels.Add(branches.Count);
                return string.Empty;
            }

            if (branches.Count == 0)
            {
                return line;
            }

            var top = branches.Count - 1;

            if (StartsWithWord(line, "ELSIF") || StartsWithWord(line, "ELSE"))
            {
                branches[top] = new KeyValuePair<int, int>(branches[top].Key, branches[top].Value + 1);
                var then = StartsWithWord(line, "ELSIF") ? line.IndexOf("THEN", StringComparison.OrdinalIgnoreCase) : 0;
                return then < 0 ? string.Empty : line.Substring(StartsWithWord(line, "ELSIF") ? then + 4 : 4).Trim();
            }

            if (caseLevels.Contains(branches.Count))
            {
                var label = CaseLabel.Match(line);

                if (label.Success)
                {
                    branches[top] = new KeyValuePair<int, int>(branches[top].Key, branches[top].Value + 1);
                    return line.Substring(label.Length).Trim();
                }
            }

            return line;
        }

        private static void Pop(List<KeyValuePair<int, int>> branches, HashSet<int> caseLevels, int count)
        {
            for (var k = 0; k < count && branches.Count > 0; k++)
            {
                caseLevels.Remove(branches.Count);
                branches.RemoveAt(branches.Count - 1);
            }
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
