using Microsoft.Extensions.Logging;
using Siemens.Engineering;
using Siemens.Engineering.HmiUnified;
using Siemens.Engineering.HmiUnified.UI;
using Siemens.Engineering.HmiUnified.UI.Base;
using Siemens.Engineering.HmiUnified.UI.Controls;
using Siemens.Engineering.HmiUnified.UI.Dynamization;
using Siemens.Engineering.HmiUnified.UI.Dynamization.Script;
using Siemens.Engineering.HmiUnified.UI.Screens;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Copy of a WinCC Unified screen, with text replacement - "make screens 2..60 from screen 1".
        //
        // V20 Openness has no copy, export or master copy for Unified screens (checked against the
        // installed Siemens.Engineering.dll: HmiScreenComposition only has Create/Find). So the copy
        // is rebuilt item by item from what Openness exposes generically: every read-write
        // attribute (GetAttributeInfos), multilingual texts, nested part objects (fonts etc.),
        // dynamizations (tag, script, ...), event handler scripts and faceplate interfaces.
        //
        // Two phases, because any exception inside the tool's transaction makes TIA Portal refuse
        // the commit: ReadHmiScreenSnapshot reads everything outside the transaction (where a failing
        // read can safely be skipped and reported), and WriteHmiScreenCopy only writes what was read,
        // skipping values already equal on the new object. A write TIA Portal refuses aborts the
        // whole copy (nothing is kept) and the message names the item and attribute.

        private const int SnapshotDepth = 3;

        public HmiScreenSnapshot ReadHmiScreenSnapshot(string softwarePath, string screenName)
        {
            return Operation.Run(_logger, nameof(ReadHmiScreenSnapshot), PortalErrorCode.NotFound,
                () =>
                {
                    var screen = RequireHmiScreen(RequireHmiSoftware(softwarePath), screenName);
                    var snapshot = new HmiScreenSnapshot { Name = screen.Name };

                    ReadUi(screen, snapshot.Screen, "screen", snapshot.Skipped, SnapshotDepth, "Name", "ScreenNumber");
                    ReadEvents(screen, snapshot.Screen, "screen", snapshot.Skipped);

                    foreach (var item in screen.ScreenItems)
                    {
                        if (item == null)
                        {
                            // a kind V20 Openness has no type for (e.g. a PLC code view)
                            snapshot.Skipped.Add("an item of a kind Openness cannot read (e.g. PLC code view): not copied");
                            continue;
                        }

                        snapshot.Items.Add(ReadItemSnapshot(item, snapshot.Skipped));
                    }

                    return snapshot;
                },
                ("softwarePath", softwarePath), ("screenName", screenName));
        }

        private static HmiItemSnapshot ReadItemSnapshot(HmiScreenItemBase item, List<string> skipped)
        {
            var itemSnapshot = new HmiItemSnapshot { Name = item.Name, Type = item.GetType() };

            if (item is HmiContainerBase container)
            {
                itemSnapshot.ContainedType = container.ContainedType;
            }

            ReadUi(item, itemSnapshot.Ui, item.Name, skipped, SnapshotDepth, "Name", "ContainedType");
            ReadEvents(item, itemSnapshot.Ui, item.Name, skipped);

            if (item is HmiFaceplateContainer faceplate)
            {
                foreach (var property in faceplate.Interface)
                {
                    var part = new HmiInterfaceSnapshot { PropertyName = property.PropertyName };

                    try
                    {
                        part.Value = property.Value;
                    }
                    catch (Exception ex)
                    {
                        skipped.Add($"{item.Name}.Interface.{property.PropertyName}: not readable ({ex.Message})");
                    }

                    ReadDynamizations(property, part.Dynamizations, $"{item.Name}.Interface.{property.PropertyName}", skipped);
                    itemSnapshot.Interface.Add(part);
                }
            }

            return itemSnapshot;
        }

        public HmiScreenCopyResult WriteHmiScreenCopy(
            string softwarePath,
            HmiScreenSnapshot source,
            string newScreenName,
            IReadOnlyList<KeyValuePair<string, string>> replacements,
            ushort? screenNumber,
            string? groupPath = null)
        {
            return Operation.Run(_logger, nameof(WriteHmiScreenCopy), PortalErrorCode.CreateFailed,
                () =>
                {
                    EnsureValidName(newScreenName);

                    var hmi = RequireHmiSoftware(softwarePath);

                    if (FindHmiScreen(hmi, newScreenName) != null)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            $"A screen named '{newScreenName}' already exists in '{softwarePath}'.");
                    }

                    var sourceScreen = RequireHmiScreen(hmi, source.Name);
                    var screens = string.IsNullOrWhiteSpace(groupPath) ? ScreensHolding(hmi, sourceScreen) : ScreensOfGroup(hmi, groupPath);
                    var writer = new CopyWriter(replacements, source.TargetDefaults);
                    HmiScreen? screen = null;

                    try
                    {
                        // The screen and each item get a transaction of their own: items created in the
                        // same transaction as their new screen made the TIA Portal screen editor crash on
                        // opening it (NullReferenceException in ArrangeCommandTarget, live 2026-10-30),
                        // while the same screen and items made by separate calls open fine.
                        // assigned only once committed, so a refused screen write leaves nothing to remove
                        screen = InTransaction($"MCP: copy screen '{source.Name}' to '{newScreenName}'", () =>
                        {
                            writer.Step = $"create screen '{newScreenName}'";
                            var created = screens.Create(newScreenName);

                            writer.WriteUi(created, source.Screen, "screen");

                            if (screenNumber.HasValue)
                            {
                                writer.Step = $"set screen number {screenNumber.Value}";
                                created.ScreenNumber = screenNumber.Value;
                            }

                            return created;
                        });

                        WriteListsCopy(screen, source.Screen, "screen", writer, newScreenName);

                        foreach (var item in source.Items)
                        {
                            var createdItem = InTransaction($"MCP: copy item '{item.Name}' to '{newScreenName}'", () => WriteItemCopy(screen, item, writer));
                            WriteListsCopy(createdItem, item.Ui, item.Name, writer, newScreenName);
                        }

                        return new HmiScreenCopyResult
                        {
                            Screen = screen,
                            Items = writer.Items,
                            Attributes = writer.Attributes,
                            Texts = writer.Texts,
                            Dynamizations = writer.Dynamizations,
                            Events = writer.Events,
                            Lists = writer.Lists,
                            Replaced = writer.Replaced,
                            Warnings = writer.Warnings
                        };
                    }
                    catch (Exception ex) when (ex is not PortalException)
                    {
                        // a refused write rolls back only its own transaction, so remove the half-made screen
                        var removed = TryDeleteScreen(screen);

                        throw new PortalException(PortalErrorCode.CreateFailed,
                            $"TIA Portal refused the copy at '{writer.Step}': {Operation.DescribeChain(ex)}. " +
                            (removed ? "Nothing was kept." : $"The partly copied screen '{newScreenName}' could not be removed; delete it with 'DeleteHmiScreen'."),
                            null, ex);
                    }
                },
