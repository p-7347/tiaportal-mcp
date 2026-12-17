using System;
using System.Collections.Generic;
using System.Linq;

namespace TiaMcpServer.Siemens
{
    /// <summary>
    /// Reads the indentation-only YAML that TIA Portal writes for WinCC Unified exports
    /// (text lists: '*.hmi.yml'): 'key: value' and 'key:' lines, nested by indentation, '#'
    /// comment lines. No flow style, anchors or block scalars are expected; a line this reader
    /// does not understand is kept as a value of its parent so nothing is silently lost.
    /// </summary>
    public sealed class HmiYamlNode
    {
        public string Key { get; set; } = string.Empty;
        public string? Value { get; set; }
        public List<HmiYamlNode> Children { get; } = new List<HmiYamlNode>();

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
                while (stack.Count > 1 && stack[stack.Count - 1].Indent >= indent)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                var parent = stack[stack.Count - 1].Node;
                if (trimmed.StartsWith("- ", StringComparison.Ordinal))
                {
                    trimmed = trimmed.Substring(2);
                }

                var colon = KeyEnd(trimmed);
                var node = new HmiYamlNode();
                if (colon < 0)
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
