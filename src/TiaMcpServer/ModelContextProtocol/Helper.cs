using Siemens.Engineering;
using Siemens.Engineering.SW.Blocks;
using System;
using System.Collections.Generic;

namespace TiaMcpServer.ModelContextProtocol
{
    public class Helper
    {
        /// <summary>
        /// An empty namespace or header name is left out of block and type entries (null is not
        /// serialized): on a PLC with 800 blocks '"namespace":"","headerName":""' alone was 25k characters.
        /// </summary>
        public static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;

        /// <summary>Attributes a block reply already carries as its own fields (name, language, ...).</summary>
        public static readonly HashSet<string> BlockFields = new(StringComparer.Ordinal)
        {
            "Name", "Namespace", "ProgrammingLanguage", "MemoryLayout", "IsConsistent", "HeaderName", "ModifiedDate", "IsKnowHowProtected"
        };

        /// <summary>Attributes a PLC data type reply already carries as its own fields.</summary>
        public static readonly HashSet<string> TypeFields = new(StringComparer.Ordinal)
        {
            "Name", "Namespace", "IsConsistent", "ModifiedDate", "IsKnowHowProtected"
        };

        /// <summary>
        /// Every Openness attribute of 'obj'; names in 'skip' are left out because the reply already
        /// has them as fields (about a quarter of a block's list, repeated per block in GetBlocks).
        /// </summary>
        public static List<Attribute> GetAttributeList(IEngineeringObject obj, ISet<string>? skip = null)
        {
            var attributes = new List<Attribute>();

            if (obj != null)
            {
                foreach (var attr in obj.GetAttributeInfos())
                {
                    if (skip != null && skip.Contains(attr.Name))
                    {
                        continue;
                    }

                    var entry = new Attribute
                    {
                        Name = attr.Name,
                        AccessMode = Enum.GetName(typeof(EngineeringAttributeAccessMode), attr.AccessMode)
                    };

                    // A write-only attribute cannot be read, and some readable ones throw for one
                    // object only (missing option package, an attribute that does not apply to this
                    // device item). One such attribute used to fail the whole reply; now it is listed
                    // with its reason and the rest of the list is still returned.
                    if (attr.AccessMode == EngineeringAttributeAccessMode.Write || attr.AccessMode == EngineeringAttributeAccessMode.None)
                    {
                        entry.Error = "not readable";
                    }
                    else
                    {
                        try
                        {
                            entry.Value = SanitizeAttributeValue(obj.GetAttribute(attr.Name));
                        }
                        catch (Exception ex)
                        {
                            entry.Error = ShortReason(ex);
                        }
                    }

                    attributes.Add(entry);
                }
            }

            return attributes;
        }

        /// <summary>First line of an exception message, at most 200 characters.</summary>
        private static string ShortReason(Exception ex)
        {
            var text = (ex.InnerException ?? ex).Message ?? ex.GetType().Name;
            var cut = text.IndexOfAny(new[] { '\r', '\n' });
            if (cut >= 0)
            {
                text = text.Substring(0, cut);
            }

            return text.Length > 200 ? text.Substring(0, 200) : text;
        }

        // Some attribute values coming back from Openness aren't JSON-serializable as-is (e.g. a
        // COM-wrapped object reference rather than a plain value) - that throws deep inside the
        // MCP SDK's own response serialization, AFTER the tool method has already returned
        // normally, so it can't be caught by a try/catch around the tool body. Live-tested: this
        // broke GetSubnets on a real project (an attribute value no device's attributes happened
        // to hit). Only widen this allow-list for types verified to serialize safely - everything
        // else degrades to its string form rather than risking the same failure elsewhere.
        internal static object? SanitizeAttributeValue(object? value)
        {
            switch (value)
            {
                case null:
                case string:
                case bool:
                case byte:
                case sbyte:
                case short:
                case ushort:
                case int:
                case uint:
                case long:
                case ulong:
                case float:
                case double:
                case decimal:
                case DateTime:
                case DateTimeOffset:
                case Guid:
                    return value;
                case Enum e:
                    return e.ToString();
                case MultilingualText mlt:
                    return FirstText(mlt);
                default:
                    return value.ToString();
            }
        }

        /// <summary>
        /// First available translation of a MultilingualText (tag and constant comments), or
        /// null when the text has no items. Openness returns one item per project language.
        /// </summary>
        public static string? FirstText(MultilingualText? text)
        {
            if (text == null)
            {
                return null;
            }

            foreach (var item in text.Items)
            {
                return item.Text;
            }

            return null;
        }
    }
}