("softwarePath", softwarePath), ("source", source.Name), ("newScreenName", newScreenName));
        }

        private static HmiScreenItemBase WriteItemCopy(HmiScreen screen, HmiItemSnapshot item, CopyWriter writer)
        {
            writer.Step = $"create item '{item.Name}' ({item.Type.Name})";
            var created = CreateItemOfType(screen.ScreenItems, item);
            writer.Items++;

            writer.WriteUi(created, item.Ui, item.Name);

            if (created is not HmiFaceplateContainer faceplate)
            {
                return created;
            }

            foreach (var part in item.Interface)
            {
                writer.Step = $"{item.Name}.Interface.{part.PropertyName}";
                var target = faceplate.Interface.Find(part.PropertyName);

                if (target == null)
                {
                    writer.Warnings.Add($"{item.Name}: faceplate interface '{part.PropertyName}' not found on the copy");
                    continue;
                }

                if (part.Value != null && !IsPlainValue(part.Value))
                {
                    writer.Warnings.Add($"{item.Name}.Interface.{part.PropertyName}: value of type {part.Value.GetType().Name} not copied");
                }
                else if (part.Value != null)
                {
                    var value = writer.Replace(part.Value);

                    if (!Equals(target.Value, value))
                    {
                        target.Value = value;
                        writer.Attributes++;
                    }
                }

                writer.WriteDynamizations(target, part.Dynamizations, $"{item.Name}.Interface.{part.PropertyName}");
            }

            return created;
        }

        /// <summary>
        /// Copies the element values of the lists of part objects (ToolBar.Elements, Columns, ...) onto the
        /// existing object, each list in a transaction of its own after the item is committed: a value TIA
        /// Portal refuses there loses only that list (reported under warnings), not the item or the copy.
        /// </summary>
        private void WriteListsCopy(IEngineeringObject created, HmiUiSnapshot source, string where, CopyWriter writer, string newScreenName)
        {
            if (!HasPartLists(source))
            {
                return;
            }

            foreach (var (path, name, elements) in ListJobs(source, string.Empty))
            {
                var attributes = writer.Attributes;
                var lists = writer.Lists;
                var warnings = writer.Warnings.Count;

                try
                {
                    InTransaction($"MCP: copy list '{where}.{path}{name}' to '{newScreenName}'",
                        () => writer.WriteList(created, path, name, elements, where));
                }
                catch (Exception ex) when (ex is not PortalException)
                {
                    writer.Attributes = attributes;
                    writer.Lists = lists;
                    writer.Warnings.RemoveRange(warnings, writer.Warnings.Count - warnings);
                    writer.Warnings.Add($"{where}.{path}{name}: list not copied, TIA Portal refused '{writer.Step}' ({Operation.DescribeChain(ex)}); set it in the TIA editor");
                }
            }
        }

        /// <summary>The lists of part objects of a snapshot and its part objects, with the path to their owner ('ToolBar.').</summary>
        private static IEnumerable<(string Path, string Name, List<HmiListElementSnapshot> Elements)> ListJobs(HmiUiSnapshot ui, string path)
        {
            foreach (var list in ui.PartLists)
            {
                yield return (path, list.Key, list.Value);
            }

            foreach (var nested in ui.Nested)
            {
                foreach (var job in ListJobs(nested.Value, $"{path}{nested.Key}."))
                {
                    yield return job;
                }
            }
        }

        private bool TryDeleteScreen(HmiScreen? screen)
        {
            if (screen == null)
            {
                return true;
            }

            try
            {
                InTransaction("MCP: remove partly copied screen", () => screen.Delete());
                return true;
            }
            catch (Exception ex)
            {
                _logger?.LogWarning(ex, "Could not remove the partly copied screen '{Screen}'", screen.Name);
                return false;
            }
        }

        public bool HmiScreenExists(string softwarePath, string screenName)
        {
            return Operation.Run(_logger, nameof(HmiScreenExists), PortalErrorCode.NotFound,
                () => FindHmiScreen(RequireHmiSoftware(softwarePath), screenName) != null,
                ("softwarePath", softwarePath), ("screenName", screenName));
        }

        /// <summary>The screen composition (root or a screen group) that holds 'screen', so the copy lands next to it.</summary>
        private static HmiScreenComposition ScreensHolding(HmiSoftware hmi, HmiScreen screen)
        {
            return screen.Parent is global::Siemens.Engineering.HmiUnified.UI.ScreenGroup.HmiScreenGroup group
                ? group.Screens
                : hmi.Screens;
        }

        private static HmiScreenItemBase CreateItemOfType(HmiScreenItemBaseComposition items, HmiItemSnapshot item)
        {
            // Create<T> only exists as a generic method; T is the source item's own type.
            var create = typeof(HmiScreenItemBaseComposition).GetMethods()
                .First(m => m.Name == "Create" && m.IsGenericMethodDefinition &&
                            m.GetParameters().Length == (item.ContainedType != null ? 2 : 1))
                .MakeGenericMethod(item.Type);

            var arguments = item.ContainedType != null
                ? new object[] { item.Name, item.ContainedType }
                : new object[] { item.Name };

            try
            {
                return (HmiScreenItemBase)create.Invoke(items, arguments);
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                throw;
            }
        }

        #region read

        private static void ReadUi(IEngineeringObject source, HmiUiSnapshot target, string where, List<string> skipped, int depth, params string[] exclude)
        {
            ReadAttributes(source, target, where, skipped, depth, exclude);

            if (source is UIBase ui)
            {
                ReadDynamizations(ui, target.Dynamizations, where, skipped);
            }
        }

        private static void ReadAttributes(IEngineeringObject source, HmiUiSnapshot target, string where, List<string> skipped, int depth, params string[] exclude)
        {
            IList<EngineeringAttributeInfo> infos;

            try
            {
                infos = source.GetAttributeInfos();
            }
            catch (Exception ex)
            {
                skipped.Add($"{where}: attributes not readable ({ex.Message})");
                return;
            }

            // Lists of part objects (a toolbar's Elements, an alarm control's Columns): Openness has no
            // Create for them, a new item already holds the same fixed set, so their elements' values are copied
            var partLists = PartLists(source);

            var readable = infos.Where(info => !exclude.Contains(info.Name, StringComparer.Ordinal) &&
                                               info.AccessMode != EngineeringAttributeAccessMode.None &&
                                               info.AccessMode != EngineeringAttributeAccessMode.Write).ToList();
            var reads = BulkAttributes.Get(source, readable.Select(info => info.Name).ToList());

            for (var index = 0; index < readable.Count; index++)
            {
                var info = readable[index];

                if (reads[index].Error is Exception ex)
                {
                    skipped.Add($"{where}.{info.Name}: not readable ({ex.Message})");
                    continue;
                }

                var value = reads[index].Value;

                if (value == null)
                {
                    continue;
                }

                if (value is MultilingualText text)
                {
                    var byCulture = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                    foreach (var entry in text.Items)
                    {
                        byCulture[entry.Language.Culture.Name] = entry.Text ?? string.Empty;
                    }

                    target.Texts[info.Name] = byCulture;
                }
                else if (IsPlainValue(value))
                {
                    if (info.AccessMode == EngineeringAttributeAccessMode.ReadWrite)
                    {
                        target.Values.Add(new KeyValuePair<string, object>(info.Name, value));
                    }
                }
                else if (value is IEnumerable && value is not string)
                {
                    // a list attribute that is not one of the part lists below: not re-created
                    if (!partLists.Any(l => string.Equals(l.Name, info.Name, StringComparison.OrdinalIgnoreCase)))
                    {
                        target.Lists.Add($"{where}.{info.Name}");
                    }
                }
                else if (value is IEngineeringObject nested && depth > 0)
                {
                    var part = new HmiUiSnapshot();
                    ReadAttributes(nested, part, $"{where}.{info.Name}", skipped, depth - 1);
                    target.Lists.AddRange(part.Lists);

                    if (part.Values.Count > 0 || part.Texts.Count > 0 || part.Nested.Count > 0 || part.PartLists.Count > 0)
                    {
                        target.Nested[info.Name] = part;
                    }
                }
            }

            foreach (var (name, elements) in partLists)
            {
                var list = new List<HmiListElementSnapshot>();

                for (var i = 0; i < elements.Count; i++)
                {
                    var element = new HmiListElementSnapshot { Index = i, Name = ElementName(elements[i]), Type = elements[i].GetType() };
                    ReadAttributes(elements[i], element.Ui, $"{where}.{name}[{i}]", skipped, Math.Max(0, depth - 1), "Name");
                    list.Add(element);
                }

                target.PartLists[name] = list;
            }
        }

        /// <summary>An element's own name (columns and toolbar elements have one), used to find the same element on the copy.</summary>
        private static string? ElementName(IEngineeringObject element)
        {
            try
            {
                return element.GetAttribute("Name") as string;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>True when the snapshot or one of its part objects holds a list of part objects.</summary>
        private static bool HasPartLists(HmiUiSnapshot ui) =>
            ui.PartLists.Count > 0 || ui.Nested.Values.Any(HasPartLists);

        private static bool IsPlainValue(object value) =>
            value is string || value.GetType().IsPrimitive || value.GetType().IsEnum || value is ValueType;

        private static void ReadDynamizations(UIBase source, List<HmiDynamizationSnapshot> target, string where, List<string> skipped)
        {
            try
            {
                foreach (var dynamization in source.Dynamizations)
                {
                    var snapshot = new HmiDynamizationSnapshot { PropertyName = dynamization.PropertyName, Type = dynamization.GetType() };
                    ReadAttributes(dynamization, snapshot.Ui, $"{where}.{dynamization.PropertyName}", skipped, SnapshotDepth,
                        "PropertyName", "DynamizationType");
                    target.Add(snapshot);
                }
            }
            catch (Exception ex)
            {
                skipped.Add($"{where}: dynamizations not readable ({ex.Message})");
            }
        }

        /// <summary>Event handlers exist per item type (HmiButtonEventHandlerComposition, ...); read them by reflection.</summary>
        private static void ReadEvents(object source, HmiUiSnapshot target, string where, List<string> skipped)
        {
            var handlers = source.GetType().GetProperty("EventHandlers")?.GetValue(source) as IEnumerable;

            if (handlers == null)
            {
                return;
            }

            try
            {
                foreach (var handler in handlers)
                {
                    var eventType = handler.GetType().GetProperty("EventType")?.GetValue(handler);

                    if (eventType == null || handler.GetType().GetProperty("Script")?.GetValue(handler) is not IHmiScript script)
                    {
                        continue;
                    }

                    target.Events.Add(new HmiEventSnapshot
                    {
                        EventType = eventType,
                        ScriptCode = script.ScriptCode,
                        GlobalDefinitionAreaScriptCode = script.GlobalDefinitionAreaScriptCode,
                        Async = script.Async
                    });
                }
            }
            catch (Exception ex)
            {
                skipped.Add($"{where}: event handlers not readable ({ex.Message})");
            }
        }

        #endregion

        /// <summary>Writes a snapshot onto new objects inside the transaction; counts what it did.</summary>
        private sealed class CopyWriter
        {
            private readonly IReadOnlyList<KeyValuePair<string, string>> _replacements;

            private readonly Dictionary<string, object?> _defaults;

            public CopyWriter(IReadOnlyList<KeyValuePair<string, string>> replacements, Dictionary<string, object?> defaults)
            {
                _replacements = replacements;
                _defaults = defaults;
            }

            public string Step { get; set; } = string.Empty;
            public int Items { get; set; }
            public int Attributes { get; set; }
            public int Texts { get; private set; }
            public int Dynamizations { get; private set; }
            public int Events { get; private set; }
            public int Lists { get; set; }
            public int Replaced { get; private set; }
            public List<string> Warnings { get; } = new List<string>();

            public object Replace(object value) => value is string text ? Replace(text) : value;

            public string Replace(string text)
            {
                var result = text;

                foreach (var pair in _replacements)
                {
                    result = result.Replace(pair.Key, pair.Value);
                }

                if (!string.Equals(result, text, StringComparison.Ordinal))
                {
                    Replaced++;
                }

                return result;
            }

            public void WriteUi(IEngineeringObject target, HmiUiSnapshot source, string where)
            {
                WriteAttributes(target, source, where);

                if (target is UIBase ui)
                {
                    WriteDynamizations(ui, source.Dynamizations, where);
                }

                WriteEvents(target, source.Events, where);
            }

            private void WriteAttributes(IEngineeringObject target, HmiUiSnapshot source, string where)
            {
                foreach (var pair in source.Values)
                {
                    Step = $"{where}.{pair.Key}";
                    var value = Replace(pair.Value);

                    // Every copy of one snapshot creates the same objects and writes in the same order, so the value
                    // a fresh object has here is the same each time: read it on the first copy, reuse it after
                    if (!_defaults.TryGetValue(Step, out var current))
                    {
                        current = target.GetAttribute(pair.Key);
                        _defaults[Step] = current;
                    }

                    if (!Equals(current, value))
                    {
                        target.SetAttribute(pair.Key, value);
                        Attributes++;
                    }
                }

                foreach (var text in source.Texts)
                {
                    Step = $"{where}.{text.Key}";

                    if (target.GetAttribute(text.Key) is not MultilingualText targetText)
                    {
                        Warnings.Add($"{where}.{text.Key}: no text on the copy");
                        continue;
                    }

                    foreach (var entry in targetText.Items)
                    {
                        if (text.Value.TryGetValue(entry.Language.Culture.Name, out var value))
                        {
                            value = Replace(value);

                            if (!string.Equals(entry.Text, value, StringComparison.Ordinal))
                            {
                                entry.Text = value;
                                Texts++;
                            }
                        }
                    }
                }

                foreach (var nested in source.Nested)
                {
                    Step = $"{where}.{nested.Key}";

                    if (target.GetAttribute(nested.Key) is IEngineeringObject part)
                    {
                        WriteAttributes(part, nested.Value, $"{where}.{nested.Key}");
                    }
                    else
                    {
                        Warnings.Add($"{where}.{nested.Key}: no such part on the copy");
                    }
                }
            }

            /// <summary>
            /// Writes the element values of one list of part objects. Openness has no Create or Delete for
            /// these elements: a new item holds the same fixed set, so each element is found by its name
            /// (or its position when it has none) and only its values are written.
            /// </summary>
            public void WriteList(IEngineeringObject root, string path, string name, List<HmiListElementSnapshot> elements, string where,
                bool createElements = false)
            {
                var owner = root;
                Step = $"{where}.{path}{name}";

                foreach (var part in path.Split(new[] { '.' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (owner.GetAttribute(part) is not IEngineeringObject next)
                    {
                        Warnings.Add($"{where}.{path}{name}: no such part on the copy; list not copied");
                        return;
                    }

                    owner = next;
                }

                if (createElements && CreateListOn(owner, name, elements, $"{where}.{path}{name}"))
                {
                    return;
                }

                WriteListOn(owner, name, elements, $"{where}.{path}{name}");
            }

            /// <summary>
            /// For a list whose composition can create its elements (a mapping table's Entries): replaces the
            /// copy's elements with new ones of the source's types, in the source's order, and writes their
            /// values. False when the list cannot create elements; then the fixed-set copy is used.
            /// </summary>
            private bool CreateListOn(IEngineeringObject owner, string name, List<HmiListElementSnapshot> elements, string where)
            {
                if (elements.Any(e => e.Type == null) || owner.GetComposition(name) is not IEnumerable composition)
                {
                    return false;
                }

                var create = composition.GetType().GetMethods()
                    .FirstOrDefault(m => m.Name == "Create" && m.IsGenericMethodDefinition && m.GetParameters().Length == 0);

                if (create == null)
                {
                    return false;
                }

                foreach (var old in composition.OfType<object>().ToList())
                {
                    Step = $"{where} (delete old element)";
                    old.GetType().GetMethod("Delete", Type.EmptyTypes)?.Invoke(old, null);
                }

                for (var i = 0; i < elements.Count; i++)
                {
                    Step = $"{where}[{i}] (create {elements[i].Type!.Name})";
                    IEngineeringObject created;

                    try
                    {
                        created = (IEngineeringObject)create.MakeGenericMethod(elements[i].Type!).Invoke(composition, null);
                    }
                    catch (TargetInvocationException tie) when (tie.InnerException != null)
                    {
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                        throw;
                    }

                    WriteAttributes(created, elements[i].Ui, $"{where}[{i}]");
                }

                Lists++;
                return true;
            }

            private void WriteListOn(IEngineeringObject owner, string name, List<HmiListElementSnapshot> elements, string where)
            {
                var targets = PartLists(owner).FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase)).Elements;

                if (targets == null)
                {
                    Warnings.Add($"{where}: the copy has no such list; not copied");
                    return;
                }

                var missing = new List<string>();
                var byName = new Dictionary<string, int>(StringComparer.Ordinal);

                for (var i = 0; i < targets.Count; i++)
                {
                    var targetName = ElementName(targets[i]);

                    if (targetName != null && !byName.ContainsKey(targetName))
                    {
                        byName[targetName] = i;
                    }
                }

                foreach (var element in elements)
                {
                    var index = element.Name != null
                        ? byName.TryGetValue(element.Name, out var found) ? found : -1
                        : element.Index < targets.Count ? element.Index : -1;

                    if (index < 0)
                    {
                        missing.Add(element.Name ?? $"[{element.Index}]");
                        continue;
                    }

                    var target = targets[index];
                    var at = $"{where}[{index}]";
                    WriteAttributes(target, element.Ui, at);

                    foreach (var inner in element.Ui.PartLists)
                    {
                        WriteListOn(target, inner.Key, inner.Value, $"{at}.{inner.Key}");
                    }
                }

                if (missing.Count > 0)
                {
                    Warnings.Add($"{where}: element(s) {string.Join(", ", missing)} not on the copy; not copied");
                }
                else if (elements.Any(e => e.Name == null) && elements.Count != targets.Count)
                {
                    Warnings.Add($"{where}: the source has {elements.Count} element(s), the copy {targets.Count}; copied by position - check it in the TIA editor");
                }

                Lists++;
            }

            public void WriteDynamizations(UIBase target, List<HmiDynamizationSnapshot> source, string where)
            {
                foreach (var dynamization in source)
                {
                    Step = $"{where}.{dynamization.PropertyName} ({dynamization.Type.Name})";

                    var existing = target.Dynamizations.Find(dynamization.PropertyName);
                    DynamizationBase created;

                    if (existing != null && existing.GetType() == dynamization.Type)
                    {
                        created = existing;
                    }
                    else if (existing != null)
                    {
                        Warnings.Add($"{where}.{dynamization.PropertyName}: the copy already has a {existing.DynamizationType} dynamization; left as is");
                        continue;
                    }
                    else
                    {
                        var create = typeof(DynamizationBaseComposition).GetMethods()
                            .First(m => m.Name == "Create" && m.IsGenericMethodDefinition)
                            .MakeGenericMethod(dynamization.Type);

                        try
                        {
                            created = (DynamizationBase)create.Invoke(target.Dynamizations, new object[] { dynamization.PropertyName });
                        }
                        catch (TargetInvocationException tie) when (tie.InnerException != null)
                        {
                            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                            throw;
                        }
                    }

                    WriteAttributes(created, dynamization.Ui, $"{where}.{dynamization.PropertyName}");

                    // A tag dynamization's mapping table rows (ValueConverter.MappingTable.Entries) are a list
                    // that, unlike toolbar elements, a fresh dynamization does not have yet: create them
                    foreach (var (path, name, elements) in ListJobs(dynamization.Ui, string.Empty))
                    {
                        WriteList(created, path, name, elements, $"{where}.{dynamization.PropertyName}", createElements: true);
                    }

                    Dynamizations++;
                }
            }

            private void WriteEvents(object target, List<HmiEventSnapshot> source, string where)
            {
                if (source.Count == 0)
                {
                    return;
                }

                var handlers = target.GetType().GetProperty("EventHandlers")?.GetValue(target);

                if (handlers == null)
                {
                    Warnings.Add($"{where}: the copy has no event handlers; {source.Count} event script(s) not copied");
                    return;
                }

                var find = handlers.GetType().GetMethod("Find");
                var create = handlers.GetType().GetMethod("Create");

                foreach (var handler in source)
                {
                    Step = $"{where} event {handler.EventType}";

                    var targetHandler = find?.Invoke(handlers, new[] { handler.EventType }) ?? create?.Invoke(handlers, new[] { handler.EventType });

                    if (targetHandler?.GetType().GetProperty("Script")?.GetValue(targetHandler) is not IHmiScript script)
                    {
                        Warnings.Add($"{where}: event {handler.EventType} could not be created on the copy");
                        continue;
                    }

                    if (handler.ScriptCode != null) script.ScriptCode = Replace(handler.ScriptCode);
                    if (handler.GlobalDefinitionAreaScriptCode != null) script.GlobalDefinitionAreaScriptCode = Replace(handler.GlobalDefinitionAreaScriptCode);
                    if (script.Async != handler.Async) script.Async = handler.Async;

                    Events++;
                }
            }
        }
    }

    public class HmiScreenSnapshot
    {
        public string Name { get; set; } = string.Empty;
        public HmiUiSnapshot Screen { get; } = new HmiUiSnapshot();
        public List<HmiItemSnapshot> Items { get; } = new List<HmiItemSnapshot>();

        /// <summary>What could not be read and is therefore not copied.</summary>
        public List<string> Skipped { get; } = new List<string>();

        /// <summary>Attribute values a freshly created copy has before they are written (see CopyWriter), filled by the first copy.</summary>
        public Dictionary<string, object?> TargetDefaults { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);
    }

    public class HmiUiSnapshot
    {
        /// <summary>Read-write plain values (numbers, enums, strings, colors) in Openness order.</summary>
        public List<KeyValuePair<string, object>> Values { get; } = new List<KeyValuePair<string, object>>();

        /// <summary>Multilingual texts: attribute name to culture name to text.</summary>
        public Dictionary<string, Dictionary<string, string>> Texts { get; } = new Dictionary<string, Dictionary<string, string>>();

        /// <summary>Part objects (font, padding, ...) whose own attributes are copied.</summary>
        public Dictionary<string, HmiUiSnapshot> Nested { get; } = new Dictionary<string, HmiUiSnapshot>();

        public List<HmiDynamizationSnapshot> Dynamizations { get; } = new List<HmiDynamizationSnapshot>();
        public List<HmiEventSnapshot> Events { get; } = new List<HmiEventSnapshot>();

        /// <summary>Paths of list attributes that are not copied (not lists of part objects), incl. those of part objects.</summary>
        public List<string> Lists { get; } = new List<string>();

        /// <summary>Lists of part objects (ToolBar's 'Elements', an alarm control's 'Columns'): list name to its elements.</summary>
        public Dictionary<string, List<HmiListElementSnapshot>> PartLists { get; } = new Dictionary<string, List<HmiListElementSnapshot>>(StringComparer.OrdinalIgnoreCase);
    }

    public class HmiListElementSnapshot
    {
        public int Index { get; set; }
        public string? Name { get; set; }

        /// <summary>The element's Openness type, to create it on a list that has a Create (mapping table entries).</summary>
        public Type? Type { get; set; }

        public HmiUiSnapshot Ui { get; } = new HmiUiSnapshot();
    }

    public class HmiItemSnapshot
    {
        public string Name { get; set; } = string.Empty;
        public Type Type { get; set; } = typeof(object);
        public string? ContainedType { get; set; }
        public HmiUiSnapshot Ui { get; } = new HmiUiSnapshot();
        public List<HmiInterfaceSnapshot> Interface { get; } = new List<HmiInterfaceSnapshot>();
    }

    public class HmiInterfaceSnapshot
    {
        public string PropertyName { get; set; } = string.Empty;
        public object? Value { get; set; }
        public List<HmiDynamizationSnapshot> Dynamizations { get; } = new List<HmiDynamizationSnapshot>();
    }

    public class HmiDynamizationSnapshot
    {
        public string PropertyName { get; set; } = string.Empty;
        public Type Type { get; set; } = typeof(object);
        public HmiUiSnapshot Ui { get; } = new HmiUiSnapshot();
    }

    public class HmiEventSnapshot
    {
        public object EventType { get; set; } = string.Empty;
        public string? ScriptCode { get; set; }
        public string? GlobalDefinitionAreaScriptCode { get; set; }
        public bool Async { get; set; }
    }

    public class HmiScreenCopyResult
    {
        public HmiScreen? Screen { get; set; }
        public int Items { get; set; }
        public int Attributes { get; set; }
        public int Texts { get; set; }
        public int Dynamizations { get; set; }
        public int Events { get; set; }

        /// <summary>Lists of part objects (toolbar elements, columns) whose element values were copied.</summary>
        public int Lists { get; set; }
        public int Replaced { get; set; }
        public List<string> Warnings { get; set; } = new List<string>();
    }
}
