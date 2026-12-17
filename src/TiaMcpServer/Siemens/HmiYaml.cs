using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpServer.Siemens
{
    /// <summary>
    /// Reads the indentation-only YAML that TIA Portal writes for WinCC Unified exports
    /// (text lists: '*.hmi.yml'): 'key: value' and 'key:' lines, nested by indentation, '#'
    /// comment lines, '- value' sequence items (also at the same indentation as their key, as TIA
    /// writes them) and plain values continued on deeper-indented lines (joined with a space).
    /// No flow style, anchors or block scalars are expected.
    /// </summary>
    public sealed class HmiYamlNode
    {
        public string Key { get; set; } = string.Empty;
        public string? Value { get; set; }
        public List<HmiYamlNode> Children { get; } = new List<HmiYamlNode>();

        /// <summary>A '- value' sequence item (Key is empty).</summary>
        public bool IsItem { get; set; }

        /// <summary>The values of the '- value' items below this node, in order.</summary>
        public List<string> Items() => Children.Where(c => c.IsItem).Select(c => c.Value ?? string.Empty).ToList();

        public HmiYamlNode? Child(string key) =>
            Children.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

        public IEnumerable<HmiYamlNode> Descendants()
        {
            foreach (var child in Children)
            {
                yield return child;
                foreach (var below in child.Descendants())
                {
                    yield return below;
                }
            }
        }

        public static HmiYamlNode Parse(string text)
        {
            var root = new HmiYamlNode();
            var stack = new List<(int Indent, HmiYamlNode Node)> { (-1, root) };

            foreach (var raw in text.Replace("\r", string.Empty).Split('\n'))
            {
                var trimmed = raw.TrimStart();
                if (trimmed.Length == 0 || trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    continue;
                }

                var indent = raw.Length - trimmed.Length;
                var item = trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed == "-";
                var last = stack[stack.Count - 1];

                // A plain value continued on the next, deeper line ("MAIN AIR" / "OFF").
                if (!item && stack.Count > 1 && indent > last.Indent && last.Node.Value != null && last.Node.Children.Count == 0)
                {
                    // TIA writes multi-line texts as a literal block ('|-' then the lines): keep the
                    // line breaks. A folded ('>') or plain value joins its lines with a space.
                    if (last.Node._block == null && IsBlockIndicator(last.Node.Value))
                    {
                        last.Node._block = last.Node.Value;
                        last.Node.Value = trimmed.TrimEnd();
                    }
                    else
                    {
                        last.Node.Value += (last.Node._block?.StartsWith("|", StringComparison.Ordinal) == true ? "\n" : " ") + trimmed.TrimEnd();
                    }

                    continue;
                }

                while (stack.Count > 1 &&
                       (stack[stack.Count - 1].Indent > indent ||
                        (stack[stack.Count - 1].Indent == indent && (!item || stack[stack.Count - 1].Node.IsItem))))
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                var parent = stack[stack.Count - 1].Node;
                if (item)
                {
                    trimmed = trimmed.Length > 1 ? trimmed.Substring(2) : string.Empty;
                }

                var colon = KeyEnd(trimmed);
                var node = new HmiYamlNode { IsItem = item };
                if (item || colon < 0)
                {
                    node.Value = Unquote(trimmed);
                }
                else
                {
                    node.Key = Unquote(trimmed.Substring(0, colon).Trim());
                    var value = trimmed.Substring(colon + 1).Trim();
                    node.Value = value.Length == 0 ? null : Unquote(value);
                }

                parent.Children.Add(node);
                stack.Add((indent, node));
            }

            return root;
        }

        private string? _block;

        private static bool IsBlockIndicator(string value) =>
            value == "|" || value == "|-" || value == "|+" || value == ">" || value == ">-" || value == ">+";

        /// <summary>The ': ' or final ':' that ends the key, outside quotes; -1 if none.</summary>
        private static int KeyEnd(string line)
        {
            var quote = '\0';
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                    continue;
                }

                if (c == '"' || c == '\'')
                {
                    quote = c;
                }
                else if (c == ':' && (i == line.Length - 1 || line[i + 1] == ' '))
                {
                    return i;
                }
            }

            return -1;
        }

        private static string Unquote(string value)
        {
            if (value.Length >= 2 && value[0] == '"' && value[value.Length - 1] == '"')
            {
                return value.Substring(1, value.Length - 2).Replace("\\\"", "\"").Replace("\\n", "\n").Replace("\\\\", "\\");
            }

            if (value.Length >= 2 && value[0] == '\'' && value[value.Length - 1] == '\'')
            {
                return value.Substring(1, value.Length - 2).Replace("''", "'");
            }

            return value;
        }
    }
}
