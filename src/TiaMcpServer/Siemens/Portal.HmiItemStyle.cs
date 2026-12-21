using Siemens.Engineering;
using Siemens.Engineering.HmiUnified.UI.Base;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Static properties of WinCC Unified screen items (colors, borders, fonts, formats, ...):
        // listing them, setting them by name on one or many items, and copying one item's style to
        // others.
        //
        // Callers: GetHmiScreenItemProperties, SetHmiScreenItemProperties and CopyHmiItemStyle in
        // McpServer.HmiItemStyle.cs. Affected API: additive. Writes one JSON backup per write call
        // with the previous values.
        //
        // Openness exposes every property generically (GetAttributeInfos/GetAttribute/SetAttribute),
        // so properties are named as TIA Portal's property list names them ('BackColor',
        // 'OutputFormat'); a property of a part object is reached with a dot ('Font.Size',
        // 'Border.Color'). Values are given as text and converted to the property's own type, read
        // from its current value. As in the other HMI write tools, everything is resolved and
        // converted before the first write, because a failed write inside the tool's transaction
        // makes TIA Portal refuse the whole commit.

        private const int ItemPropertyDepth = 2;

        /// <summary>Properties a style copy leaves alone unless they are named: identity, place and content.</summary>
        private static readonly HashSet<string> StyleExcluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Name", "Left", "Top", "Width", "Height", "TabIndex", "ContainedType", "ProcessValue",
            "Text", "ToolTipText", "Visible", "Enabled", "Authorization", "ScreenName", "Screen",
            // The style class names the item type (HmiRectangle, HmiTextBox); copying it across kinds breaks the look.
            "StyleItemClass"
        };

        public sealed class HmiItemPropertyInfo
        {
            /// <summary>'BackColor', or 'Font.Size' for a property of a part object.</summary>
            public string Name { get; set; } = string.Empty;

            /// <summary>Colors as '#RRGGBB' ('#AARRGGBB' when not opaque), texts as plain text in the first language.</summary>
            public string? Value { get; set; }

            /// <summary>Color, Boolean, Int32, Single, String, Text, or the enum's name.</summary>
            public string Type { get; set; } = string.Empty;

            /// <summary>Allowed values of an enum property.</summary>
            public List<string>? Values { get; set; }
        }

        public sealed class HmiItemPropertyChange
        {
            public string Item { get; set; } = string.Empty;
            public string Property { get; set; } = string.Empty;
            public string? Before { get; set; }
            public string? After { get; set; }
        }

        public sealed class HmiItemPropertyResult
        {
            public List<HmiItemPropertyChange> Changes { get; set; } = new List<HmiItemPropertyChange>();

            /// <summary>Items the call touched (also those already having every value).</summary>
            public List<string> Items { get; set; } = new List<string>();

            /// <summary>Properties not copied to an item, with the reason (style copy only).</summary>
            public List<string> Skipped { get; set; } = new List<string>();

            public string? Backup { get; set; }
            public string? BackupWarning { get; set; }
        }

        /// <summary>One planned write: resolved and converted, not yet applied.</summary>
        private sealed class ItemPropertyWrite
        {
            public string Item { get; set; } = string.Empty;
            public string Path { get; set; } = string.Empty;
            public IEngineeringObject Owner { get; set; } = null!;
            public string Attribute { get; set; } = string.Empty;
            public object? Before { get; set; }
            public object? Value { get; set; }

            /// <summary>Plain text for a multilingual text property (written to every language).</summary>
            public string? Text { get; set; }
        }

        #region read

        public List<HmiItemPropertyInfo> GetHmiScreenItemProperties(string softwarePath, string screenName, string itemName, string regexName = "")
        {
            return Operation.Run(_logger, nameof(GetHmiScreenItemProperties), PortalErrorCode.NotFound,
                () =>
                {
                    var item = RequireHmiScreenItem(softwarePath, screenName, itemName);
                    var regex = ItemPropertyRegex(regexName);
                    var list = new List<HmiItemPropertyInfo>();

                    foreach (var (path, value) in ReadItemProperties(item, string.Empty, ItemPropertyDepth, listing: true, openLists: regex))
                    {
                        if (regex != null && !regex.IsMatch(path))
                        {
                            continue;
                        }

                        list.Add(new HmiItemPropertyInfo
                        {
                            Name = path,
                            Value = PropertyText(value),
                            Type = PropertyTypeName(value),
                            Values = value != null && value.GetType().IsEnum ? SettableEnumNames(path, value.GetType()) : null
                        });
                    }

                    return list;
                },
                ("softwarePath", softwarePath), ("screenName", screenName), ("itemName", itemName));
        }

        /// <summary>Every writable plain value, text and part-object property, as (path, value).</summary>
        private static IEnumerable<(string Path, object? Value)> ReadItemProperties(IEngineeringObject source, string prefix, int depth,
            bool listing = false, Regex? openLists = null)
        {
            IList<EngineeringAttributeInfo> infos;

            try
            {
                infos = source.GetAttributeInfos();
            }
            catch (Exception)
            {
                yield break;
            }

            var readable = infos.Where(i => i.AccessMode != EngineeringAttributeAccessMode.None && i.AccessMode != EngineeringAttributeAccessMode.Write)
                .OrderBy(i => i.Name, StringComparer.Ordinal).ToList();
            var reads = BulkAttributes.Get(source, readable.Select(i => i.Name).ToList());

            for (var index = 0; index < readable.Count; index++)
            {
                var info = readable[index];

                if (reads[index].Error != null)
                {
                    continue;
                }

                var value = reads[index].Value;

                var path = prefix + info.Name;

                if (value is MultilingualText)
                {
                    yield return (path, value);
                }
                else if (value != null && IsPlainValue(value))
                {
                    if (info.AccessMode == EngineeringAttributeAccessMode.ReadWrite)
                    {
                        yield return (path, value);
                    }
                }
                else if (value is IEngineeringObject part && value is not IEnumerable && depth > 0)
                {
                    foreach (var nested in ReadItemProperties(part, path + ".", depth - 1, listing, openLists))
                    {
                        yield return nested;
                    }
                }
            }

            if (!listing)
            {
                yield break;
            }

            // Lists of part objects (a toolbar's Elements, an alarm control's columns): shown as a
            // count unless regexName matches the list's path, then element by element as
            // 'ToolBar.Elements[4].Visible', the name 'SetHmiScreenItemProperties' takes.
            foreach (var (name, elements) in PartLists(source))
            {
                var path = prefix + name;

                // with a regexName every element is read and the caller's filter picks the lines,
                // so 'ToolBar.Elements.*Visible' works as well as 'Elements'
                if (openLists == null)
                {
                    yield return (path, new PartListSummary(elements.Count));
                    continue;
                }

                // 33 toolbar elements x 20 properties is ~700 lines: without '[' in regexName
                // ('Elements\[4\]') only the properties people set on elements are shown
                var full = openLists.ToString().Contains("[");

                for (var i = 0; i < elements.Count; i++)
                {
                    foreach (var nested in ReadItemProperties(elements[i], $"{path}[{i}].", Math.Max(0, depth - 1), listing, openLists))
                    {
                        if (full || ElementSummary.Contains(nested.Path.Substring(nested.Path.LastIndexOf('.') + 1)))
                        {
                            yield return nested;
                        }
                    }
                }
            }
        }

        /// <summary>The element properties listed when regexName opens a list without naming an element.</summary>
        private static readonly HashSet<string> ElementSummary = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Visible", "Enabled", "Width", "Text", "ToolTipText", "Authorization", "Key", "AlarmBlock", "AlarmStatisticBlock"
        };

        /// <summary>Stands for a list of part objects in 'GetHmiScreenItemProperties' when its elements are not shown.</summary>
        private sealed class PartListSummary
        {
            public PartListSummary(int count) => Count = count;
            public int Count { get; }
        }

        /// <summary>Compositions that hold none of what the item tools handle elsewhere (dynamizations, events, screen items).</summary>
        private static readonly HashSet<string> NotPartLists = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Dynamizations", "EventHandlers", "PropertyEventHandlers", "ScreenItems", "Layers", "Interface"
        };

        /// <summary>The non-empty lists of part objects of an item or part, e.g. ToolBar's 'Elements'.</summary>
        internal static List<(string Name, List<IEngineeringObject> Elements)> PartLists(IEngineeringObject source)
        {
            var lists = new List<(string, List<IEngineeringObject>)>();
            IEnumerable<EngineeringCompositionInfo> infos;

            try
            {
                infos = source.GetCompositionInfos();
            }
            catch (Exception)
            {
                return lists;
            }

            foreach (var info in infos)
            {
                if (NotPartLists.Contains(info.Name))
                {
                    continue;
                }

                try
                {
                    if (source.GetComposition(info.Name) is IEnumerable composition)
                    {
                        var elements = composition.OfType<IEngineeringObject>().ToList();

                        if (elements.Count > 0)
                        {
                            lists.Add((info.Name, elements));
                        }
                    }
                }
                catch (Exception)
                {
                    // a composition Openness cannot enumerate is left out
                }
            }

            return lists;
        }

        private static string? PropertyText(object? value) => value switch
        {
            PartListSummary list => $"{list.Count} element(s); pass a regexName that matches this name to list them",
            MultilingualText text => PlainText(text.Items.Select(i => i.Text).FirstOrDefault(t => !string.IsNullOrEmpty(t))),
            _ => ValueText(value)
        };

        private static string PropertyTypeName(object? value) => value switch
        {
            null => "Unknown",
            PartListSummary => "List",
            System.Drawing.Color => "Color",
            MultilingualText => "Text",
            _ => value.GetType().Name
        };

        private static Regex? ItemPropertyRegex(string pattern)
        {
            if (string.IsNullOrEmpty(pattern))
            {
                return null;
            }

            try
            {
                return new Regex(pattern, RegexOptions.IgnoreCase);
            }
            catch (ArgumentException ex)
            {
                throw new PortalException(PortalErrorCode.InvalidParams, $"'{pattern}' is not a valid regular expression: {ex.Message}", null, ex);
            }
        }

        #endregion

        #region write

        /// <param name="itemNames">Item names; with 'itemRegex' empty these are the items changed.</param>
        /// <param name="itemRegex">Regular expression over the item names, added to 'itemNames'.</param>
        /// <param name="properties">Property path to value text, e.g. 'BackColor' = '#FFFFFF', 'Font.Size' = '20'.</param>
        public HmiItemPropertyResult SetHmiScreenItemProperties(string softwarePath, string screenName, IReadOnlyList<string> itemNames,
            string itemRegex, IReadOnlyList<KeyValuePair<string, string>> properties, string toolName)
        {
            return Operation.Run(_logger, nameof(SetHmiScreenItemProperties), PortalErrorCode.InvalidParams,
                () =>
                {
                    if (properties.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            "'properties' is empty. Give a JSON object such as {\"BackColor\":\"#FFFFFF\",\"Font.Size\":\"20\"}.");
                    }

                    var screen = RequireHmiScreen(RequireHmiSoftware(softwarePath), screenName);
                    var items = SelectHmiItems(screen, screenName, itemNames, itemRegex);
                    var problems = new List<string>();
                    var writes = new List<ItemPropertyWrite>();

                    foreach (var item in items)
                    {
                        foreach (var pair in properties)
                        {
                            var write = ResolveItemProperty(item, pair.Key, out var problem);

                            if (write == null)
                            {
                                problems.Add(problem!);
                                continue;
                            }

                            try
                            {
                                if (write.Before is MultilingualText)
                                {
                                    write.Text = pair.Value;
                                }
                                else
                                {
                                    write.Value = ConvertPropertyValue(NormalizeColorText(pair.Value, write.Before), write.Before!.GetType(), $"{item.Name}.{pair.Key}");
                                }
                            }
                            catch (PortalException pex)
                            {
                                problems.Add(pex.Message);
                                continue;
                            }

                            writes.Add(write);
                        }
                    }

                    ThrowIfProblems(problems, "Nothing was changed");

                    return ApplyItemPropertyWrites(writes, items.Select(i => i.Name).ToList(), new List<string>(), softwarePath, screenName, toolName);
                },
                ("softwarePath", softwarePath), ("screenName", screenName));
        }

        /// <param name="properties">Property paths to copy; empty copies every style property (not position, size, name, texts or bindings).</param>
        /// <param name="targetScreenName">Screen of the targets; empty means the source item's screen.</param>
        public HmiItemPropertyResult CopyHmiItemStyle(string softwarePath, string screenName, string sourceItem, IReadOnlyList<string> targetNames,
            string targetRegex, IReadOnlyList<string> properties, string targetScreenName, string toolName)
        {
            return Operation.Run(_logger, nameof(CopyHmiItemStyle), PortalErrorCode.InvalidParams,
                () =>
                {
                    var hmi = RequireHmiSoftware(softwarePath);
                    var source = RequireHmiScreen(hmi, screenName).ScreenItems.Find(sourceItem)
                        ?? throw new PortalException(PortalErrorCode.NotFound,
                            $"Screen '{screenName}' has no item named '{sourceItem}'. Use 'GetHmiScreenItems' to list them.");

                    var targetScreen = string.IsNullOrWhiteSpace(targetScreenName) ? screenName : targetScreenName.Trim();
                    var targets = SelectHmiItems(RequireHmiScreen(hmi, targetScreen), targetScreen, targetNames, targetRegex)
                        .Where(t => !(targetScreen == screenName && t.Name == source.Name))
                        .ToList();

                    if (targets.Count == 0)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "No target item other than the source itself.");
                    }

                    // The source values: every style property, or exactly the named ones.
                    var sourceValues = ReadItemProperties(source, string.Empty, ItemPropertyDepth)
                        .Where(p => p.Value != null && p.Value is not MultilingualText)
                        .ToDictionary(p => p.Path, p => p.Value!, StringComparer.OrdinalIgnoreCase);

                    List<string> paths;

                    if (properties.Count > 0)
                    {
                        var unknown = properties.Where(p => !sourceValues.ContainsKey(p)).ToList();

                        if (unknown.Count > 0)
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams,
                                $"'{sourceItem}' has no writable property {string.Join(", ", unknown.Select(u => $"'{u}'"))}. " +
                                "'GetHmiScreenItemProperties' lists the names.");
                        }

                        paths = properties.Select(p => sourceValues.Keys.First(k => string.Equals(k, p, StringComparison.OrdinalIgnoreCase))).ToList();
                    }
                    else
                    {
                        paths = sourceValues.Keys.Where(k => !StyleExcluded.Contains(k.Split('.')[0])).ToList();
                    }

                    var writes = new List<ItemPropertyWrite>();
                    var skipped = new List<string>();

                    foreach (var target in targets)
                    {
                        var missing = new List<string>();

                        foreach (var path in paths)
                        {
                            var write = ResolveItemProperty(target, path, out _);

                            if (write == null || write.Before == null || write.Before.GetType() != sourceValues[path].GetType())
                            {
                                // A different item kind simply lacks some properties.
                                missing.Add(path);
                                continue;
                            }

                            write.Value = sourceValues[path];
                            writes.Add(write);
                        }

                        if (missing.Count > 0)
                        {
                            skipped.Add($"{target.Name}: {string.Join(", ", missing)}");
                        }
                    }

                    return ApplyItemPropertyWrites(writes, targets.Select(t => t.Name).ToList(), skipped, softwarePath, targetScreen, toolName);
                },
                ("softwarePath", softwarePath), ("screenName", screenName), ("sourceItem", sourceItem));
        }

        private List<HmiScreenItemBase> SelectHmiItems(global::Siemens.Engineering.HmiUnified.UI.Screens.HmiScreen screen, string screenName,
            IReadOnlyList<string> names, string regexPattern)
        {
            var regex = ItemPropertyRegex(regexPattern);
            var result = new List<HmiScreenItemBase>();
            var missing = new List<string>();

            foreach (var name in names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.Ordinal))
            {
                var item = screen.ScreenItems.Find(name);

                if (item == null)
                {
                    missing.Add(name);
                }
                else
                {
                    result.Add(item);
                }
            }

            if (missing.Count > 0)
            {
                throw new PortalException(PortalErrorCode.NotFound,
                    $"Screen '{screenName}' has no item {string.Join(", ", missing.Select(m => $"'{m}'"))}. Use 'GetHmiScreenItems' to list them.");
            }

            if (regex != null)
            {
                foreach (var item in screen.ScreenItems)
                {
                    if (item != null && regex.IsMatch(item.Name) && !result.Contains(item))
                    {
                        result.Add(item);
                    }
                }
            }

            if (result.Count == 0)
            {
                throw new PortalException(PortalErrorCode.InvalidParams,
                    regex == null
                        ? "No item given. Name the items, or give a regular expression over their names."
                        : $"No item on screen '{screenName}' matches '{regexPattern}'.");
            }

            return result;
        }

        /// <summary>
        /// The enum's names, without the ones TIA Portal refuses to set: Font.Weight lists Light and
        /// SemiBold, but a write answers "assign the property as Bold or Normal" (field report 2026-11-17).
        /// </summary>
        private static List<string> SettableEnumNames(string path, Type type)
        {
            var names = Enum.GetNames(type).ToList();

            if (path.EndsWith("Font.Weight", StringComparison.OrdinalIgnoreCase) && names.Contains("Normal") && names.Contains("Bold"))
            {
                names.RemoveAll(n => n == "Light" || n == "SemiBold");
            }

            return names;
        }

        /// <summary>Walks 'Font.Size' down to its owner; null with the reason when a step does not exist or is not writable.</summary>
        private static ItemPropertyWrite? ResolveItemProperty(HmiScreenItemBase item, string path, out string? problem) =>
            ResolveObjectProperty(item, item.Name, KindOf(item), path, out problem);

        /// <summary>As ResolveItemProperty, for any UI object (a screen item, or a screen itself for UpdateHmiScreen).</summary>
        private static ItemPropertyWrite? ResolveObjectProperty(IEngineeringObject root, string rootName, string rootKind, string path, out string? problem)
        {
            problem = null;
            var parts = path.Split('.').Select(p => p.Trim()).ToArray();

            if (parts.Any(string.IsNullOrEmpty))
            {
                problem = $"'{path}' is not a property name.";
                return null;
            }

            IEngineeringObject owner = root;

            for (var i = 0; i < parts.Length - 1; i++)
            {
                object? next;

                var indexed = Regex.Match(parts[i], @"^(\w+)\s*\[\s*(\d+)\s*\]$");

                if (indexed.Success)
                {
                    // 'Elements[4]': element 4 of a list of part objects, counted from 0 as TIA Portal shows it
                    var elements = PartLists(owner).FirstOrDefault(l => string.Equals(l.Name, indexed.Groups[1].Value, StringComparison.OrdinalIgnoreCase)).Elements;
                    var index = int.Parse(indexed.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);

                    if (elements == null || index >= elements.Count)
                    {
                        problem = $"{rootName}: '{string.Join(".", parts.Take(i + 1))}' does not exist" +
                                  (elements == null ? "." : $" (the list has {elements.Count} element(s), counted from 0).") +
                                  " 'GetHmiScreenItemProperties' with a regexName matching the list shows the elements.";
                        return null;
                    }

                    owner = elements[index];
                    continue;
                }

                try
                {
                    next = owner.GetAttribute(parts[i]);
                }
                catch (Exception)
                {
                    next = null;
                }

                if (next is not IEngineeringObject part || next is IEnumerable)
                {
                    problem = $"{rootName}: '{string.Join(".", parts.Take(i + 1))}' is not a part object of a {rootKind}. 'GetHmiScreenItemProperties' lists the names.";
                    return null;
                }

                owner = part;
            }

            var attribute = parts[parts.Length - 1];
            EngineeringAttributeInfo? info;

            try
            {
                info = owner.GetAttributeInfos().FirstOrDefault(a => string.Equals(a.Name, attribute, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception)
            {
                info = null;
            }

            if (info == null)
            {
                problem = $"{rootName}: a {rootKind} has no property '{path}'. 'GetHmiScreenItemProperties' lists the names.";
                return null;
            }

            object? before;

            try
            {
                before = owner.GetAttribute(info.Name);
            }
            catch (Exception ex)
            {
                problem = $"{rootName}.{path}: not readable ({Operation.DescribeChain(ex)}).";
                return null;
            }

            if (before is MultilingualText)
            {
                // Texts are changed through their items, so the attribute itself may be read-only.
            }
            else if (info.AccessMode != EngineeringAttributeAccessMode.ReadWrite)
            {
                problem = $"{rootName}.{path} is read-only.";
                return null;
            }
            else if (before == null || !IsPlainValue(before))
            {
                problem = $"{rootName}.{path} holds {(before == null ? "no value" : before.GetType().Name)}, which this tool cannot set.";
                return null;
            }

            return new ItemPropertyWrite { Item = rootName, Path = string.Join(".", parts), Owner = owner, Attribute = info.Name, Before = before };
        }

        /// <summary>Accepts 'R, G, B' and 'A, R, G, B' for colors as well (the classic WinCC notation).</summary>
        private static string NormalizeColorText(string text, object? current)
        {
            if (current is not System.Drawing.Color)
            {
                return text;
            }

            var parts = text.Split(',').Select(p => p.Trim()).ToArray();

            if ((parts.Length == 3 || parts.Length == 4) && parts.All(p => byte.TryParse(p, out _)))
            {
                var bytes = parts.Select(byte.Parse).ToArray();
                return parts.Length == 3
                    ? $"#{bytes[0]:X2}{bytes[1]:X2}{bytes[2]:X2}"
                    : $"#{bytes[0]:X2}{bytes[1]:X2}{bytes[2]:X2}{bytes[3]:X2}";
            }

            return text;
        }

        private HmiItemPropertyResult ApplyItemPropertyWrites(List<ItemPropertyWrite> writes, List<string> items, List<string> skipped,
            string softwarePath, string screenName, string toolName)
        {
            var result = new HmiItemPropertyResult { Items = items, Skipped = skipped };

            var changing = writes.Where(w => w.Text != null
                    ? !string.Equals(PropertyText(w.Before), PlainText(w.Text) ?? string.Empty, StringComparison.Ordinal)
                    : !Equals(w.Before, w.Value))
                .ToList();

            if (changing.Count == 0)
            {
                return result;
            }

            var before = changing.Select(w => new { item = w.Item, property = w.Path, value = PropertyText(w.Before) }).ToList();
            var json = JsonSerializer.Serialize(new { softwarePath, screenName, properties = before }, new JsonSerializerOptions { WriteIndented = true });
            var backup = WriteBackup(toolName, $"HMI screen {screenName}", true, file => System.IO.File.WriteAllText(file.FullName, json), "json");
            result.Backup = backup.Path;
            result.BackupWarning = backup.Warning;

            foreach (var write in changing)
            {
                if (write.Text != null)
                {
                    SetHmiText((MultilingualText)write.Before!, write.Text);
                }
                else
                {
                    write.Owner.SetAttribute(write.Attribute, write.Value);
                }

                object? after;

                try
                {
                    after = write.Owner.GetAttribute(write.Attribute);
                }
                catch (Exception)
                {
                    after = write.Value;
                }

                result.Changes.Add(new HmiItemPropertyChange
                {
                    Item = write.Item,
                    Property = write.Path,
                    Before = write.Text != null ? before[changing.IndexOf(write)].value : PropertyText(write.Before),
                    After = PropertyText(after)
                });
            }

            return result;
        }

        #endregion
    }
}
