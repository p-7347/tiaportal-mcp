using Siemens.Engineering;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaMcpServer.Siemens
{
    public partial class Portal
    {
        // Generic read of any object of a WinCC Unified HMI software by path: its attributes, its
        // child compositions (with counts and item names) and its part objects. Covers what has no
        // tool of its own (Connections, RuntimeSettings, ScreenGroups, AlarmLogs, DataLogs,
        // AuditTrails, SystemTags, ...). Read only.
        //
        // Callers: GetHmiObject in McpServer.HmiObject.cs. Affected API: additive.

        private const int HmiObjectMaxDepth = 3;
        private static readonly TimeSpan HmiObjectBudget = TimeSpan.FromSeconds(40);

        public sealed class HmiObjectNode
        {
            /// <summary>Path of this node below the HMI software, e.g. 'Connections/HMI_Connection_1'; empty for the software.</summary>
            public string Path { get; set; } = string.Empty;

            public string? Name { get; set; }

            /// <summary>Openness type name, e.g. 'HmiConnection'.</summary>
            public string? TypeName { get; set; }

            /// <summary>Attribute name to value text (colors '#RRGGBB', texts in the first language).</summary>
            public Dictionary<string, string?>? Attributes { get; set; }

            /// <summary>Attributes that could not be read, with the reason.</summary>
            public Dictionary<string, string>? Errors { get; set; }

            /// <summary>Attributes that hold a single object (e.g. 'RuntimeSettings'): add the name to the path to read it.</summary>
            public List<string>? Parts { get; set; }

            public List<HmiObjectComposition>? Compositions { get; set; }

            /// <summary>includeMeta: attribute name to access mode and value type, e.g. 'ReadWrite String'.</summary>
            public Dictionary<string, string>? AttributeMeta { get; set; }
        }

        public sealed class HmiObjectComposition
        {
            public string Name { get; set; } = string.Empty;
            public int Count { get; set; }

            /// <summary>Item keys (name, or [index] without a name), up to maxItems; null for the software summary.</summary>
            public List<string>? ItemNames { get; set; }

            /// <summary>Items read in full (depth 1 and more), up to maxItems.</summary>
            public List<HmiObjectNode>? Items { get; set; }

            /// <summary>includeMeta: types this composition can create.</summary>
            public List<string>? CreatableTypes { get; set; }
        }

        public sealed class HmiObjectResult
        {
            public HmiObjectNode Node { get; set; } = new HmiObjectNode();
            public string? StoppedReason { get; set; }
        }

        private sealed class HmiObjectWalk
        {
            public Regex? Filter;
            public int MaxItems;
            public bool IncludeMeta;
            public readonly Stopwatch Clock = Stopwatch.StartNew();
            public string? StoppedReason;

            public bool OutOfBudget()
            {
                if (StoppedReason == null && Clock.Elapsed > HmiObjectBudget)
                {
                    StoppedReason = $"stopped after {HmiObjectBudget.TotalSeconds:0} s to stay inside the tool timeout; lower 'depth' or 'maxItems'";
                }

                return StoppedReason != null;
            }
        }

        public HmiObjectResult GetHmiObject(string softwarePath, string objectPath, int depth, string regexName, int maxItems, bool includeMeta)
        {
            return Operation.Run(_logger, nameof(GetHmiObject), PortalErrorCode.NotFound,
                () =>
                {
                    if (depth < 0 || depth > HmiObjectMaxDepth)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, $"depth must be 0 to {HmiObjectMaxDepth}.");
                    }

                    if (maxItems < 1)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams, "maxItems must be 1 or more.");
                    }

                    var hmi = RequireHmiSoftware(softwarePath);
                    var (target, path, listName) = ResolveHmiObject(hmi, objectPath ?? string.Empty);
                    var walk = new HmiObjectWalk
                    {
                        Filter = ItemPropertyRegex(regexName),
                        MaxItems = maxItems,
                        IncludeMeta = includeMeta
                    };

                    var node = listName != null
                        ? ReadHmiList(target, path, listName, depth, walk)
                        : ReadHmiObject(target, path, depth, walk, isSoftwareRoot: path.Length == 0);

                    return new HmiObjectResult { Node = node, StoppedReason = walk.StoppedReason };
                },
                ("softwarePath", softwarePath), ("objectPath", objectPath));
        }

        /// <summary>
        /// Walks 'Connections/HMI_Connection_1' or 'RuntimeSettings' from the HMI software. A path that
        /// ends on a list ('Connections') returns its owner and the list name.
        /// </summary>
        private static (IEngineeringObject Target, string Path, string? ListName) ResolveHmiObject(IEngineeringObject root, string objectPath)
        {
            var segments = objectPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
            IEngineeringObject current = root;
            var path = new List<string>();

            for (var i = 0; i < segments.Count; i++)
            {
                var segment = segments[i];
                var (name, held) = FindChild(current, segment);

                if (held is IEngineeringObject single)
                {
                    current = single;
                    path.Add(name!);
                    continue;
                }

                if (held is IEnumerable list)
                {
                    if (i + 1 >= segments.Count)
                    {
                        return (current, string.Join("/", path), name);
                    }

                    var key = segments[++i];
                    current = FindListItem(list, key)
                        ?? throw new PortalException(PortalErrorCode.NotFound,
                            $"'{string.Join("/", path.Concat(new[] { name! }))}' has no item '{key}'. Read '{string.Join("/", path.Concat(new[] { name! }))}' to list its items.");
                    path.Add(name!);
                    path.Add(key);
                    continue;
                }

                throw new PortalException(PortalErrorCode.NotFound,
                    $"'{(path.Count == 0 ? "The HMI software" : string.Join("/", path))}' has no list or part object named '{segment}'. " +
                    "Read it without this segment to see its 'compositions' and 'parts'.");
            }

            return (current, string.Join("/", path), null);
        }

        /// <summary>The composition, part object or linked-object list of 'owner' named 'segment' (case-insensitive).</summary>
        private static (string? Name, object? Held) FindChild(IEngineeringObject owner, string segment)
        {
            var compositionName = CompositionNames(owner).FirstOrDefault(n => n.Equals(segment, StringComparison.OrdinalIgnoreCase));

            if (compositionName != null)
            {
                try
                {
                    return (compositionName, owner.GetComposition(compositionName));
                }
                catch (Exception)
                {
                    return (null, null);
                }
            }

            var attribute = owner.GetAttributeInfos().FirstOrDefault(a => a.Name.Equals(segment, StringComparison.OrdinalIgnoreCase));

            if (attribute == null)
            {
                return (null, null);
            }

            try
            {
                var value = owner.GetAttribute(attribute.Name);

                return value is IEngineeringObject || IsObjectList(value) ? (attribute.Name, value) : (null, null);
            }
            catch (Exception)
            {
                return (null, null);
            }
        }

        private static bool IsObjectList(object? value) => value is IEnumerable && value is not string;

        private static IEngineeringObject? FindListItem(IEnumerable list, string key)
        {
            var index = ParseItemIndex(key);
            var position = 0;

            foreach (var item in list.OfType<IEngineeringObject>())
            {
                if (index.HasValue ? position == index.Value : string.Equals(ItemName(item), key, StringComparison.OrdinalIgnoreCase))
                {
                    return item;
                }

                position++;
            }

            return null;
        }

        /// <summary>A list as its own node: count and item names, or the items read in full with depth 1 and more.</summary>
        private static HmiObjectNode ReadHmiList(IEngineeringObject owner, string ownerPath, string listName, int depth, HmiObjectWalk walk)
        {
            var listPath = (ownerPath.Length == 0 ? string.Empty : ownerPath + "/") + listName;
            var (_, held) = FindChild(owner, listName);
            var items = (held as IEnumerable)?.OfType<IEngineeringObject>().ToList() ?? new List<IEngineeringObject>();
            var entry = ListEntry(listName, items, listPath, Math.Max(depth, 1) - 1, expand: depth > 0, walk);

            if (walk.IncludeMeta && held is IEngineeringComposition composition)
            {
                entry.CreatableTypes = CreatableTypes(composition);
            }

            return new HmiObjectNode
            {
                Path = listPath,
                TypeName = "List",
                Compositions = new List<HmiObjectComposition> { entry }
            };
        }

        private static HmiObjectComposition ListEntry(string name, IList<IEngineeringObject> items, string listPath, int childDepth, bool expand, HmiObjectWalk walk)
        {
            var entry = new HmiObjectComposition { Name = name, Count = items.Count };

            for (var position = 0; position < items.Count && position < walk.MaxItems; position++)
            {
                if (walk.OutOfBudget())
                {
                    break;
                }

                var item = items[position];
                var key = ItemName(item) ?? $"[{position}]";

                if (expand)
                {
                    (entry.Items ??= new List<HmiObjectNode>()).Add(ReadHmiObject(item, listPath + "/" + key, childDepth, walk, isSoftwareRoot: false));
                }
                else
                {
                    (entry.ItemNames ??= new List<string>()).Add(key);
                }
            }

            return entry;
        }

        private static List<string>? CreatableTypes(IEngineeringComposition composition)
        {
            try
            {
                return composition.GetCreationInfos().Select(c => c.Type?.Name ?? "?").Distinct().ToList();
            }
            catch (Exception)
            {
                // not every composition reports creation infos
                return null;
            }
        }

        private static int? ParseItemIndex(string key)
        {
            var text = key.Trim();

            if (text.StartsWith("[", StringComparison.Ordinal) && text.EndsWith("]", StringComparison.Ordinal) &&
                int.TryParse(text.Substring(1, text.Length - 2), out var index) && index >= 0)
            {
                return index;
            }

            return null;
        }

        private static string? ItemName(IEngineeringObject item)
        {
            try
            {
                return item.GetAttribute("Name") as string;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static List<string> CompositionNames(IEngineeringObject obj)
        {
            try
            {
                return obj.GetCompositionInfos().Select(c => c.Name).ToList();
            }
            catch (Exception)
            {
                return new List<string>();
            }
        }

        private static bool IsSecretName(string name) =>
            name.IndexOf("Password", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("Secret", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("Certificate", StringComparison.OrdinalIgnoreCase) >= 0;

        private static HmiObjectNode ReadHmiObject(IEngineeringObject obj, string path, int depth, HmiObjectWalk walk, bool isSoftwareRoot)
        {
            var node = new HmiObjectNode
            {
                Path = path,
                Name = ItemName(obj),
                TypeName = obj.GetType().Name
            };

            var compositionNames = CompositionNames(obj);
            var infos = obj.GetAttributeInfos()
                .Where(a => !compositionNames.Contains(a.Name, StringComparer.Ordinal))
                .ToList();

            List<HmiObjectComposition>? linkedLists = null;

            if (!isSoftwareRoot)
            {
                var readable = infos
                    .Where(a => a.AccessMode != EngineeringAttributeAccessMode.Write && a.AccessMode != EngineeringAttributeAccessMode.None)
                    .Where(a => walk.Filter == null || walk.Filter.IsMatch(a.Name))
                    .Select(a => a.Name)
                    .ToList();
                var values = BulkAttributes.Get(obj, readable);

                for (var i = 0; i < readable.Count; i++)
                {
                    var name = readable[i];

                    if (values[i].Error != null)
                    {
                        (node.Errors ??= new Dictionary<string, string>(StringComparer.Ordinal))[name] =
                            FirstLine((values[i].Error!.InnerException ?? values[i].Error!).Message);
                        continue;
                    }

                    var value = values[i].Value;

                    if (value is IEngineeringObject)
                    {
                        (node.Parts ??= new List<string>()).Add(name);
                        continue;
                    }

                    if (IsObjectList(value))
                    {
                        // a list held in an attribute (e.g. LanguageAndFonts) is shown like a composition
                        var linked = ((IEnumerable)value!).OfType<IEngineeringObject>().ToList();
                        var listPath = (path.Length == 0 ? string.Empty : path + "/") + name;
                        (linkedLists ??= new List<HmiObjectComposition>()).Add(ListEntry(name, linked, listPath, depth - 1, expand: depth > 0, walk));
                        continue;
                    }

                    (node.Attributes ??= new Dictionary<string, string?>(StringComparer.Ordinal))[name] =
                        IsSecretName(name) && value != null ? "***" : PropertyText(value);
                }

                if (walk.IncludeMeta)
                {
                    node.AttributeMeta = infos
                        .Where(a => walk.Filter == null || walk.Filter.IsMatch(a.Name))
                        .ToDictionary(a => a.Name,
                            a => a.AccessMode + " " + string.Join("|", (a.SupportedTypes ?? Enumerable.Empty<Type>()).Select(t => t.Name)),
                            StringComparer.Ordinal);
                }
            }

            foreach (var compositionName in compositionNames)
            {
                if (walk.OutOfBudget())
                {
                    break;
                }

                IEngineeringComposition composition;

                try
                {
                    var held = obj.GetComposition(compositionName);

                    if (held is not IEngineeringComposition list)
                    {
                        if (held is IEngineeringObject)
                        {
                            (node.Parts ??= new List<string>()).Add(compositionName);
                        }

                        continue;
                    }

                    composition = list;
                }
                catch (Exception ex)
                {
                    (node.Errors ??= new Dictionary<string, string>(StringComparer.Ordinal))[compositionName] = FirstLine(ex.Message);
                    continue;
                }

                var entry = isSoftwareRoot
                    ? new HmiObjectComposition { Name = compositionName, Count = composition.Count }
                    : ListEntry(compositionName, composition.OfType<IEngineeringObject>().ToList(),
                        (path.Length == 0 ? string.Empty : path + "/") + compositionName, depth - 1, expand: depth > 0, walk);

                if (walk.IncludeMeta)
                {
                    entry.CreatableTypes = CreatableTypes(composition);
                }

                (node.Compositions ??= new List<HmiObjectComposition>()).Add(entry);
            }

            if (linkedLists != null)
            {
                (node.Compositions ??= new List<HmiObjectComposition>()).AddRange(linkedLists);
            }

            if (isSoftwareRoot)
            {
                // the software summary lists its part objects (RuntimeSettings, ...) without reading other attributes
                foreach (var info in infos.Where(a => a.AccessMode != EngineeringAttributeAccessMode.Write && a.AccessMode != EngineeringAttributeAccessMode.None))
                {
                    try
                    {
                        if (obj.GetAttribute(info.Name) is IEngineeringObject)
                        {
                            (node.Parts ??= new List<string>()).Add(info.Name);
                        }
                    }
                    catch (Exception)
                    {
                        // not readable here; leave it out of the summary
                    }
                }
            }

            return node;
        }

        private static string FirstLine(string? text)
        {
            text ??= string.Empty;
            var cut = text.IndexOfAny(new[] { '\r', '\n' });
            text = cut >= 0 ? text.Substring(0, cut) : text;

            return text.Length > 200 ? text.Substring(0, 200) : text;
        }
    }
}
