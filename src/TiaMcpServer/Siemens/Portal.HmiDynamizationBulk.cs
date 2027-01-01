using Siemens.Engineering.HmiUnified.UI.Base;
using Siemens.Engineering.HmiUnified.UI.Dynamization;
using Siemens.Engineering.HmiUnified.UI.Dynamization.Flashing;
using Siemens.Engineering.HmiUnified.UI.Dynamization.Tag;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // SetHmiTagDynamizations: the same property of many items of one screen follows a tag per
        // item, e.g. 50 status lamps 'L_U6_0'..'L_U10_9' each bound to its own status tag with one
        // shared color table. TIA Portal's multi-select edit writes the whole dynamization, tag
        // included, to every selected item, so per-item tags have to be bound one by one; this
        // does it from a name rule (item name regex groups -> tag name) or an explicit list.
        //
        // Every item is checked before the first write (item exists, no other kind of dynamization
        // on the property, mapping values fit the property type); one problem changes nothing.
        // The previous dynamizations go to one .json backup. The writes run in the tool's single
        // transaction; past the time budget the call stops after the current item, keeps what it
        // wrote and lists the items left, so the caller repeats the call for those.

        public sealed class HmiBulkDynamizationItem
        {
            public string Item { get; set; } = string.Empty;
            public string? TagBefore { get; set; }
            public string? Tag { get; set; }

            /// <summary>Mapping entries after the write (or planned, in a preview).</summary>
            public int? MappingEntries { get; set; }
        }

        public sealed class HmiBulkDynamizationResult
        {
            public List<HmiBulkDynamizationItem> Items { get; set; } = new List<HmiBulkDynamizationItem>();
            public List<string>? NotDone { get; set; }
            public List<string>? MissingTags { get; set; }
            public string? StoppedReason { get; set; }
            public long ElapsedMs { get; set; }
            public long WriteMs { get; set; }
            public BackupResult Backup { get; set; } = new BackupResult();
        }

        private sealed class BulkTarget
        {
            public HmiScreenItemBase Item = null!;
            public DynamizationBase? Existing;
            public string? Tag;
            public List<RangeEntrySpec>? Entries;
        }

        /// <param name="itemRegex">Regular expression over the item names; its groups feed 'tagName' ($1, ${name}).</param>
        /// <param name="itemTags">Explicit item -> tag pairs instead of a regex (tag may be empty to keep it).</param>
        /// <param name="tagName">Tag name, with $1/${name} taken from 'itemRegex'; empty keeps each item's bound tag.</param>
        /// <param name="mappingFromItem">Item whose mapping table for the same property is copied to every item.</param>
        public HmiBulkDynamizationResult SetHmiTagDynamizations(
            string softwarePath, string screenName, string propertyName,
            string? itemRegex, IReadOnlyList<(string Item, string? Tag)>? itemTags, string? tagName,
            string? mapping, string? formula, string? mappingMode, string? mappingFromItem,
            bool preview, TimeSpan budget, string toolName)
        {
            return Operation.Run(_logger, nameof(SetHmiTagDynamizations), PortalErrorCode.InvalidParams,
                () =>
                {
                    var clock = Stopwatch.StartNew();
                    RequireText(propertyName, "propertyName");

                    var hasRegex = !string.IsNullOrWhiteSpace(itemRegex);
                    var hasList = itemTags != null && itemTags.Count > 0;
                    if (hasRegex == hasList)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "Give the items either by 'itemRegex' or by 'items' (not both, not neither).");
                    }

                    var sources = new[] { mapping, formula, mappingFromItem }.Count(x => !string.IsNullOrEmpty(x));
                    if (sources > 1)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "Pass only one of 'mapping', 'formula' and 'mappingFromItem'.");
                    }

                    var mode = string.IsNullOrWhiteSpace(mappingMode) ? "replace" : mappingMode!.Trim().ToLowerInvariant();
                    if (mode != "replace" && mode != "add" && mode != "remove")
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, $"Unknown mappingMode '{mappingMode}': use 'replace' (default), 'add' or 'remove'.");
                    }

                    if (mode != "replace" && string.IsNullOrEmpty(mapping))
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, $"mappingMode '{mode}' needs 'mapping' with the entries to {mode}.");
                    }

                    var hmi = RequireHmiSoftware(softwarePath);
                    var screen = RequireHmiScreen(hmi, screenName);

                    // The items and their tags.
                    var pairs = new List<(HmiScreenItemBase Item, string? Tag)>();
                    var problems = new List<string>();

                    if (hasRegex)
                    {
                        Regex regex;
                        try
                        {
                            regex = new Regex(itemRegex!);
                        }
                        catch (ArgumentException ex)
                        {
                            throw new PortalException(PortalErrorCode.InvalidParams, $"itemRegex '{itemRegex}' is not a valid regular expression: {ex.Message}");
                        }

                        foreach (var item in screen.ScreenItems)
                        {
                            var match = regex.Match(item.Name);
                            if (!match.Success)
                            {
                                continue;
                            }

                            pairs.Add((item, string.IsNullOrWhiteSpace(tagName) ? null : match.Result(tagName!.Trim())));
                        }

                        if (pairs.Count == 0)
                        {
                            throw new PortalException(PortalErrorCode.NotFound,
                                $"No item of screen '{screenName}' matches '{itemRegex}'. 'GetHmiScreenItems' lists them.");
                        }
                    }
                    else
                    {
                        foreach (var (name, tag) in itemTags!)
                        {
                            var item = screen.ScreenItems.Find(name.Trim());
                            if (item == null)
                            {
                                problems.Add($"'{name}': no such item");
                                continue;
                            }

                            pairs.Add((item, string.IsNullOrWhiteSpace(tag) ? (string.IsNullOrWhiteSpace(tagName) ? null : tagName!.Trim()) : tag!.Trim()));
                        }
                    }

                    // The shared mapping: copied from an item, or parsed per item (value type may differ).
                    List<RangeEntrySpec>? copied = null;
                    if (!string.IsNullOrEmpty(mappingFromItem))
                    {
                        copied = CopyRangeEntries(screen.ScreenItems.Find(mappingFromItem!.Trim())
                            ?? throw new PortalException(PortalErrorCode.NotFound, $"mappingFromItem: screen '{screenName}' has no item '{mappingFromItem}'."),
                            propertyName);
                    }

                    var targets = new List<BulkTarget>();
                    foreach (var (item, tag) in pairs)
                    {
                        try
                        {
                            var existing = RequireReplaceable(item, propertyName, DynamizationType.Tag);
                            if (tag == null && existing == null)
                            {
                                problems.Add($"'{item.Name}': has no tag dynamization on '{propertyName}' yet, so it needs a tag");
                                continue;
                            }

                            var entries = copied
                                ?? (string.IsNullOrEmpty(mapping) ? null : ParseRangeMapping(mapping!, PropertyValueType(item, propertyName, existing), requireValue: mode != "remove"));

                            if (mode == "remove")
                            {
                                var current = (existing as TagDynamization)?.ValueConverter?.MappingTable?.Entries.OfType<MappingTableEntryRange>().ToList()
                                              ?? new List<MappingTableEntryRange>();
                                if (entries!.Any(e => !current.Any(c => SameBound(c.From, e.From) && SameBound(c.To, e.To))))
                                {
                                    problems.Add($"'{item.Name}': not every given from/to is in its mapping table");
                                    continue;
                                }
                            }

                            targets.Add(new BulkTarget { Item = item, Existing = existing, Tag = tag, Entries = entries });
                        }
                        catch (PortalException ex)
                        {
                            problems.Add($"'{item.Name}': {ex.Message}");
                        }
                    }

                    ThrowIfProblems(problems, "Nothing was changed");

                    var result = new HmiBulkDynamizationResult();

                    var missing = targets.Where(t => t.Tag != null && hmi.Tags.Find(t.Tag) == null).Select(t => t.Tag!).Distinct().ToList();
                    if (missing.Count > 0)
                    {
                        result.MissingTags = missing;
                    }

                    if (preview)
                    {
                        result.Items = targets.Select(t => new HmiBulkDynamizationItem
                        {
                            Item = t.Item.Name,
                            TagBefore = (t.Existing as TagDynamization)?.Tag,
                            Tag = t.Tag ?? (t.Existing as TagDynamization)?.Tag,
                            MappingEntries = t.Entries == null ? CurrentEntryCount(t.Existing) : (mode == "replace" ? t.Entries.Count : (int?)null)
                        }).ToList();
                        result.ElapsedMs = clock.ElapsedMilliseconds;
                        return result;
                    }

                    // One backup for all items, before the first write.
                    var previous = targets.Where(t => t.Existing != null)
                        .Select(t => new { Item = t.Item.Name, Dynamization = DescribeDynamization(t.Existing!) })
                        .ToList();
                    if (previous.Count > 0)
                    {
                        var json = System.Text.Json.JsonSerializer.Serialize(new { Screen = screenName, Property = propertyName, Items = previous },
                            new System.Text.Json.JsonSerializerOptions
                            {
                                WriteIndented = true,
                                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
                            });
                        result.Backup = WriteBackup(toolName, $"{screenName}/{targets.Count} items/{propertyName}", true,
                            file => System.IO.File.WriteAllText(file.FullName, json), "json");
                    }

                    var writeClock = Stopwatch.StartNew();
                    for (var i = 0; i < targets.Count; i++)
                    {
                        if (i > 0 && clock.Elapsed > budget)
                        {
                            result.NotDone = targets.Skip(i).Select(t => t.Item.Name).ToList();
                            result.StoppedReason = $"time budget of {budget.TotalSeconds:0} s reached after {i} of {targets.Count} items; the {i} written stay. Call again for the rest (e.g. 'items' with the names in 'notDone'). Open the screen tab in TIA Portal first: tag binding is several times faster then";
                            break;
                        }

                        var target = targets[i];
                        var before = (target.Existing as TagDynamization)?.Tag;
                        WriteTagDynamization(target.Item, propertyName, target.Existing, target.Tag, target.Entries, formula, mode);

                        var now = target.Item.Dynamizations.Find(propertyName) as TagDynamization;
                        result.Items.Add(new HmiBulkDynamizationItem
                        {
                            Item = target.Item.Name,
                            TagBefore = before,
                            Tag = now?.Tag,
                            MappingEntries = now?.ValueConverter?.MappingTable?.Entries.Count
                        });
                    }

                    result.WriteMs = writeClock.ElapsedMilliseconds;
                    result.ElapsedMs = clock.ElapsedMilliseconds;
                    return result;
                },
                ("softwarePath", softwarePath), ("screenName", screenName), ("propertyName", propertyName), ("itemRegex", itemRegex ?? string.Empty));
        }

        private static int? CurrentEntryCount(DynamizationBase? existing) =>
            (existing as TagDynamization)?.ValueConverter?.MappingTable?.Entries.Count;

        /// <summary>The range entries of an item's tag dynamization, to write them to other items.</summary>
        private static List<RangeEntrySpec> CopyRangeEntries(HmiScreenItemBase source, string propertyName)
        {
            var dynamization = source.Dynamizations.Find(propertyName) as TagDynamization
                ?? throw new PortalException(PortalErrorCode.NotFound,
                    $"mappingFromItem: '{source.Name}.{propertyName}' has no tag dynamization to copy.");

            var converter = dynamization.ValueConverter;
            if (converter.IsFormulaSelected)
            {
                throw new PortalException(PortalErrorCode.NotSupported,
                    $"mappingFromItem: '{source.Name}.{propertyName}' uses a formula; pass it as 'formula' instead.");
            }

            var entries = converter.MappingTable.Entries.ToList();
            var ranges = entries.OfType<MappingTableEntryRange>().Where(r => r.RangeType == RangeType.Range).ToList();
            if (ranges.Count != entries.Count || (entries.Count > 0 && converter.MappingTable.ConditionType != ConditionType.Range))
            {
                throw new PortalException(PortalErrorCode.NotSupported,
                    $"mappingFromItem: the table of '{source.Name}.{propertyName}' is {converter.MappingTable.ConditionType} with entries other than closed ranges; only from/to range tables can be copied.");
            }

            return ranges.Select(r => new RangeEntrySpec
            {
                From = r.From,
                To = r.To,
                Value = r.Value,
                Flashing = r.Flashing,
                AlternateValue = r.Flashing ? r.AlternateValue : null,
                FlashingRate = r.Flashing ? r.FlashingRate : (FlashingRate?)null
            }).ToList();
        }
    }
}
