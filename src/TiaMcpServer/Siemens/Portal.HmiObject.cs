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
                    var (target, path) = ResolveHmiObject(hmi, objectPath ?? string.Empty);
                    var walk = new HmiObjectWalk
                    {
                        Filter = ItemPropertyRegex(regexName),
                        MaxItems = maxItems,
                        IncludeMeta = includeMeta
                    };

                    var node = ReadHmiObject(target, path, depth, walk, isSoftwareRoot: path.Length == 0);

                    return new HmiObjectResult { Node = node, StoppedReason = walk.StoppedReason };
                },
                ("softwarePath", softwarePath), ("objectPath", objectPath));
        }

        /// <summary>Walks 'Connections/HMI_Connection_1' or 'RuntimeSettings' from the HMI software.</summary>
        private static (IEngineeringObject Target, string Path) ResolveHmiObject(IEngineeringObject root, string objectPath)
        {
            var segments = objectPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
            IEngineeringObject current = root;
            var path = new List<string>();

            for (var i = 0; i < segments.Count; i++)
            {
                var segment = segments[i];
                var compositionName = CompositionNames(current).FirstOrDefault(n => n.Equals(segment, StringComparison.OrdinalIgnoreCase));

                if (compositionName != null && current.GetComposition(compositionName) is IEngineeringObject single)
                {
                    // a composition that holds one object is walked like a part object
                    current = single;
                    path.Add(compositionName);
                    continue;
                }

                if (compositionName != null)
                {
                    if (i + 1 >= segments.Count)
                    {
                        throw new PortalException(PortalErrorCode.InvalidParams,
                            $"'{string.Join("/", segments.Take(i + 1))}' is a list; add an item name, e.g. '{segment}/<name>', or read '{string.Join("/", path)}' to see its item names.");
                    }

                    var key = segments[++i];
                    current = FindCompositionItem((IEngineeringComposition)current.GetComposition(compositionName), key)
                        ?? throw new PortalException(PortalErrorCode.NotFound,
                            $"'{compositionName}' of '{(path.Count == 0 ? "the HMI software" : string.Join("/", path))}' has no item '{key}'.");
                    path.Add(compositionName);
                    path.Add(key);
                    continue;
                }

                var part = current.GetAttributeInfos().FirstOrDefault(a => a.Name.Equals(segment, StringComparison.OrdinalIgnoreCase));
                object? value = null;

                if (part != null)
                {
                    try
                    {
                        value = current.GetAttribute(part.Name);
                    }
                    catch (Exception)
                    {
                        value = null;
                    }
                }

                if (value is IEngineeringObject partObject)
                {
                    current = partObject;
                    path.Add(part!.Name);
                    continue;
                }

                throw new PortalException(PortalErrorCode.NotFound,
                    $"'{(path.Count == 0 ? "The HMI software" : string.Join("/", path))}' has no list or part object named '{segment}'. " +
                    "Read it without this segment to see its 'compositions' and 'parts'.");
            }

            return (current, string.Join("/", path));
        }

        private static IEngineeringObject? FindCompositionItem(IEngineeringComposition composition, string key)
        {
            var index = ParseItemIndex(key);
            var position = 0;

            foreach (var item in composition.OfType<IEngineeringObject>())
            {
                if (index.HasValue ? position == index.Value : string.Equals(ItemName(item), key, StringComparison.OrdinalIgnoreCase))
                {
                    return item;
                }

                position++;
            }

            return null;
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

                    if (value is IEnumerable && value is not string)
                    {
                        // associations (e.g. a list of linked objects) are not followed; say what they hold
                        var count = (value as ICollection)?.Count ?? ((IEnumerable)value).Cast<object>().Count();
                        (node.Attributes ??= new Dictionary<string, string?>(StringComparer.Ordinal))[name] = $"{count} linked object(s)";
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

                var entry = new HmiObjectComposition { Name = compositionName, Count = composition.Count };

                if (walk.IncludeMeta)
                {
                    try
                    {
                        entry.CreatableTypes = composition.GetCreationInfos().Select(c => c.Type?.Name ?? "?").Distinct().ToList();
                    }
                    catch (Exception)
                    {
                        // not every composition reports creation infos
                    }
                }

                if (!isSoftwareRoot && composition.Count > 0)
                {
                    var position = 0;

                    foreach (var item in composition.OfType<IEngineeringObject>())
                    {
                        if (position >= walk.MaxItems || walk.OutOfBudget())
                        {
                            break;
                        }

                        var key = ItemName(item) ?? $"[{position}]";

                        if (depth > 0)
                        {
                            var childPath = (path.Length == 0 ? string.Empty : path + "/") + compositionName + "/" + key;
                            (entry.Items ??= new List<HmiObjectNode>()).Add(ReadHmiObject(item, childPath, depth - 1, walk, isSoftwareRoot: false));
                        }
                        else
                        {
                            (entry.ItemNames ??= new List<string>()).Add(key);
                        }

                        position++;
                    }
                }

                (node.Compositions ??= new List<HmiObjectComposition>()).Add(entry);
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
